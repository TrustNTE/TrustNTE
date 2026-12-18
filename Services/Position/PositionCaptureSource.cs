using TrustNTE.Services.Net;

namespace TrustNTE.Services.Position
{
    /// <summary>UDP payload 回调（自定义委托避免 ref struct 泛型限制）。</summary>
    internal delegate void UdpPayloadHandler(ReadOnlySpan<byte> payload, ushort srcPort, ushort dstPort);

    /// <summary>
    /// 定位的抓包入口：不再自己打开网卡，改为订阅公共抓包中心（Services/Net/PacketCaptureHub）。
    /// 真正的链路层解析、IP 分片重组、UDP/TCP 分发都在抓包中心完成；
    /// 这里只把 UDP 载荷按原来的委托签名转给 PositionService。
    /// </summary>
    internal sealed class PositionCaptureSource : IDisposable
    {
        private CaptureSubscriptionHandle? _subscription;
        private UdpPayloadHandler? _onUdp;
        private bool _disposed;

        public string? DeviceName { get; private set; }

        public void Start(string? deviceName, UdpPayloadHandler onUdp)
        {
            if (_subscription is not null)
                throw new InvalidOperationException("定位抓包已在运行。");
            _onUdp = onUdp;
            try
            {
                _subscription = PacketCaptureHub.Instance.Subscribe(new CaptureSubscriptionOptions
                {
                    DeviceName = deviceName,
                    AllDevices = false,
                    IncludeTcp = false
                }, OnHubPacket);
                DeviceName = _subscription.DeviceNames.FirstOrDefault();
            }
            catch
            {
                _onUdp = null;
                throw;
            }
        }

        private void OnHubPacket(in CapturePacketInfo info, ReadOnlySpan<byte> payload)
        {
            if (!info.IsUdp) return;
            _onUdp?.Invoke(payload, info.SrcPort, info.DstPort);
        }

        public void Stop()
        {
            var sub = _subscription;
            _subscription = null;
            _onUdp = null;
            try { sub?.Dispose(); } catch { /* 退订异常可忽略 */ }
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _disposed = true;
        }
    }
}