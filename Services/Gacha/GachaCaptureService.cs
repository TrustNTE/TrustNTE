using PacketDotNet;
using SharpPcap;
using SharpPcap.LibPcap;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.Gacha;
using TrustNTE.Services.Gacha.Maps;
using TrustNTE.Services.Gacha.Protocol;
using TrustNTE.Services.Interfaces;
using TrustNTE.Services.Net;

namespace TrustNTE.Services.Gacha
{
    /// <summary>
    /// 抓包引擎 Npcap(SharpPcap) 后端实现（nte-capture 规格 + 两层重组增强 v4）。
    /// 抓包中心的链路层/IP 分片/TCP 序号由公共中心统一提供；本类负责扫描 UDP 单段与 TCP 流。
    /// 协议证据（UDP 30118、45B 请求、P12 响应块、usmap RPC 线索）见 <c>Services\Gacha\Protocol\README.md</c>。
    /// ScanFlow 改走完整 ScanMarker(raw+shift8 全视图)——shift 视图块跨 TCP 段后重组可参与解析;
    /// OnPacketArrival 空 catch   计数+首条记录+总账输出。
    /// </summary>
    public sealed class GachaCaptureService : IGachaCaptureService
    {
        private readonly ILogService _log;
        private CaptureSubscriptionHandle? _subscription;

        public bool IsRunning { get; private set; }

        public event Action<string>? EngineInfoChanged;
        public event Action<int, int>? CountersUpdated;
        public event Action<GachaRecord>? RecordDecoded;

        private long _captured;
        private long _decoded;
        private long _dedupStamp;
        private long _okBlocks;
        private long _failCalls;
        private long _newRecords;
        private long _packetErrs;
        private string _firstPacketErr = "";
        private static bool _mapWarnLogged;

        private readonly ConcurrentDictionary<string, byte> _seenRecordIds = new();
        private readonly ConcurrentDictionary<int, byte> _extraPorts = new();

        private int _dedupHash = int.MinValue;
        private CancellationTokenSource? _cts;

        private readonly object _flowLock = new();
        private readonly Dictionary<string, TcpFlow> _tcpFlows = new();
        private string _portsCsv = "";

        public GachaCaptureService(ILogService log) => _log = log;

        public async Task StartAsync(GachaCaptureConfig config, CancellationToken token)
        {
            if (IsRunning) return;

            if (Process.GetProcessesByName("HTGame").Length == 0)
                throw new InvalidOperationException("未检测到游戏进程 HTGame.exe —— 请先启动游戏并进入抽卡界面后重试");

            var hasPppoe = NetworkInterface.GetAllNetworkInterfaces()
                .Any(n => n.Description.Contains("PPPoE", StringComparison.OrdinalIgnoreCase));
            if (hasPppoe)
                _log.LogDebug("[抽卡] 检测到 PPPoE 环境（解析器已兼容）");

            var targetNic = string.IsNullOrWhiteSpace(config.NicName) ? null : config.NicName;
            _subscription?.Dispose();
            _subscription = null;
            try
            {
                // 统一订阅公共抓包中心：抽卡需要 UDP + TCP，NicName 空表示全部网卡。
                _subscription = PacketCaptureHub.Instance.Subscribe(new CaptureSubscriptionOptions
                {
                    DeviceName = targetNic,
                    AllDevices = targetNic is null,
                    IncludeTcp = true
                }, OnHubPacket);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    targetNic is null
                        ? "所有网卡打开失败 —— 请确认程序以管理员运行且 Npcap 安装正常"
                        : "指定网卡打开失败 —— 请点「刷新」重选网卡，或改选「全部网卡」", ex);
            }

            var ports = string.Join('/', config.GetPorts());
            var nicCount = _subscription.DeviceNames.Count;
            var nicTag = targetNic is null ? $"全部 {nicCount} 张网卡" : $"指定网卡 · 仅 {nicCount} 张";
            EngineInfoChanged?.Invoke($"引擎:Npcap · {nicTag} · 端口表 {ports}");
            _log.LogDebug($"[抽卡] 抓包会话启动 · Npcap · {nicTag} · 目标端口 {ports}");
            _log.LogWarning($"[解包] 解析器版本 {GachaBlockParser.ParserVersion}（应为 P12）");

            _portsCsv = $",{string.Join(',', config.GetPorts())},";
            _extraPorts.Clear();
            lock (_flowLock) { _tcpFlows.Clear(); }

            IsRunning = true;
            Interlocked.Exchange(ref _captured, 0);
            Interlocked.Exchange(ref _decoded, 0);
            Interlocked.Exchange(ref _okBlocks, 0);
            Interlocked.Exchange(ref _failCalls, 0);
            Interlocked.Exchange(ref _newRecords, 0);
            Interlocked.Exchange(ref _packetErrs, 0);
            Volatile.Write(ref _firstPacketErr, "");
            _seenRecordIds.Clear();
            _dedupHash = int.MinValue;
            _dedupStamp = 0;

            _cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            _cts.Token.Register(() => _ = StopAsync());

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_cts.Token.IsCancellationRequested)
                    {
                        await Task.Delay(500, _cts.Token);
                        CountersUpdated?.Invoke((int)Interlocked.Read(ref _captured),
                                                (int)Interlocked.Read(ref _decoded));
                    }
                }
                catch (OperationCanceledException) { }
            }, _cts.Token);

            await Task.CompletedTask;
        }

        public Task StopAsync()
        {
            if (!IsRunning && _subscription is null) return Task.CompletedTask;

            IsRunning = false;
            try { _cts?.Cancel(); } catch { }

            var subscription = _subscription;
            _subscription = null;
            try { subscription?.Dispose(); } catch { /* 退订异常可忽略 */ }
            lock (_flowLock) { _tcpFlows.Clear(); }

            _log.LogWarning($"[解包] 会话总账 · 成功块 {Interlocked.Read(ref _okBlocks)} · 解析失败 {Interlocked.Read(ref _failCalls)} 次 · 新记录 {Interlocked.Read(ref _newRecords)} 条");
            // 包级异常不再静默吞掉
            var errs = Interlocked.Read(ref _packetErrs);
            if (errs > 0)
                _log.LogWarning($"[解包] 包级异常总账 {errs} 次 · 首条: {Volatile.Read(ref _firstPacketErr)}");
            _log.LogDebug($"[抽卡] 抓包会话结束 · 捕获 {Interlocked.Read(ref _captured)} 包 · 解码 {Interlocked.Read(ref _decoded)} 包");
            return Task.CompletedTask;
        }

        // ══════════ 包处理 ══════════

        private void OnHubPacket(in CapturePacketInfo info, ReadOnlySpan<byte> payload)
        {
            Interlocked.Increment(ref _captured);
            try
            {
                if (payload.Length <= 0) return;
                var isUdp = info.IsUdp;
                var sport = (int)info.SrcPort;
                var dport = (int)info.DstPort;
                var tcpSeq = info.TcpSequence;
                var srcIp = info.SrcIp;
                var dstIp = info.DstIp;

                // ── 去重窗 250ms（原文保留）──
                var now = Environment.TickCount64;
                var hash = FnvHash(payload);
                hash = hash * 16777619 ^ (isUdp ? 17 : 6);
                hash = hash * 16777619 ^ sport;
                hash = hash * 16777619 ^ dport;
                if (hash == Volatile.Read(ref _dedupHash) &&
                    now - Volatile.Read(ref _dedupStamp) < 250) return;
                Volatile.Write(ref _dedupHash, hash);
                Volatile.Write(ref _dedupStamp, now);

                // ── 单段保底扫描（原文语义：raw + shift8 全视图）──
                var (hit, view) = ScanMarker(payload);
                if (hit)
                {
                    if (!isUdp && !PortGated(sport, dport))
                    {
                        // 自动发现：这条流携带完整抽卡块 → 端口加入重组白名单
                        _extraPorts[sport] = 0;
                        _extraPorts[dport] = 0;
                        _log.LogWarning($"[解包] 发现携带抽卡块的端口 {sport}/{dport} —— 已加入流重组");
                    }
                    EmitParsed(payload.ToArray(), $"单段[{view}] {sport}→{dport}");
                }

                // ── TCP 流重组（端口表 ∪ 自动发现）──
                if (!isUdp && PortGated(sport, dport))
                    FeedTcp($"{srcIp}:{sport}>{dstIp}:{dport}", tcpSeq, payload.ToArray());
            }
            catch (Exception ex) // 不再空吞:计数+首条,总账输出
            {
                var n = Interlocked.Increment(ref _packetErrs);
                if (n == 1) Volatile.Write(ref _firstPacketErr, $"{ex.GetType().Name}: {ex.Message}");
            }
        }
        private void FeedTcp(string flowKey, long seq, byte[] seg)
        {
            lock (_flowLock)
            {
                var now = Environment.TickCount64;
                if (_tcpFlows.Count > 512)
                    foreach (var k in _tcpFlows.Where(kv => now - kv.Value.LastActivity > 15_000).Select(kv => kv.Key).ToList())
                        _tcpFlows.Remove(k);

                if (!_tcpFlows.TryGetValue(flowKey, out var f))
                {
                    f = new TcpFlow { LastActivity = now };
                    _tcpFlows[flowKey] = f;
                    _log.LogDebug($"[解包] 建立TCP流缓冲 {flowKey}");
                }
                f.LastActivity = now;

                if (!f.Started)
                {
                    f.Started = true;
                    f.NextSeq = seq + seg.Length;
                    f.Append(seg);
                }
                else if (seq == f.NextSeq)
                {
                    f.Append(seg);
                    f.NextSeq += seg.Length;
                    DrainPending(f);
                }
                else if (seq + seg.Length <= f.NextSeq)
                {
                    return;                                      // 旧段重传
                }
                else if (seq < f.NextSeq)
                {
                    // 部分重叠：只接新尾巴；整段都在过去时直接丢弃（防 NextSeq 回退）
                    var skip = (int)(f.NextSeq - seq);
                    if (skip < seg.Length)
                    {
                        f.Append(seg, skip);
                        f.NextSeq = seq + seg.Length;
                        DrainPending(f);
                    }
                }
                else
                {
                    f.Pending.Add((seq, seg));
                    if (f.Pending.Count > 64)
                    {
                        _log.LogWarning($"[解包] 流 {flowKey} 乱序空洞超限，缓冲重置");
                        f.Pending.Sort((a, b) => a.Seq.CompareTo(b.Seq));
                        var first = f.Pending[0];
                        f.Buf.Clear();
                        f.NextSeq = first.Seq + first.Data.Length;
                        f.Append(first.Data);
                        f.Pending.RemoveAt(0);
                        DrainPending(f);
                    }
                }

                ScanFlow(f, flowKey);
            }
        }

        private static void DrainPending(TcpFlow f)
        {
            var progress = true;
            while (progress)
            {
                progress = false;
                for (var i = 0; i < f.Pending.Count; i++)
                {
                    var (s, d) = f.Pending[i];
                    if (s == f.NextSeq)
                    {
                        f.Append(d);
                        f.NextSeq = s + d.Length;
                        f.Pending.RemoveAt(i);
                        progress = true;
                        break;
                    }
                    if (s + d.Length <= f.NextSeq) { f.Pending.RemoveAt(i); progress = true; break; }
                    if (s < f.NextSeq)
                    {
                        var skip = (int)(f.NextSeq - s);
                        if (skip < d.Length)                     // 同防回退
                        {
                            f.Append(d, skip);
                            f.NextSeq = s + d.Length;
                        }
                        f.Pending.RemoveAt(i);
                        progress = true;
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// 流重组缓冲改走完整标记扫描(raw+shift8 全视图):
        /// 旧版只扫 raw ASCII,shift 视图的块(如 shift8:3)跨 TCP 段后重组完成也不会交给解析器 → 真漏。
        /// </summary>
        private void ScanFlow(TcpFlow f, string flowKey)
        {
            if (f.Buf.Count == 0) return;
            var snap = f.Buf.ToArray();
            var (hit, view) = ScanMarker(snap);
            if (!hit) return;
            EmitParsed(snap, $"流重组[{view}] {flowKey} 缓冲{snap.Length}B");
        }

        private bool PortGated(int a, int b)
            => (_portsCsv.Length > 2 && (_portsCsv.Contains($",{a},") || _portsCsv.Contains($",{b},")))
               || _extraPorts.ContainsKey(a) || _extraPorts.ContainsKey(b);

        /// <summary>块解析 → 推送。成功/失败全部 LogWarning（永不被开发者模式闸拦）。</summary>
        private void EmitParsed(byte[] payload, string source)
        {
            List<GachaRecord> records;
            List<string> warnings;
            int blockCount;
            try
            {
                (records, warnings, blockCount) = GachaBlockParser.ParsePayloadBlocks(payload);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _failCalls);
                _log.LogWarning($"[解包] ✗ {source} · 解析器意外异常 {ex.GetType().Name}: {ex.Message}");
                return;
            }

            if (blockCount > 0)
            {
                if (!GachaMapCatalog.IsAvailable && !_mapWarnLogged)
                {
                    _mapWarnLogged = true;
                    _log.LogWarning($"[抽卡] 名称地图未加载：{GachaMapCatalog.LoadError}（物品列显示原始 ID）");
                }
                var newRecords = 0;
                foreach (var record in records)
                {
                    if (!_seenRecordIds.TryAdd(record.RecordId, 0)) continue;
                    newRecords++;
                    RecordDecoded?.Invoke(record);
                }
                if (newRecords > 0)
                {
                    Interlocked.Increment(ref _decoded);
                    Interlocked.Add(ref _newRecords, newRecords);
                    Interlocked.Increment(ref _okBlocks);
                    _log.LogWarning($"[解包] ✓ {source} · 成块 {blockCount} · 记录 {records.Count} · 新 {newRecords}");
                }
                return;
            }

            if (warnings.Count > 0)
            {
                Interlocked.Increment(ref _failCalls);
                // unexpected_error(意外异常)完整死因不截断(含堆栈);parse_error(设计内淘汰)才折叠
                var first = warnings[0];
                var flat = first.Replace("\r\n", " | ");
                var isUnexpected = first.StartsWith("unexpected_error", StringComparison.Ordinal);
                _log.LogWarning(isUnexpected
                    ? $"[解包] ✗ {source} · 0块 · 死因: {flat}"
                    : $"[解包] ✗ {source} · 0块 · 失败{warnings.Count}条 · 首因: {SanitizeReason(first)}");
            }
        }

        /// <summary>去掉死因里的 "@偏移/at 位置" 尾巴，让 LogService 连发折叠能合并同类死因。</summary>
        private static string SanitizeReason(string w)
        {
            var at = w.IndexOf(" at ", StringComparison.Ordinal);
            return at > 0 ? w[..at] : w;
        }

        private static (bool Hit, string View) ScanMarker(ReadOnlySpan<byte> payload)
        {
            if (ContainsAscii(payload, GachaProtocolTypes.MonopolyMarker) ||
                ContainsAscii(payload, GachaProtocolTypes.ForkMarker))
                return (true, "raw");

            var count = payload.Length >= 8 ? payload.Length - 8 : 0;
            for (var shift = 1; shift <= 7; shift++)
            {
                if (ShiftedContainsBytes(payload, GachaProtocolTypes.ShiftViewByteOffset, shift, count, GachaProtocolTypes.MonopolyMarkerBytes) ||
                    ShiftedContainsBytes(payload, GachaProtocolTypes.ShiftViewByteOffset, shift, count, GachaProtocolTypes.ForkMarkerBytes))
                    return (true, $"shift8:{shift}");
            }
            return (false, "");
        }

        private static bool ShiftedContainsBytes(ReadOnlySpan<byte> data, int byteOff, int bitShift, int count, byte[] needle)
        {
            if (needle.Length == 0 || count < needle.Length) return false;
            for (var start = 0; start <= count - needle.Length; start++)
            {
                var ok = true;
                for (var i = 0; i < needle.Length; i++)
                {
                    var b = ShiftedByte(data, byteOff, bitShift, start + i);
                    if (b < 0 || b != needle[i]) { ok = false; break; }
                }
                if (ok) return true;
            }
            return false;
        }

        private static int ShiftedByte(ReadOnlySpan<byte> data, int byteOff, int bitShift, int index)
        {
            var bitPos = (byteOff + index) * 8 + bitShift;
            var bOff = bitPos / 8;
            var bShift = bitPos % 8;
            if (bOff >= data.Length) return -1;
            var value = data[bOff] >> bShift;
            if (bShift != 0 && bOff + 1 < data.Length)
                value |= data[bOff + 1] << (8 - bShift);
            return value & 0xFF;
        }

        private static bool ContainsAscii(ReadOnlySpan<byte> payload, string ascii)
        {
            if (payload.Length < ascii.Length) return false;
            for (var i = 0; i <= payload.Length - ascii.Length; i++)
            {
                var ok = true;
                for (var j = 0; j < ascii.Length; j++)
                {
                    if (payload[i + j] != (byte)ascii[j]) { ok = false; break; }
                }
                if (ok) return true;
            }
            return false;
        }

        private static int FnvHash(ReadOnlySpan<byte> data)
        {
            unchecked
            {
                var hash = 2166136261;
                foreach (var b in data)
                {
                    hash ^= b;
                    hash *= 16777619;
                }
                return (int)hash;
            }
        }

        private sealed class TcpFlow
        {
            public const int CapBytes = 128 * 1024;
            public bool Started;
            public long NextSeq;
            public readonly List<byte> Buf = new();
            public readonly List<(long Seq, byte[] Data)> Pending = new();
            public long LastActivity;

            public void Append(byte[] data, int skip = 0)
            {
                for (var i = skip; i < data.Length; i++) Buf.Add(data[i]);
                if (Buf.Count > CapBytes) Buf.RemoveRange(0, Buf.Count - 65536);
            }
        }
    }
}
