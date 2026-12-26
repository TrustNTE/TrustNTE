using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Helpers;

namespace TrustNTE.Services.Game
{
    public class WindowMessenger : IDisposable
    {
        private CancellationTokenSource? _keepAliveCts;

        public void StartKeepAlive(IntPtr hWnd)
        {
            StopKeepAlive();
            _keepAliveCts = new CancellationTokenSource();
            var token = _keepAliveCts.Token;

            Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (NativeMethods.IsIconic(hWnd))
                            NativeMethods.ShowWindow(hWnd, 9);
                    }
                    catch (Exception ex)
                    {
                        // 原先整段吞掉。窗口句柄失效时 IsIconic 会抛出，记一条调试日志便于排查保活为何失效。
                        System.Diagnostics.Debug.WriteLine($"[窗口保活] 检查窗口状态失败: {ex.Message}");
                    }
                    // 用可取消的 Task.Delay 代替 Thread.Sleep：StopKeepAlive 之后线程立即结束，不再空等满 1 秒
                    try { await Task.Delay(1000, token); }
                    catch (OperationCanceledException) { break; }
                }
            }, token);
        }

        public void StopKeepAlive()
        {
            _keepAliveCts?.Cancel();
            _keepAliveCts?.Dispose();
            _keepAliveCts = null;
        }

        public void SendActivateMessages(IntPtr hWnd)
        {
            NativeMethods.PostMessage(hWnd, 0x001C, (IntPtr)1, IntPtr.Zero);
            NativeMethods.PostMessage(hWnd, 0x0006, (IntPtr)1, IntPtr.Zero);
            NativeMethods.PostMessage(hWnd, 0x0007, IntPtr.Zero, IntPtr.Zero);
        }

        public void Dispose() => StopKeepAlive();
    }
}