using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using SharpPcap;
using SharpPcap.LibPcap;
using TrustNTE.Helpers;

namespace TrustNTE.Services.Net
{
    /// <summary>一条被网卡捕获并解析好的 L4 载荷。</summary>
    internal readonly record struct CapturePacketInfo(
        bool IsUdp,
        string SrcIp,
        string DstIp,
        ushort SrcPort,
        ushort DstPort,
        long TcpSequence,
        bool Inbound,
        string DeviceName);

    internal delegate void CapturePacketHandler(in CapturePacketInfo info, ReadOnlySpan<byte> payload);

    internal sealed class CaptureSubscriptionOptions
    {
        /// <summary>精确指定网卡名；空时按自动推荐（游戏进程本地 IP 命中的网卡，否则第一张非回环 IPv4 网卡）。</summary>
        public string? DeviceName { get; init; }
        /// <summary>true = 打开全部网卡（抽卡“全部网卡”模式）。</summary>
        public bool AllDevices { get; init; }
        /// <summary>是否接收 TCP 载荷（抽卡需要；定位与 DPS 只收 UDP）。</summary>
        public bool IncludeTcp { get; init; }
    }

    /// <summary>订阅句柄：Dispose 即退订；最后一个订阅退订后公共抓包自动停止。</summary>
    internal sealed class CaptureSubscriptionHandle : IDisposable
    {
        private readonly PacketCaptureHub _hub;
        private readonly CaptureSubscription _subscription;
        private int _disposed;

        internal CaptureSubscriptionHandle(PacketCaptureHub hub, CaptureSubscription subscription)
        {
            _hub = hub;
            _subscription = subscription;
        }

        public IReadOnlyList<string> DeviceNames => _subscription.DeviceNames;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _hub.Unsubscribe(_subscription);
        }
    }

    internal sealed class CaptureSubscription
    {
        public CaptureSubscriptionOptions Options { get; }
        public CapturePacketHandler Handler { get; }
        /// <summary>null = 接收全部网卡；非 null = 只接收这些网卡。</summary>
        public HashSet<string>? DeviceFilter { get; }
        /// <summary>订阅时实际打开的网卡（AllDevices 模式下是全部已成功打开的网卡）。</summary>
        public IReadOnlyList<string> DeviceNames { get; }

        public CaptureSubscription(CaptureSubscriptionOptions options, CapturePacketHandler handler,
            HashSet<string>? deviceFilter, IReadOnlyList<string> deviceNames)
        {
            Options = options;
            Handler = handler;
            DeviceFilter = deviceFilter;
            DeviceNames = deviceNames;
        }
    }

    /// <summary>
    /// 公共抓包中心：整个进程只维护一份 Npcap 会话，定位 / DPS / 抽卡都通过订阅拿数据。
    /// - 设备与过滤：首次订阅时打开所需网卡；filter 统一 "udp or tcp"；所有订阅共用一个 OnPacketArrival，
    ///   解析链路层 → IPv4 分片重组 → IPv4/IPv6 → UDP/TCP 载荷，再分发给订阅者；
    /// - 引用计数：每个功能持一个订阅句柄，全部释放后自动停止并关闭网卡；
    /// - 订阅隔离：某个订阅的回调异常不影响其它订阅；只收 UDP 的订阅不会收到 TCP 包。
    /// </summary>
    internal sealed class PacketCaptureHub
    {
        public static PacketCaptureHub Instance { get; } = new();

        private readonly object _gate = new();
        private readonly object _fragLock = new();
        private readonly List<CaptureSubscription> _subscriptions = new();
        private readonly List<LibPcapLiveDevice> _openDevices = new();
        private readonly Dictionary<string, LibPcapLiveDevice> _deviceByName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IpFrag> _ipFrags = new();
        private long _captured;
        private long _packetErrors;
        private string? _firstPacketError;

        // 本机 IP 缓存（inbound 判定），避免每包枚举网卡。
        private DateTime _localIpCacheAt = DateTime.MinValue;
        private List<IPAddress> _localIpCache = new();

        public long Captured => Interlocked.Read(ref _captured);
        public long PacketErrors => Interlocked.Read(ref _packetErrors);
        public string? FirstPacketError => Volatile.Read(ref _firstPacketError);

        public bool IsRunning
        {
            get { lock (_gate) return _openDevices.Count > 0; }
        }

        private PacketCaptureHub() { }

        /// <summary>
        /// 订阅抓包。返回句柄，Dispose 即退订（最后一个订阅释放后自动关闭网卡）。
        /// 指定网卡打开失败会抛 InvalidOperationException；全部网卡模式跳过打不开的网卡，全失败才抛。
        /// </summary>
        public CaptureSubscriptionHandle Subscribe(CaptureSubscriptionOptions options, CapturePacketHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            lock (_gate)
            {
                var all = SafeListDevices();
                if (all.Count == 0)
                    throw new InvalidOperationException("没有可用的网络适配器 —— Npcap 可能安装异常，建议重装");

                List<LibPcapLiveDevice> targets;
                if (options.AllDevices)
                {
                    targets = all.ToList();
                }
                else if (!string.IsNullOrWhiteSpace(options.DeviceName))
                {
                    var dev = all.FirstOrDefault(d => d.Name == options.DeviceName);
                    if (dev is null) throw new InvalidOperationException($"未找到抓包网卡：{options.DeviceName}");
                    targets = new List<LibPcapLiveDevice> { dev };
                }
                else
                {
                    var dev = SelectAutoDevice(all);
                    if (dev is null) throw new InvalidOperationException("没有可用抓包网卡，请确认已安装 Npcap。");
                    targets = new List<LibPcapLiveDevice> { dev };
                }

                var openedHere = new List<string>();
                var newlyOpened = new List<string>();
                foreach (var dev in targets)
                {
                    if (_deviceByName.ContainsKey(dev.Name)) { openedHere.Add(dev.Name); continue; }
                    try
                    {
                        dev.Open(new DeviceConfiguration { Immediate = true, ReadTimeout = 100 });
                        dev.Filter = "udp or tcp";
                        dev.OnPacketArrival += SharedOnPacketArrival;
                        dev.StartCapture();
                        _openDevices.Add(dev);
                        _deviceByName[dev.Name] = dev;
                        openedHere.Add(dev.Name);
                        newlyOpened.Add(dev.Name);
                    }
                    catch (Exception ex) when (options.AllDevices)
                    {
                        // 全部网卡模式：单张打不开（如虚拟网卡/无权限）跳过，全部失败才报错。
                        try { dev.OnPacketArrival -= SharedOnPacketArrival; dev.Close(); } catch { }
                        _ = ex;
                    }
                    catch (Exception ex)
                    {
                        // 指定网卡失败：只回滚本次新开的网卡再抛错，不能关掉其它订阅在用的设备。
                        RollbackOpenedLocked(newlyOpened);
                        throw new InvalidOperationException($"打开抓包网卡失败：{ex.Message}", ex);
                    }
                }

                if (openedHere.Count == 0)
                {
                    RollbackOpenedLocked(newlyOpened);
                    throw new InvalidOperationException("所有网卡打开失败 —— 请确认程序以管理员运行且 Npcap 安装正常");
                }

                var filter = options.AllDevices ? null : new HashSet<string>(openedHere, StringComparer.Ordinal);
                var sub = new CaptureSubscription(options, handler, filter, openedHere.ToArray());
                _subscriptions.Add(sub);
                return new CaptureSubscriptionHandle(this, sub);
            }
        }

        private void RollbackOpenedLocked(List<string> names)
        {
            foreach (var name in names)
                CloseDeviceLocked(name);
        }

        internal void Unsubscribe(CaptureSubscription sub)
        {
            lock (_gate)
            {
                if (!_subscriptions.Remove(sub)) return;
                if (_subscriptions.Count == 0)
                {
                    StopAllLocked();
                    return;
                }

                // 关闭不再被任何剩余订阅需要的网卡（保持“共享一次抓包”但不浪费设备）。
                var needed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var s in _subscriptions)
                {
                    if (s.Options.AllDevices)
                    {
                        foreach (var n in _deviceByName.Keys) needed.Add(n);
                    }
                    else if (s.DeviceFilter is not null)
                    {
                        foreach (var n in s.DeviceFilter) needed.Add(n);
                    }
                }
                foreach (var name in _deviceByName.Keys.Where(n => !needed.Contains(n)).ToList())
                    CloseDeviceLocked(name);
                if (_openDevices.Count == 0)
                    _subscriptions.Clear(); // 不应发生，兜底
            }
        }

        private void StopAllLocked()
        {
            foreach (var dev in _openDevices.ToList())
                CloseDeviceLocked(dev.Name);
            lock (_fragLock) _ipFrags.Clear();
        }

        private void CloseDeviceLocked(string name)
        {
            if (!_deviceByName.TryGetValue(name, out var dev)) return;
            _deviceByName.Remove(name);
            _openDevices.Remove(dev);
            try
            {
                dev.OnPacketArrival -= SharedOnPacketArrival;
                dev.StopCapture();
                dev.Close();
            }
            catch { /* 设备已死时安全吞 */ }
        }

        // ══════════ 公共抓包解析 ══════════

        private void SharedOnPacketArrival(object sender, PacketCapture e)
        {
            Interlocked.Increment(ref _captured);
            try
            {
                var packet = e.GetPacket();
                var data = packet.Data;
                var link = RawLinkOffset(packet.LinkLayerType);
                if (link < 0) return;
                var ipOffset = ParseLinkToIp(data, link);
                if (ipOffset < 0) return;

                if ((data[ipOffset] >> 4) == 4 && IsFragmented(data, ipOffset))
                {
                    var full = TryDefragment(data, ipOffset);
                    if (full is null) return;
                    data = full;
                    ipOffset = 0;
                }

                var deviceName = (sender as LibPcapLiveDevice)?.Name ?? string.Empty;
                ProcessIp(data, ipOffset, deviceName);
            }
            catch (Exception ex)
            {
                var n = Interlocked.Increment(ref _packetErrors);
                if (n == 1) Volatile.Write(ref _firstPacketError, $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        private void ProcessIp(byte[] data, int ipOffset, string deviceName)
        {
            if (data.Length < ipOffset + 20) return;
            var version = data[ipOffset] >> 4;
            int l4Offset;
            bool isUdp;
            string srcIp, dstIp;
            if (version == 4)
            {
                var ihl = (data[ipOffset] & 0x0F) * 4;
                if (ihl < 20 || data.Length < ipOffset + ihl + 20) return;
                l4Offset = ipOffset + ihl;
                var proto = data[ipOffset + 9];
                if (proto == 17) isUdp = true;
                else if (proto == 6) isUdp = false;
                else return;
                srcIp = $"{data[ipOffset + 12]}.{data[ipOffset + 13]}.{data[ipOffset + 14]}.{data[ipOffset + 15]}";
                dstIp = $"{data[ipOffset + 16]}.{data[ipOffset + 17]}.{data[ipOffset + 18]}.{data[ipOffset + 19]}";
            }
            else if (version == 6)
            {
                if (data.Length < ipOffset + 40 + 20) return;
                l4Offset = ipOffset + 40;
                var nextHeader = data[ipOffset + 6];
                while (nextHeader is 0 or 43 or 60)
                {
                    if (data.Length < l4Offset + 8) return;
                    nextHeader = data[l4Offset];
                    l4Offset += (data[l4Offset + 1] + 1) * 8;
                }
                if (nextHeader == 44) // IPv6 分片头：与旧抽卡逻辑一致，只跳过不重组
                {
                    if (data.Length < l4Offset + 8) return;
                    nextHeader = data[l4Offset];
                    l4Offset += 8;
                }
                if (nextHeader == 17) isUdp = true;
                else if (nextHeader == 6) isUdp = false;
                else return;
                srcIp = BitConverter.ToString(data, ipOffset + 8, 16);
                dstIp = BitConverter.ToString(data, ipOffset + 24, 16);
            }
            else return;

            ReadOnlySpan<byte> payload;
            int sport, dport;
            long tcpSeq = 0;
            if (isUdp)
            {
                if (data.Length < l4Offset + 8) return;
                var udpLen = (data[l4Offset + 4] << 8) | data[l4Offset + 5];
                if (udpLen < 8) return;
                var end = Math.Min(l4Offset + udpLen, data.Length);
                if (end <= l4Offset + 8) return;
                payload = data.AsSpan(l4Offset + 8, end - l4Offset - 8);
                sport = (data[l4Offset] << 8) | data[l4Offset + 1];
                dport = (data[l4Offset + 2] << 8) | data[l4Offset + 3];
            }
            else
            {
                if (data.Length < l4Offset + 20) return;
                var tcpHeaderLen = ((data[l4Offset + 12] >> 4) & 0x0F) * 4;
                if (tcpHeaderLen < 20 || data.Length < l4Offset + tcpHeaderLen) return;
                tcpSeq = (long)(((uint)data[l4Offset + 4] << 24) | ((uint)data[l4Offset + 5] << 16)
                                | ((uint)data[l4Offset + 6] << 8) | data[l4Offset + 7]);
                payload = data.AsSpan(l4Offset + tcpHeaderLen, data.Length - l4Offset - tcpHeaderLen);
                sport = (data[l4Offset] << 8) | data[l4Offset + 1];
                dport = (data[l4Offset + 2] << 8) | data[l4Offset + 3];
            }
            if (payload.Length == 0) return;

            var inbound = IsLocalAddress(dstIp);
            var info = new CapturePacketInfo(isUdp, srcIp, dstIp,
                (ushort)sport, (ushort)dport, tcpSeq, inbound, deviceName);

            CaptureSubscription[] snapshot;
            lock (_gate) snapshot = _subscriptions.ToArray();
            foreach (var sub in snapshot)
            {
                if (!isUdp && !sub.Options.IncludeTcp) continue;
                if (sub.DeviceFilter is not null && !sub.DeviceFilter.Contains(deviceName)) continue;
                try { sub.Handler(in info, payload); }
                catch { /* 单个订阅异常不影响其它功能 */ }
            }
        }

        private bool IsLocalAddress(string ip)
        {
            if (ip == "127.0.0.1" || ip.StartsWith("FE80", StringComparison.OrdinalIgnoreCase)) return true;
            if (!IPAddress.TryParse(ip, out var target)) return false;
            try
            {
                var now = DateTime.UtcNow;
                if (now - _localIpCacheAt > TimeSpan.FromSeconds(2))
                {
                    _localIpCache = NetworkInterface.GetAllNetworkInterfaces()
                        .Where(n => n.OperationalStatus == OperationalStatus.Up)
                        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                        .Select(a => a.Address).ToList();
                    _localIpCacheAt = now;
                }
                return _localIpCache.Any(a => a.Equals(target));
            }
            catch { return false; }
        }

        // ══════════ 链路层 / IP 分片（与旧 DPS/抽卡解析保持一致） ══════════

        private static IReadOnlyList<LibPcapLiveDevice> SafeListDevices()
        {
            try { return LibPcapLiveDeviceList.Instance; }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"无法枚举抓包网卡（Npcap 未安装或权限不足）：{ex.Message}", ex);
            }
        }

        /// <summary>自动推荐网卡：优先游戏进程本地 IP 命中的网卡，其次第一张非回环 IPv4 网卡。</summary>
        private static LibPcapLiveDevice? SelectAutoDevice(IReadOnlyList<LibPcapLiveDevice> devices)
        {
            try
            {
                var gameProc = Process.GetProcessesByName(
                    Path.GetFileNameWithoutExtension(GameConstants.GameExe)).FirstOrDefault();
                var localIps = gameProc is null ? Array.Empty<IPAddress>() : GetProcessLocalIps();
                if (localIps.Count > 0)
                {
                    var match = devices.FirstOrDefault(d => d.Addresses.Any(a =>
                        a.Addr?.ipAddress is IPAddress ip && localIps.Any(x => x.Equals(ip))));
                    if (match is not null) return match;
                }
            }
            catch { }
            return devices.FirstOrDefault(d => d.Addresses.Any(a =>
                       a.Addr?.ipAddress is IPAddress ip &&
                       ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)))
                   ?? devices.FirstOrDefault();
        }

        private static IReadOnlyList<IPAddress> GetProcessLocalIps()
        {
            var result = new List<IPAddress>();
            try
            {
                var props = IPGlobalProperties.GetIPGlobalProperties();
                var endpoints = props.GetActiveTcpConnections()
                    .Select(c => c.LocalEndPoint)
                    .Concat(props.GetActiveTcpListeners());
                foreach (var ep in endpoints)
                {
                    if (ep.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ep.Address))
                        result.Add(ep.Address);
                }
            }
            catch { }
            return result.Distinct().ToList();
        }

        private static int RawLinkOffset(PacketDotNet.LinkLayers t) => (int)t switch
        {
            1 => 14, 0 => 4, 114 => 4, 101 => 0,
            12 => 0, 113 => 16, 276 => 20, _ => -1
        };

        private static int ParseLinkToIp(byte[] data, int link)
        {
            if (link == 14)
            {
                if (data.Length < 14) return -1;
                var etherType = (data[12] << 8) | data[13];
                var off = 14;
                while (etherType is 0x8100 or 0x88A8 or 0x9100)
                {
                    if (data.Length < off + 4) return -1;
                    etherType = (data[off + 2] << 8) | data[off + 3];
                    off += 4;
                }
                if (etherType is 0x0800 or 0x86DD) return off;
                if (etherType == 0x8864)
                {
                    if (data.Length < off + 8 || data[off + 1] != 0) return -1;
                    var pppProto = (data[off + 6] << 8) | data[off + 7];
                    return pppProto is 0x0021 or 0x0057 ? off + 8 : -1;
                }
                return -1;
            }
            return link;
        }

        private static bool IsFragmented(byte[] data, int ipOffset)
        {
            if (data.Length < ipOffset + 8) return false;
            var flagsFrag = (data[ipOffset + 6] << 8) | data[ipOffset + 7];
            return (flagsFrag & 0x3FFF) != 0;
        }

        private byte[]? TryDefragment(byte[] data, int ipOffset)
        {
            var ihl = (data[ipOffset] & 0x0F) * 4;
            var totalIp = (data[ipOffset + 2] << 8) | data[ipOffset + 3];
            var ipId = (data[ipOffset + 4] << 8) | data[ipOffset + 5];
            var flagsFrag = (data[ipOffset + 6] << 8) | data[ipOffset + 7];
            var moreFrag = (flagsFrag & 0x2000) != 0;
            var fragOff = (flagsFrag & 0x1FFF) * 8;
            var proto = data[ipOffset + 9];
            var src = $"{data[ipOffset + 12]}.{data[ipOffset + 13]}.{data[ipOffset + 14]}.{data[ipOffset + 15]}";
            var dst = $"{data[ipOffset + 16]}.{data[ipOffset + 17]}.{data[ipOffset + 18]}.{data[ipOffset + 19]}";
            var key = $"{src}|{dst}|{ipId}|{proto}";

            var copyLen = Math.Min(totalIp, data.Length) - ipOffset - ihl;
            if (copyLen <= 0) return null;
            var frag = new byte[copyLen];
            Array.Copy(data, ipOffset + ihl, frag, 0, copyLen);

            lock (_fragLock)
            {
                var now = Environment.TickCount64;
                if (_ipFrags.Count > 256)
                    foreach (var k in _ipFrags.Where(kv => now - kv.Value.FirstSeen > 15_000).Select(kv => kv.Key).ToList())
                        _ipFrags.Remove(k);

                if (!_ipFrags.TryGetValue(key, out var entry) || now - entry.FirstSeen > 15_000)
                {
                    entry = new IpFrag { FirstSeen = now };
                    _ipFrags[key] = entry;
                }
                if (entry.Parts.Count > 64) return null;

                if (fragOff == 0)
                {
                    entry.HeaderLen = ihl;
                    entry.Header = new byte[ihl];
                    Array.Copy(data, ipOffset, entry.Header, 0, ihl);
                }
                if (!moreFrag && fragOff > 0) entry.TotalLen = fragOff + frag.Length;
                if (!entry.Parts.Any(p => p.Off == fragOff)) entry.Parts.Add((fragOff, frag));

                if (entry.TotalLen < 0 || entry.Header is null) return null;

                entry.Parts.Sort((a, b) => a.Off.CompareTo(b.Off));
                var cursor = 0;
                foreach (var p in entry.Parts)
                {
                    if (p.Off > cursor) return null;
                    if (p.Off + p.Data.Length > cursor) cursor = p.Off + p.Data.Length;
                }
                if (cursor < entry.TotalLen) return null;

                var full = new byte[entry.TotalLen];
                Array.Copy(entry.Header, 0, full, 0, entry.HeaderLen);
                foreach (var p in entry.Parts)
                {
                    if (p.Off >= entry.TotalLen) continue;
                    Array.Copy(p.Data, 0, full, p.Off, Math.Min(p.Data.Length, entry.TotalLen - p.Off));
                }
                _ipFrags.Remove(key);
                return full;
            }
        }

        private sealed class IpFrag
        {
            public long FirstSeen;
            public int HeaderLen;
            public byte[]? Header;
            public int TotalLen = -1;
            public List<(int Off, byte[] Data)> Parts = new();
        }
    }
}