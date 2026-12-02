using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Helpers;
using TrustNTE.Models.Macro; // 解决找不到 MacroEventType

namespace TrustNTE.Services.Macro
{
    public class MacroPlayer
    {
        private CancellationTokenSource? _cts;

        public bool IsPlaying { get; private set; }

        /// <summary>
        /// 回放宏。externalToken 取消时立即停止并释放所有按键；无令牌时只能由 Stop() 停止。
        /// 已有回放在进行时抛 InvalidOperationException，避免静默跳过导致调用方误判成功。
        /// </summary>
        public async Task PlayAsync(MacroFile macro, IntPtr targetHwnd, int gameWidth, int gameHeight,
            CancellationToken externalToken = default)
        {
            if (IsPlaying) throw new InvalidOperationException("宏正在回放中，请先停止当前回放");
            if (macro == null) throw new ArgumentNullException(nameof(macro));
            if (macro.Info == null || macro.Info.Width <= 0 || macro.Info.Height <= 0)
                throw new InvalidOperationException("宏文件缺少有效的画面尺寸信息，无法按窗口缩放回放");
            if (gameWidth <= 0 || gameHeight <= 0)
                throw new InvalidOperationException("当前游戏窗口尺寸无效，无法回放宏");

            IsPlaying = true;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = _cts.Token;

            double scaleX = (double)gameWidth / macro.Info.Width;
            double scaleY = (double)gameHeight / macro.Info.Height;

            await Task.Run(async () =>
            {
                Win32Input.timeBeginPeriod(1);
                var sw = Stopwatch.StartNew();
                try
                {
                    foreach (var e in macro.MacroEvents)
                    {
                        if (token.IsCancellationRequested) break;
                        long targetTime = e.Time;

                        while (sw.ElapsedMilliseconds < targetTime)
                        {
                            long remain = targetTime - sw.ElapsedMilliseconds;
                            if (remain > 15) await Task.Delay(1, token);
                            else if (remain > 1) Thread.Sleep(1);
                            else Thread.SpinWait(50);
                        }

                        if (token.IsCancellationRequested) break;
                        ExecuteEvent(e, scaleX, scaleY, targetHwnd);
                    }
                    token.ThrowIfCancellationRequested();
                }
                finally
                {
                    Win32Input.timeEndPeriod(1);
                    IsPlaying = false;
                    _cts?.Dispose();
                    _cts = null;
                    ReleaseAllKeys(macro);
                }
            }, token);
        }

        private void ExecuteEvent(MacroEvent e, double scaleX, double scaleY, IntPtr hwnd)
        {
            switch (e.Type)
            {
                case MacroEventType.KeyDown:
                    if (e.KeyCode.HasValue) Win32Input.KeyDown(e.KeyCode.Value);
                    break;
                case MacroEventType.KeyUp:
                    if (e.KeyCode.HasValue) Win32Input.KeyUp(e.KeyCode.Value);
                    break;
                case MacroEventType.MouseDown:
                    if (e.MouseButton != null) Win32Input.MouseClick(e.MouseButton, true);
                    break;
                case MacroEventType.MouseUp:
                    if (e.MouseButton != null) Win32Input.MouseClick(e.MouseButton, false);
                    break;
                case MacroEventType.MouseWheel:
                    if (e.MouseY.HasValue) Win32Input.MouseWheel(e.MouseY.Value);
                    break;
                case MacroEventType.MouseMoveTo:
                    if (e.MouseX.HasValue && e.MouseY.HasValue)
                    {
                        int targetX = (int)(e.MouseX.Value * scaleX);
                        int targetY = (int)(e.MouseY.Value * scaleY);
                        var pt = new Win32Input.POINT { X = targetX, Y = targetY };
                        Win32Input.ClientToScreen(hwnd, ref pt);
                        Win32Input.MouseMoveAbsolute(pt.X, pt.Y);
                    }
                    break;
                case MacroEventType.MouseMoveBy:
                    if (e.MouseX.HasValue && e.MouseY.HasValue)
                        Win32Input.MouseMoveRelative(e.MouseX.Value, e.MouseY.Value);
                    break;
            }
        }

        public void Stop()
        {
            var cts = _cts;
            try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        }

        private void ReleaseAllKeys(MacroFile macro)
        {
            var keys = macro.MacroEvents.Where(x => x.Type == MacroEventType.KeyDown).Select(x => x.KeyCode).Distinct();
            var btns = macro.MacroEvents.Where(x => x.Type == MacroEventType.MouseDown).Select(x => x.MouseButton).Distinct();
            foreach (var k in keys) if (k.HasValue) Win32Input.KeyUp(k.Value);
            foreach (var b in btns) if (b != null) Win32Input.MouseClick(b, false);
        }
    }
}