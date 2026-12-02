using System.Windows.Controls;
using TrustNTE.ViewModels.Pages;
using TrustNTE.Views.Pages;


namespace TrustNTE.Views.Pages
{
    /// <summary>
    /// 版本活动总页面。与项目现有页面一致：UserControl，无 INavigableView。
    /// </summary>
    public partial class VersionActivityPage : UserControl
    {
        public VersionActivityPageViewModel ViewModel { get; }

        public VersionActivityPage(VersionActivityPageViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = ViewModel;
            InitializeComponent();
        }
    }
}
