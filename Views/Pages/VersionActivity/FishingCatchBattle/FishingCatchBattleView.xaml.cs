using System.Windows.Controls;
using TrustNTE.ViewModels.Pages.VersionActivity.FishingCatchBattle;
using TrustNTE.Views.Pages.VersionActivity.FishingCatchBattle;


namespace TrustNTE.Views.Pages.VersionActivity.FishingCatchBattle
{
    /// <summary>
    /// 鱼获大作战子页（批 3，Phase 0）。由 DI 创建（总页面详情工厂解析），支持带参注入。
    /// </summary>
    public partial class FishingCatchBattleView : UserControl
    {
        public FishingCatchBattleViewModel ViewModel { get; }

        public FishingCatchBattleView(FishingCatchBattleViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = ViewModel;
            InitializeComponent();
        }
    }
}
