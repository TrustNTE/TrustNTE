using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;
using SharpDX;
using SharpDX.Direct3D11;
using Windows.Foundation.Metadata;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace TrustNTE.Services.Game.Capture
{

    public sealed class WgcCapture : IDisposable
    {
        private nint _hWnd;

        private Direct3D11CaptureFramePool? _captureFramePool;
        private GraphicsCaptureItem? _captureItem;
        private GraphicsCaptureSession? _captureSession;
        private IDirect3DDevice? _d3dDevice;

        public bool IsCapturing { get; private set; }

        /// <summary>最近一次成功回读出画面的时刻（TickCount64）；从未出帧为 0。</summary>
        public long LastContentTickMs => Interlocked.Read(ref _lastContentTickMs);

        /// <summary>最近一次收到帧事件的时刻（TickCount64）；从未收到为 0。可用于区分"完全无事件"与"有事件但回读失败"。</summary>
        public long LastFrameEventTickMs => Interlocked.Read(ref _lastFrameEventTickMs);

        /// <summary>连续回读失败次数（成功出帧后清零）。</summary>
        public int ReadFailureCount => Volatile.Read(ref _readFailureCount);

        private ResourceRegion? _region;

        private Mat? _latestFrame;
        private readonly ReaderWriterLockSlim _frameAccessLock = new();

        private Texture2D? _stagingTexture;
        private int _surfaceWidth;
        private int _surfaceHeight;

        private long _lastFrameTime;
        private readonly Stopwatch _frameTimer = new();

        private long _lastContentTickMs;
        private long _lastFrameEventTickMs;
        private int _readFailureCount;

        [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(nint hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] private static extern bool IsIconic(nint hWnd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out RECT pvAttribute, int cbAttribute);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        public void Dispose()
        {
            Stop();
            GC.SuppressFinalize(this);
        }

        public void Start(nint hWnd)
        {
            Stop();
            try
            {
                _hWnd = hWnd;
                _region = GetGameScreenInfo(hWnd);

                _captureItem = CaptureHelper.CreateItemForWindow(_hWnd);
                if (_captureItem == null)
                    throw new InvalidOperationException("WGC: 创建 GraphicsCaptureItem 失败");

                _surfaceWidth = _captureItem.Size.Width;
                _surfaceHeight = _captureItem.Size.Height;

                _d3dDevice = Direct3D11Helper.CreateDevice();

                _captureFramePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    _d3dDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    2,
                    _captureItem.Size);

                _captureItem.Closed += CaptureItemOnClosed;
                _captureFramePool.FrameArrived += OnFrameArrived;

                _captureSession = _captureFramePool.CreateCaptureSession(_captureItem);
                if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession",
                        nameof(GraphicsCaptureSession.IsCursorCaptureEnabled)))
                {
                    _captureSession.IsCursorCaptureEnabled = false;
                }
                if (ApiInformation.IsWriteablePropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession",
                        nameof(GraphicsCaptureSession.IsBorderRequired)))
                {
                    _captureSession.IsBorderRequired = false; // Win11：去掉录制黄边
                }

                _lastFrameTime = 0;
                _frameTimer.Restart();
                _captureSession.StartCapture();
                IsCapturing = true;
            }
            catch
            {
                Stop();
                throw;
            }
        }

        /// <summary>client 区裁剪区域：从 DWM 扩展边框矩形截出 GetClientRect 的矩形。TOPMOST 窗口返回 null（截整窗）。</summary>
        private static ResourceRegion? GetGameScreenInfo(nint hWnd)
        {
            var exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOPMOST) != 0)
                return null;

            GetWindowRect(hWnd, out var windowWithShadowRect);
            DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var windowRect, Marshal.SizeOf<RECT>());
            GetClientRect(hWnd, out var clientRect);
            var point = new POINT();
            ClientToScreen(hWnd, ref point);

            var region = new ResourceRegion
            {
                Left = point.X > windowRect.Left ? point.X - windowRect.Left : 0,
                Top = point.Y > windowRect.Top ? point.Y - windowRect.Top : 0,
                Front = 0,
                Back = 1,
            };
            region.Right = region.Left + clientRect.Width;
            region.Bottom = region.Top + clientRect.Height;
            return region;
        }

        private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            _frameAccessLock.EnterWriteLock();
            Direct3D11CaptureFrame? frame = null;
            try
            {
                if (_hWnd == 0)
                    return;

                Interlocked.Exchange(ref _lastFrameEventTickMs, Environment.TickCount64);

                // 事件可能积压多帧：全部取出，只回读最新一帧，旧帧立即 Dispose 归还帧池，
                // 避免 GPU 回读花在排队的旧画面上、反而拉大显示延迟。
                while (true)
                {
                    var queued = sender.TryGetNextFrame();
                    if (queued == null) break;
                    frame?.Dispose();
                    frame = queued;
                }
                if (frame == null)
                    return;

                // 最高处理 62fps：降低 GPU→CPU 回读压力
                if (_frameTimer.ElapsedMilliseconds - _lastFrameTime < 16)
                    return;
                _lastFrameTime = _frameTimer.ElapsedMilliseconds;

                var captureSize = _captureItem!.Size;

                // 帧尺寸变化（窗口 resize）→ 重建帧池 + staging
                if (captureSize.Width != _surfaceWidth || captureSize.Height != _surfaceHeight)
                {
                    if (IsIconic(_hWnd))
                        return;

                    _captureFramePool!.Recreate(
                        _d3dDevice!,
                        DirectXPixelFormat.B8G8R8A8UIntNormalized,
                        2,
                        captureSize);
                    _stagingTexture?.Dispose();
                    _stagingTexture = null;
                    _surfaceWidth = captureSize.Width;
                    _surfaceHeight = captureSize.Height;
                    _region = GetGameScreenInfo(_hWnd);
                    return;
                }

                try
                {
                    using var surfaceTexture = Direct3D11Helper.CreateSharpDXTexture2D(frame.Surface);
                    var d3dDevice = surfaceTexture.Device;

                    _stagingTexture ??= Direct3D11Helper.CreateStagingTexture(
                        d3dDevice, frame.ContentSize.Width, frame.ContentSize.Height, _region);
                    var newFrame = _stagingTexture.CreateMat(d3dDevice, surfaceTexture, _region);

                    // 只有拿到非空新帧才替换缓存；回读返回 null 时保留上一帧。
                    // 若用 null 顶掉好帧，外层会判定 WGC 无帧并每轮走一次慢速 PrintWindow 兜底，造成周期性卡顿。
                    if (newFrame != null && !newFrame.Empty())
                    {
                        var oldFrame = _latestFrame;
                        _latestFrame = newFrame;
                        oldFrame?.Dispose();
                        Interlocked.Exchange(ref _lastContentTickMs, Environment.TickCount64);
                        Interlocked.Exchange(ref _readFailureCount, 0);
                    }
                    else
                    {
                        newFrame?.Dispose();
                        Interlocked.Increment(ref _readFailureCount);
                    }
                }
                catch (SharpDXException)
                {
                    // 设备异常：保留上一帧并计数；是否重建会话由外层 ScreenCapturer 的失败兜底决定
                    Interlocked.Increment(ref _readFailureCount);
                }
            }
            finally
            {
                frame?.Dispose();
                _frameAccessLock.ExitWriteLock();
            }
        }

        /// <summary>取最新帧的克隆（Mat 非线程安全，必须克隆）。</summary>
        public Mat? Capture()
        {
            _frameAccessLock.EnterReadLock();
            try
            {
                return _latestFrame?.Clone();
            }
            finally
            {
                _frameAccessLock.ExitReadLock();
            }
        }

        public void Stop()
        {
            _frameAccessLock.EnterWriteLock();
            try
            {
                IsCapturing = false;
                _hWnd = 0;
                _frameTimer.Reset();
                _lastContentTickMs = 0;
                _lastFrameEventTickMs = 0;
                _readFailureCount = 0;

                if (_captureItem != null)
                    _captureItem.Closed -= CaptureItemOnClosed;
                if (_captureFramePool != null)
                    _captureFramePool.FrameArrived -= OnFrameArrived;

                _captureSession?.Dispose();
                _captureSession = null;
                _captureFramePool?.Dispose();
                _captureFramePool = null;
                _captureItem = null;
                _latestFrame?.Dispose();
                _latestFrame = null;
                _stagingTexture?.Dispose();
                _stagingTexture = null;
                // 只释放 IDirect3DDevice 包装（COM 引用），原生设备在 Direct3D11Helper 内静态共享，不销毁
                _d3dDevice?.Dispose();
                _d3dDevice = null;
            }
            finally
            {
                _frameAccessLock.ExitWriteLock();
            }
        }

        private void CaptureItemOnClosed(GraphicsCaptureItem sender, object args)
        {
            Stop();
        }
    }
}
