using System;

namespace TrustNTE.Services.Interfaces
{
    /// <summary>
    /// 跨窗口的「回到启动页并展开指定面板」跳转。
    /// 说明文档窗口、启动错误引导窗都会在应用内跳转，它们不再各自去全局容器里找页面 VM 和导航服务，
    /// 统一委托给本服务，窗口只依赖这一个接口。
    /// </summary>
    public interface IStartPageNavigator
    {
        /// <param name="target">跳转标识，例如 "goto-interval"（与说明文档里 app:// 链接的标识一致）。</param>
        void NavigateTo(string target);
    }
}
