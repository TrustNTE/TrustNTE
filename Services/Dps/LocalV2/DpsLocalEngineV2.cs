using System.Collections.Concurrent;
using TrustNTE.Helpers.Utils;
using TrustNTE.Models.Dps;
using TrustNTE.Services.Dps.Local;
using TrustNTE.Services.Dps.Memory;
using TrustNTE.Services.Interfaces;
using TrustNTE.Services.Net;

namespace TrustNTE.Services.Dps.LocalV2
{
    /// <summary>
    /// 自研 DPS 引擎（标定版）：进程内抓包 + 按连接分流的 wire 解码 + 字节偏移归因 + 聚合。
    /// 不依赖 Nte-Dps.exe。实现 IDpsCoreService，可直接替换 DpsCoreService。
    /// 传输层使用公共 UeNetTransport（Services/Net），通过 RawFieldObserver 输出原始字段 payload。
    /// </summary>
    public sealed class DpsLocalEngineV2 : IDpsCoreService, IDisposable
    {
        private const string LocalCoreVersion = "local-v2-calibrated";
        // UI 推送提频到 250ms 让数字更跟手；统计日志单独节流到 1 秒一行，避免刷屏。
        private const int SummaryTickMs = 250;

        private readonly ILogService _log;
        private readonly DpsWireLayout _layout;
        private readonly IReadOnlyList<DpsWireLayout> _layouts;
        private readonly uint[] _channels;
        private readonly DpsCaptureSource _capture;
        private readonly DpsCalibratedLedger _ledger;
        private readonly ConcurrentDictionary<DpsFlowKey, FlowState> _flows = new();
        private readonly System.Threading.Timer _summaryTimer;
        private readonly HashSet<string> _diagnosed = new();
        private readonly object _diagGate = new();
        private readonly object _flowPruneGate = new();
        private long _lastFlowPruneMs;
        private const int FlowPruneIntervalMs = 5000;
        private const int MaxTrackedFlows = 512;
        /// <summary>抓包无结算且内存兜底可用时，连续超过该秒数则切换到内存源。</summary>
        private const double MemoryFallbackAfterSeconds = 15;
        private readonly HashSet<string> _ambiguousFlows = new();
        private readonly HashSet<DpsWireLayout> _qualifiedProfiles = new();
        // 自学习游戏服务器 IP（仅记录供日志核对，不用于拦截）。
        // 注意：这里绝不能做全局 prefix 白名单。实测同一场战斗里请求/结算可能走
        // 与心跳/其它 RPC 不同的 prefix，任何"只放行已学到 prefix"的过滤都会把
        // 真正的伤害包挡掉（表现：字段数冻结、请求=0、结算=0）。降噪只允许在
        // 解码器内部对"必然非法的数据报"做无异常早退，不能在网络层丢包。
        private readonly ConcurrentDictionary<string, byte> _gameServers = new();

        private bool _captureRunning;
        private bool _disposed;
        private long _fieldsSeen;
        private long _requestsSeen;
        private long _settlementsSeen;
        // 请求/结算字段 TRACE 上限：只打前若干个用于标定，避免每帧一条刷爆日志。
        private const int MaxTracedGameFields = 12;

        // 阵亡检测：本场战斗起始时间用于换算相对秒数；去重防止同一角色被双 lane / 重传重复上报。
        private DateTimeOffset _battleStart = DateTimeOffset.UtcNow;
        private DateTimeOffset _lastDeathAt = DateTimeOffset.MinValue;
        private uint _lastDeathCharId;
        private readonly object _deathGate = new();
        private DateTimeOffset _lastIdleDiag = DateTimeOffset.MinValue;
        private DateTimeOffset _lastStatLog = DateTimeOffset.MinValue;

        // B 路线：内存兜底。抓包协议失效（无结算）时，改从游戏进程内存读已反序列化的结算数据。
        private DpsMemoryEngine? _memory;
        private DateTimeOffset _captureStartedAt = DateTimeOffset.MinValue;
        private DateTimeOffset _lastSettlementAt = DateTimeOffset.MinValue;
        private bool _memoryFallbackActive;
        private bool _memoryFallbackLogged;

        public bool IsCoreRunning => !_disposed;
        public bool IsCaptureRunning => _captureRunning;
        public string CoreVersion => LocalCoreVersion;

        public event Action<DpsBattleSummaryDto>? BattleSummaryReceived;
        public event Action<DpsCaptureStatusDto>? CaptureStatusReceived;
        public event Action<bool>? CoreStateChanged;
        public event Action<string, string>? DiagnosticReceived;
        public event Action<DpsCharacterDeathDto>? CharacterDeathDetected;

        /// <summary>默认入口：多版本自动探测（v6/v7/v8 四套已标定配置），无需固定布局。</summary>
        public DpsLocalEngineV2(ILogService log) : this(log, DpsWireLayout.KnownProfiles) { }

        /// <summary>固定布局入口（测试/回放用）：只探测指定这一套配置。</summary>
        internal DpsLocalEngineV2(ILogService log, DpsWireLayout layout)
        {
            _log = log;
            _layout = layout;
            _layouts = new[] { layout };
            _channels = new[] { layout.Channel };
            _capture = new DpsCaptureSource(log);
            _ledger = new DpsCalibratedLedger();
            _summaryTimer = new System.Threading.Timer(_ => TickSummary(), null,
                Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>自动探测入口：并行尝试全部已标定配置。</summary>
        internal DpsLocalEngineV2(ILogService log, IReadOnlyList<DpsWireLayout> layouts)
        {
            _log = log;
            _layout = DpsWireLayout.Current;
            _layouts = layouts;
            _channels = layouts.Select(l => l.Channel).Distinct().ToArray();
            _capture = new DpsCaptureSource(log);
            _ledger = new DpsCalibratedLedger();
            _summaryTimer = new System.Threading.Timer(_ => TickSummary(), null,
                Timeout.Infinite, Timeout.Infinite);
            if (DpsProtocolSchema.LoadError is not null)
                _log.LogWarning($"[DPS-V2] 协议 schema 加载失败，已使用内置配置：{DpsProtocolSchema.LoadError}");
            else
                _log.LogInfo($"[DPS-V2] 协议 schema：{DpsProtocolSchema.Source}，共 {layouts.Count} 套配置。");
        }

        /// <summary>离线验收：整条 pcap 经过真实抓包解析、多 lane 选型、codec 与账本。</summary>
        internal DpsBattleSummaryDto ReplayPcapForVerification(string path)
        {
            ResetState();
            _capture.Replay(path, OnUdpPayload);
            return _ledger.BuildSummary();
        }

        public Task<DpsCaptureDetectResult> DetectAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = _capture.Detect();
            _log.LogInfo($"[DPS-V2] 检测完成：游戏={result.GameProcessDetected}，网卡={result.Devices.Count}，推荐={result.RecommendedDevice ?? "(无)"}");
            return Task.FromResult(result);
        }

        public async Task StartCaptureAsync(string? deviceName, CancellationToken cancellationToken)
        {
            if (_captureRunning) return;
            cancellationToken.ThrowIfCancellationRequested();

            ResetState();
            _capture.Start(deviceName, OnUdpPayload);
            _captureRunning = true;
            _captureStartedAt = DateTimeOffset.UtcNow;
            _memoryFallbackActive = false;
            _memoryFallbackLogged = false;
            _summaryTimer.Change(SummaryTickMs, SummaryTickMs);
            RaiseCoreStateChanged(true);
            RaiseCaptureStatus("capturing");
            _log.LogInfo($"[DPS-V2] 抓包已启动：prefix={_layout.ComponentPrefix}（动态），待探测配置={string.Join(", ", _layouts.Select(l => l.Name))}");
            await Task.CompletedTask;
        }

        public async Task StopCaptureAsync(CancellationToken cancellationToken)
        {
            if (!_captureRunning) return;
            _captureRunning = false;
            _summaryTimer.Change(Timeout.Infinite, Timeout.Infinite);
            try { _capture.Stop(); }
            catch (Exception ex) { _log.LogWarning($"[DPS-V2] 停止抓包异常：{ex.Message}"); }
            RaiseCoreStateChanged(false);
            _log.LogInfo($"[DPS-V2] 抓包已停止。字段={_fieldsSeen}，请求={_requestsSeen}，结算={_settlementsSeen}，命中={_ledger.HitCount}");
            await Task.CompletedTask;
        }

        public async Task ResetBattleAsync(CancellationToken cancellationToken)
        {
            ResetState();
            _log.LogInfo("[DPS-V2] 战斗数据已重置。");
            await Task.CompletedTask;
        }

        private void ResetState()
        {
            _ledger.Reset();
            _flows.Clear();
            _gameServers.Clear();
            _ambiguousFlows.Clear();
            _qualifiedProfiles.Clear();
            _fieldsSeen = _requestsSeen = _settlementsSeen = 0;
            _battleStart = DateTimeOffset.UtcNow;
            _lastDeathAt = DateTimeOffset.MinValue;
            _lastDeathCharId = 0;
        }

        public Task<DpsBattleTimelineDto?> GetTimelineAsync(CancellationToken cancellationToken)
            => Task.FromResult<DpsBattleTimelineDto?>(_ledger.BuildTimeline());

        public Task<DpsBattleAxisPageDto?> GetAxisPageAsync(string? cursor, int limit, CancellationToken cancellationToken)
        {
            if (limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(limit));
            return Task.FromResult<DpsBattleAxisPageDto?>(_ledger.BuildAxisPage(cursor, limit));
        }

        public async Task ShutdownAsync(CancellationToken cancellationToken)
        {
            if (_captureRunning) await StopCaptureAsync(cancellationToken);
            _summaryTimer.Dispose();
            _capture.Dispose();
            _memory?.Dispose();
            _disposed = true;
            RaiseCoreStateChanged(false);
            await Task.CompletedTask;
        }

        private void OnUdpPayload(
            ReadOnlySpan<byte> payload, string srcIp, string dstIp,
            ushort srcPort, ushort dstPort, bool inbound)
        {
            OnUdpPayload(payload, srcIp, dstIp, srcPort, dstPort, inbound, DateTimeOffset.UtcNow);
        }

        /// <summary>带时间戳的内部入口：实时抓包用 UtcNow；pcap 回放用文件时间戳。</summary>
        internal void OnUdpPayload(
            ReadOnlySpan<byte> payload, string srcIp, string dstIp,
            ushort srcPort, ushort dstPort, bool inbound, DateTimeOffset packetTime)
        {
            // 内存兜底期间仍继续解码抓包：一旦协议配置补齐并恢复结算，可自动切回抓包。
            try
            {
                var local = inbound ? dstIp : srcIp;
                var remote = inbound ? srcIp : dstIp;
                var localPort = inbound ? dstPort : srcPort;
                var remotePort = inbound ? srcPort : dstPort;

                // prefix 只用于区分连接/解码器，绝不做白名单过滤。
                // 实测同一场战斗的请求(101)/结算(146)可能走与心跳不同的 prefix；
                // 任何"只放行已学到 prefix"的过滤都会把伤害包永久挡掉。
                var prefix = payload.IsEmpty ? (byte)0 : (byte)(payload[0] & 0x3F);

                // 零分配结构预检：不含游戏 channel 的无关 UDP（DNS/QUIC/视频等）直接跳过，
                // 既防流表膨胀，也避免抓包线程被整张网卡的流量拖慢导致面板/定位延迟。
                if (!HasCandidateChannel(payload, inbound)) return;

                var key = new DpsFlowKey(local, remote, localPort, remotePort, prefix);

                // 只有真正解出请求/结算字段才认定为游戏服务器，避免拿无关字段误判。
                var beforeGame = Interlocked.Read(ref _requestsSeen) + Interlocked.Read(ref _settlementsSeen);
                var state = _flows.GetOrAdd(key, _ => CreateFlow(prefix));
                state.LastSeenMs = Environment.TickCount64;
                PruneFlowsIfNeeded(state.LastSeenMs);
                ProcessDatagram(state, key, remote, prefix, payload, inbound);
            }
            catch (DpsWireException ex)
            {
                DiagnoseOnce(ex.DomainCode + ":" + ex.Message);
            }
            catch (Exception ex)
            {
                DiagnoseOnce("PY:" + ex.GetType().Name + ":" + ex.Message);
            }
        }

        /// <summary>
        /// 每条连接用实测 prefix 并行建立多套配置 lane（v6/v7/v8）。
        /// 未选中配置前不发布命中：避免多套配置对同一结算重复计数。
        /// 某条 lane 成功给出完整配对（请求 message + source/target 全匹配）即被选中，其余 lane 丢弃。
        /// </summary>
        private FlowState CreateFlow(byte prefix)
        {
            var lanes = _layouts.Select(layout =>
            {
                // 公共 UE 传输层：网络拆帧统一走 Services/Net/UeNetTransport。
                var decoder = new UeNetTransport(new UeNetProfile(
                    prefix, layout.Channel, layout.FieldUpperExclusive));
                var codec = new DpsCalibratedCodec(layout);
                var lane = new LaneState(layout, decoder, codec);
                decoder.RawFieldObserver = (index, raw, bits, inbound) =>
                {
                    Interlocked.Increment(ref _fieldsSeen);
                    HandleField(lane, layout, index, raw, bits, inbound);
                };
                return lane;
            }).ToList();
            return new FlowState(lanes);
        }

        private void ProcessDatagram(FlowState flow, DpsFlowKey key, string remote, byte prefix,
            ReadOnlySpan<byte> payload, bool inbound)
        {
            foreach (var lane in flow.Lanes)
            {
                try { lane.Decoder.Datagram(payload, inbound); }
                catch (DpsWireException ex)
                {
                    // 单条配置解析失败只影响自身：静默模式大多已早退，这里兜底不拖累其它配置。
                    DiagnoseOnce($"LANE[{lane.Layout.Name}]:" + ex.DomainCode + ":" + ex.Message);
                    lane.Decoder.DiscardIncompleteFragments();
                }
            }

            if (!flow.Selected)
            {
                var qualified = flow.Lanes.Where(l => l.Qualified).ToList();
                if (qualified.Count == 1)
                {
                    flow.Selected = true;
                    flow.Lanes = new List<LaneState> { qualified[0] };
                    qualified[0].SelectedFlow = true;
                    if (_qualifiedProfiles.Add(qualified[0].Layout))
                        _log.LogInfo($"[DPS-V2] 已选定协议配置：{qualified[0].Layout.Name}（prefix={prefix}，完整配对成立）。");
                    // 回放该 lane 探测期间缓存的命中（含触发选定的这条结算）；账本按键去重保证不重复。
                    if (!_memoryFallbackActive)
                        foreach (var pendingHits in qualified[0].Pending) _ledger.ApplyBatch(pendingHits);
                    qualified[0].Pending.Clear();
                }
                else if (qualified.Count > 1 && _ambiguousFlows.Add(key.ToString()))
                {
                    DiagnoseOnce("AMBIGUOUS:" + string.Join("/", qualified.Select(l => l.Layout.Name)));
                }
            }

            if (Interlocked.Read(ref _requestsSeen) + Interlocked.Read(ref _settlementsSeen) > 0
                && _gameServers.TryAdd(remote, 0))
                _log.LogInfo($"[DPS-V2] 已识别游戏服务器：{remote}（prefix={prefix}，仅记录不过滤）。");
        }

        private void HandleField(LaneState lane, DpsWireLayout layout, int index, byte[] raw, int bits, bool inbound)
        {
            try
            {
                if (index == layout.RequestIndex && !inbound)
                {
                    var reqNo = Interlocked.Increment(ref _requestsSeen);
                    if (_log.TraceEnabled && reqNo <= MaxTracedGameFields)
                        PacketTrace.Hex(_log, $"DPS-REQ#{reqNo}", raw, 96);
                    lane.Codec.DecodeRequest(raw, bits);
                }
                else if (index == layout.SettlementIndex && inbound)
                {
                    var setNo = Interlocked.Increment(ref _settlementsSeen);
                    if (_log.TraceEnabled && setNo <= MaxTracedGameFields)
                        PacketTrace.Hex(_log, $"DPS-SET#{setNo}", raw, 96);

                    // 阵亡检测与伤害记账彼此独立：阵亡包本身也含最后一击伤害，
                    // 两边各自解析同一 payload，互不干扰。
                    DetectCharacterDeath(raw);
                    var hits = lane.Codec.DecodeSettlement(raw, bits, out var completePairing);
                    if (completePairing) lane.Qualified = true;
                    // 未选定前只缓存，不发布（防多 lane 重复）；选定后一次性回放并继续发布。
                    if (lane.SelectedFlow && !_memoryFallbackActive) _ledger.ApplyBatch(hits);
                    else if (!lane.SelectedFlow) lane.Pending.Add(hits);
                }
            }
            catch (DpsWireException ex)
            {
                DiagnoseOnce("CODEC[" + layout.Name + "]:" + ex.DomainCode + ":" + ex.Message);
            }
            catch (Exception ex)
            {
                DiagnoseOnce("CODEC[" + layout.Name + "]:" + ex.GetType().Name + ":" + ex.Message);
            }
        }

        /// <summary>
        /// 从结算 payload 判定阵亡（@60==1 且 @43 为 4 位 ASCII 角色 ID）。
        /// 字段偏移由 UDP/Death.pcapng 实测标定；同一角色 2 秒内的重复包去重。
        /// 事件在抓包线程触发，UI 订阅方（DpsCharacterDeathViewModel）自行派发到 UI 线程。
        /// </summary>
        private void DetectCharacterDeath(ReadOnlySpan<byte> payload)
        {
            if (!DpsCharacterDeathDto.TryParse(payload, _battleStart, DateTimeOffset.UtcNow, out var dto)
                || dto is null) return;

            lock (_deathGate)
            {
                var now = DateTimeOffset.UtcNow;
                if (_lastDeathCharId == dto.CharId && now - _lastDeathAt < TimeSpan.FromSeconds(2)) return;
                _lastDeathCharId = dto.CharId;
                _lastDeathAt = now;
            }

            _log.LogInfo($"[DPS-V2] 角色阵亡：{dto.Name}({dto.CharId}) @ {dto.RelativeTimeSeconds:0.0}s 最后一击={dto.KillingBlowDamage:N0}");
            try { CharacterDeathDetected?.Invoke(dto); }
            catch (Exception ex) { _log.LogDebug($"[DPS-V2] 阵亡事件异常：{ex.Message}"); }
        }

        private bool HasCandidateChannel(ReadOnlySpan<byte> payload, bool inbound)
        {
            foreach (var channel in _channels)
            {
                if (UeNetTransport.QuickHasChannel(payload, channel, inbound)) return true;
            }
            return false;
        }

        /// <summary>清理长期不活跃的 UDP 流（DNS/QUIC 等短连接），防止整张网卡流量把流表撑大拖慢抓包线程。</summary>
        private void PruneFlowsIfNeeded(long nowMs)
        {
            if (nowMs - Volatile.Read(ref _lastFlowPruneMs) < FlowPruneIntervalMs) return;
            lock (_flowPruneGate)
            {
                if (nowMs - _lastFlowPruneMs < FlowPruneIntervalMs) return;
                _lastFlowPruneMs = nowMs;

                var idleCutoff = nowMs - 30_000;
                var selectedCutoff = nowMs - 300_000;
                foreach (var kv in _flows)
                {
                    var cutoff = kv.Value.Selected ? selectedCutoff : idleCutoff;
                    if (kv.Value.LastSeenMs < cutoff) _flows.TryRemove(kv.Key, out _);
                }

                if (_flows.Count <= MaxTrackedFlows) return;
                var overflow = _flows.Count - MaxTrackedFlows;
                foreach (var kv in _flows.OrderBy(k => k.Value.LastSeenMs).Take(overflow).ToList())
                {
                    if (!kv.Value.Selected) _flows.TryRemove(kv.Key, out _);
                }
            }
        }

        private void DiagnoseOnce(string key)
        {
            lock (_diagGate)
            {
                if (_diagnosed.Contains(key)) return;
                _diagnosed.Add(key);
                if (_diagnosed.Count > 64) _diagnosed.Clear();
            }
            _log.LogDebug($"[DPS-V2] 解码跳过：{key}");
            try { DiagnosticReceived?.Invoke("debug", key); } catch { }
        }

        /// <summary>抓包运行但长时间无结算时，尝试激活内存兜底。仅触发一次，失败静默保持抓包。</summary>
        private void TryActivateMemoryFallback(DateTimeOffset now)
        {
            if (_memoryFallbackActive || !_captureRunning) return;
            if (_captureStartedAt == DateTimeOffset.MinValue) return;
            // 只在确实看见游戏请求、但始终解不出结算时兜底；游戏没开或完全无流量不激活。
            if (Interlocked.Read(ref _requestsSeen) == 0) return;
            if (Interlocked.Read(ref _settlementsSeen) > 0) return;
            if ((now - _captureStartedAt).TotalSeconds < MemoryFallbackAfterSeconds) return;

            _memory ??= new DpsMemoryEngine();
            if (!_memory.TryAttach(Helpers.GameConstants.GameExe))
            {
                // 游戏未运行或权限不足：不重试刷屏，只记录一次。
                if (!_memoryFallbackLogged)
                {
                    _memoryFallbackLogged = true;
                    _log.LogInfo($"[DPS-V2] 内存兜底未激活：{_memory.LastError}");
                }
                return;
            }
            _memoryFallbackActive = true;
            if (!_memoryFallbackLogged)
            {
                _memoryFallbackLogged = true;
                _log.LogInfo($"[DPS-V2] 抓包无结算超过 {MemoryFallbackAfterSeconds}s，内存兜底通道已打开（PID={_memory.Pid}，战斗对象待标定）。");
            }
        }

        private void TickSummary()
        {
            try
            {
                // B 路线：内存兜底已激活时先采样（即使抓包历史上出过伤害，也要允许协议失效后续命）。
                if (_memoryFallbackActive && _memory is not null)
                {
                    foreach (var hit in _memory.PollHits()) _ledger.Apply(hit);
                }

                // 抓包恢复（例如新配置补标定后）：切回抓包，避免双源。
                // 必须放在 HitCount==0 的早退之前，否则内存尚无命中时永远无法恢复。
                if (_memoryFallbackActive && Interlocked.Read(ref _settlementsSeen) > 0)
                {
                    _memoryFallbackActive = false;
                    _log.LogInfo("[DPS-V2] 抓包恢复，已停止内存兜底。");
                }

                if (_ledger.HitCount == 0)
                {
                    // 无命中时节流打印一次，便于确认数据卡在抓包/字段/请求/结算哪一层。
                    var now = DateTimeOffset.UtcNow;
                    if (now - _lastIdleDiag >= TimeSpan.FromSeconds(10))
                    {
                        _lastIdleDiag = now;
                        _log.LogInfo($"[DPS-V2 待命] 抓包={_capture.Captured} 字段={_fieldsSeen} " +
                                     $"请求={_requestsSeen} 结算={_settlementsSeen} 命中=0（尚未解出伤害）");
                    }

                    // B 路线兜底：抓包在跑但长时间无结算（协议变了且未标定），尝试内存读取。
                    TryActivateMemoryFallback(now);
                    return;
                }
                var summary = _ledger.BuildSummary();
                BattleSummaryReceived?.Invoke(summary);

                // 日志节流到 1 秒一行（UI 推送是 250ms，别让日志刷屏）。
                var logNow = DateTimeOffset.UtcNow;
                if (logNow - _lastStatLog < TimeSpan.FromSeconds(1)) return;
                _lastStatLog = logNow;

                // 每秒把本次抓到的数据数出来，方便在日志里直接核对。
                // 账本已按方向分流：Characters 只含玩家输出；#0（boss 打角色）计入承受伤害。
                var parts = summary.Characters
                    .OrderByDescending(c => c.Damage)
                    .Select(c => $"{c.CharId} {c.Name}={c.Damage:F0}({c.Hits}击)");
                var line =
                    $"[DPS-V2 统计] 抓包={_capture.Captured} 字段={_fieldsSeen} 请求={_requestsSeen} " +
                    $"结算={_settlementsSeen} 命中={summary.TotalHits} 输出={summary.TotalDamage:F0} " +
                    $"承受={summary.TotalDamageTaken:F0} | {string.Join(" | ", parts)}";
                _log.LogInfo(line);
                // 同时打到 VS 输出窗口，调试时可直接看到（日志面板/文件走 LogInfo）。
                System.Diagnostics.Debug.WriteLine(line);
            }
            catch (Exception ex) { _log.LogDebug($"[DPS-V2] 摘要异常：{ex.Message}"); }
        }

        private void RaiseCoreStateChanged(bool running)
        {
            try { CoreStateChanged?.Invoke(running); }
            catch (Exception ex) { _log.LogDebug($"[DPS-V2] 状态事件异常：{ex.Message}"); }
        }

        private void RaiseCaptureStatus(string status)
        {
            try
            {
                CaptureStatusReceived?.Invoke(new DpsCaptureStatusDto
                {
                    Sequence = (ulong)Interlocked.Read(ref _fieldsSeen),
                    OperationId = "local-v2",
                    Status = status,
                    Profile = $"p{_layout.ComponentPrefix}/r{_layout.RequestIndex}/s{_layout.SettlementIndex}"
                });
            }
            catch (Exception ex) { _log.LogDebug($"[DPS-V2] 状态事件异常：{ex.Message}"); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            try { ShutdownAsync(new CancellationTokenSource(5000).Token).GetAwaiter().GetResult(); }
            catch { }
            _disposed = true;
        }

        /// <summary>一条连接的多个候选配置（自动探测）；选定后只保留唯一 lane。</summary>
        private sealed class FlowState
        {
            public List<LaneState> Lanes;
            public bool Selected;
            public long LastSeenMs;

            public FlowState(List<LaneState> lanes) => Lanes = lanes;
        }

        private sealed class LaneState
        {
            public DpsWireLayout Layout { get; }
            public UeNetTransport Decoder { get; }
            public DpsCalibratedCodec Codec { get; }
            public bool Qualified { get; set; }
            public bool SelectedFlow { get; set; }
            /// <summary>探测期缓存：选定配置后一次性回放，未选中的 lane 永不发布。</summary>
            public List<IReadOnlyList<DpsHit>> Pending { get; } = new();

            public LaneState(DpsWireLayout layout, UeNetTransport decoder, DpsCalibratedCodec codec)
            {
                Layout = layout;
                Decoder = decoder;
                Codec = codec;
            }
        }
    }
}
