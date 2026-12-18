using System;
using TrustNTE.Helpers;
using TrustNTE.Services.Interfaces;

namespace TrustNTE.Services.Pathing
{
    /// <summary>
    /// 走位执行器：按键走 <see cref="IInputRouter"/>，跟随界面选的驱动（物理 / 通用 / 后台），
    /// 不再写死物理键——通用/后台驱动本来就"游戏不在前台也能按"，走位不该强迫玩家把游戏切到前台。
    /// <para>
    /// 例外是镜头转动：游戏只认真实鼠标的相对位移（UE 注入/窗口消息都不动镜头），
    /// 所以这一步单独判"能不能动真鼠标"。不能动时跳过转向、只保直行，不会去抢玩家的鼠标。
    /// </para>
    /// </summary>
    public sealed class RoutedPathActuator : IPathActuator
    {
        private readonly IInputRouter _router;
        private readonly IntPtr _hwnd;
        private readonly Func<bool> _canUsePhysicalMouse;
        private readonly Action<string>? _log;

        private bool _mouseBlockedLogged;

        public RoutedPathActuator(IInputRouter router, IntPtr hwnd, Func<bool> canUsePhysicalMouse, Action<string>? log = null)
        {
            _router = router;
            _hwnd = hwnd;
            _canUsePhysicalMouse = canUsePhysicalMouse;
            _log = log;
        }

        /// <summary>按下：跟随当前驱动（物理=SendInput；通用=UE 注入；后台=窗口消息）。</summary>
        public void KeyDown(int vk) => _router.KeyDown(_hwnd, vk);

        /// <summary>抬起：卡键防护台账会自动用按下时的驱动，这里无脑调即可。</summary>
        public void KeyUp(int vk) => _router.KeyUp(_hwnd, vk);

        /// <summary>镜头相对移动：只有"物理驱动"或"游戏在前台"时才动真鼠标。</summary>
        public void MouseMoveRelative(int dx, int dy)
        {
            if (!_canUsePhysicalMouse())
            {
                if (!_mouseBlockedLogged)
                {
                    _mouseBlockedLogged = true;
                    _log?.Invoke("[走位] 当前驱动不依赖前台且游戏不在前台：跳过镜头修正，只保直行"
                                 + "（要转向请切物理点击，或让游戏回到前台）");
                }
                return;
            }

            _mouseBlockedLogged = false;
            Win32Input.MouseMoveRelative(dx, dy);
        }
    }
}
