using System.Windows;
using TrustNTE.Helpers.Presentation;
using TrustNTE.Models.Search;
using TrustNTE.ViewModels.Pages;

namespace TrustNTE.Views.Pages
{
    /// <summary>搜索页：搜索框 + 搜索按钮 + 带编号的结果列表。点击结果后由本页执行跳转、滚动和高亮。</summary>
    public partial class SearchPage : UserControl
    {
        private readonly Action<SearchEntry> _jumpHandler;

        public SearchPage(SearchPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            _jumpHandler = entry => _ = SearchNavigator.GoAsync(entry);

            // VM 是全局共用的，而页面实例是否被导航控件缓存复用并不由本页决定。
            // 因此改成「进入页面时订阅、离开页面时取消」成对出现：无论页面是每次新建还是缓存复用，
            // 都不会出现同一次点击触发多次跳转，或第二次进入后点击无响应。
            Loaded += (_, _) =>
            {
                viewModel.JumpRequested += _jumpHandler;
                // 重新进入搜索页时刷新历史（切换语言后名称会变）
                viewModel.RefreshHistory();
                FocusSearchBox();
            };
            Unloaded += (_, _) => viewModel.JumpRequested -= _jumpHandler;
        }

        /// <summary>把光标放进搜索框（进入页面或按 Ctrl+K 呼出时调用）。</summary>
        public void FocusSearchBox()
        {
            if (!SearchBox.IsLoaded) return;
            SearchBox.Focus();
            System.Windows.Input.Keyboard.Focus(SearchBox);
        }

        private void SearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            if (DataContext is SearchPageViewModel viewModel)
                viewModel.SearchCommand.Execute(null);
        }
    }
}
