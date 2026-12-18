using System.Windows;
using System.Windows.Threading;

namespace TrustNTE.ViewModels.Dps;

/// <summary>引擎事件可能在后台线程触发，统一切回 UI 线程。</summary>
internal static class DpsDispatcher
{
    public static void Run(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
            return;
        }
        // 不能用 Background：主窗口日志刷新/画面预览等会持续以 Normal/Render 入队，
        // Background 会被长期饿死，表现为伤害结算后面板晚 3~5 秒才跳数字。
        dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
    }
}