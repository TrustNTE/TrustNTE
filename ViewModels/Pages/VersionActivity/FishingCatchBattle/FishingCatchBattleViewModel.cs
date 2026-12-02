using CommunityToolkit.Mvvm.ComponentModel;
using TrustNTE.Models.VersionActivity.FishingCatchBattle;
using TrustNTE.Services.SpearFish;

namespace TrustNTE.ViewModels.Pages.VersionActivity.FishingCatchBattle
{
    /// <summary>
    /// 鱼获大作战子页 VM（批 4）：薄壳。执行状态/启停全在 SpearFishRunner（Singleton），
    /// XAML 直接绑 Runner.IsRunning / Runner.ToggleCommand——绑定随 View 生命周期释放，无事件挂留。
    /// </summary>
    public partial class FishingCatchBattleViewModel : ObservableObject
    {
        public FishingCatchBattleModel Model { get; } = new();

        /// <summary>执行器（Singleton）。关闭详情页后任务继续跑，重开页面状态自动回显。</summary>
        public SpearFishRunner Runner { get; }

        public FishingCatchBattleViewModel(SpearFishRunner runner) => Runner = runner;
    }
}
