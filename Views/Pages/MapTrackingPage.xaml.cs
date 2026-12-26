using System.Windows.Controls;
using TrustNTE.ViewModels.Pages;

namespace TrustNTE.Views.Pages
{
    public partial class MapTrackingPage : UserControl
    {
        public MapTrackingPage(
            MapTrackingPageViewModel viewModel,
            PathPlayerPage pathPlayerPage,
            PathPlayerPageViewModel pathPlayerViewModel)
        {
            InitializeComponent();
            DataContext = viewModel;

            // 路线走位标签页及其 VM 由容器注入（不再从全局容器解析）：嵌入标签页并立即刷新路线列表
            PathPlayerHost.Content = pathPlayerPage;
            pathPlayerViewModel.RefreshRoutesCommand.Execute(null);
        }
    }
}
