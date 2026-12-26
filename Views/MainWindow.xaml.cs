using System;
using System.ComponentModel;
using System.Windows;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels;
using TrustNTE.ViewModels.Pages;
using TrustNTE.Views.Pages;
using TrustNTE.Views.Pages.Components;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;
using TrustNTE.Helpers.Presentation;
using TrustNTE.ViewModels.Toolkit; 



namespace TrustNTE.Views
{
    public partial class MainWindow : FluentWindow, INavigationWindow
    {
        private readonly INavigationService _navigationService;
        private readonly StartPageViewModel _startPageVm;   // 托盘「打开日志」复用启动页的日志窗口命令
        private bool _isExitRequested = false;

        public MainWindow(INavigationService navigationService, INavigationViewPageProvider pageProvider,
                  MainWindowViewModel viewModel, ToolkitSectionViewModel toolkitViewModel,
                  ISearchService searchService, StartPageViewModel startPageVm)
        {
            InitializeComponent();
            DataContext = viewModel;

            _navigationService = navigationService;
            _startPageVm = startPageVm;
            RootNavigation.SetPageProviderService(pageProvider);
            _navigationService.SetNavigationControl(RootNavigation);

            ToolkitMenuBinder.Bind(RootNavigation, toolkitViewModel);

            // 搜索跳转所需的导航服务与导航控件在这里登记：搜索页和文档链接跳转都不再访问全局容器
            SearchNavigator.Configure(_navigationService, RootNavigation);
            // 全局搜索：把侧栏菜单树登记为搜索来源（侧栏新增页面后自动可搜索）
            SearchNavigator.RegisterNavigationSource(searchService, RootNavigation);

            this.Loaded += MainWindow_Loaded;
            this.StateChanged += MainWindow_StateChanged;
            this.PreviewKeyDown += MainWindow_PreviewKeyDown;
        }

        /// <summary>主窗口在前台时 Ctrl+K 跳到搜索页并把光标放进搜索框。</summary>
        private async void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.K
                || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control)
                return;

            e.Handled = true;
            _navigationService.Navigate(typeof(SearchPage));
            var page = await SearchNavigator.WaitForPageAsync(typeof(SearchPage));
            (page as SearchPage)?.FocusSearchBox();
        }



        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= MainWindow_Loaded;
            _navigationService.Navigate(typeof(StartPage));

            if (DataContext is MainWindowViewModel vm)
            {
                await vm.RunStartupTasksAsync();
            }
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Maximized)
                MaxIcon.Symbol = SymbolRegular.SquareMultiple24;
            else
                MaxIcon.Symbol = SymbolRegular.Square24;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_isExitRequested)
            {
                // 首次收到关闭请求（Alt+F4 / 右上角 X / 任务栏关闭）：
                // 标记为主动退出，并走 Application.Shutdown 的完整清理流程。
                // 不再 e.Cancel = true，也不再 Hide()。
                _isExitRequested = true;
                Application.Current.Shutdown();
            }

            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            (DataContext as IDisposable)?.Dispose();
            base.OnClosed(e);
        }

        private void MinimizeToTray_Click(object sender, RoutedEventArgs e) => this.Hide();

        private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => this.WindowState = WindowState.Minimized;

        private void MaximizeWindow_Click(object sender, RoutedEventArgs e)
        {
            if (this.WindowState == WindowState.Maximized)
                this.WindowState = WindowState.Normal;
            else
                this.WindowState = WindowState.Maximized;
        }

        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            _isExitRequested = true;
            Application.Current.Shutdown();
        }

        // ═══ 兑换码 Toast 关闭 ═══
        private void RedeemToastClose_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.IsRedeemInfoBarOpen = false;
            }
        }

        private void OnNotifyIconLeftDoubleClick(object sender, RoutedEventArgs e) => ShowWindow();

        private void OnShowWindowClick(object sender, RoutedEventArgs e) => ShowWindow();

        private void OnOpenLogClick(object sender, RoutedEventArgs e)
        {
            // 复用启动页的单例命令：与主界面「打开日志」按钮共用同一窗口与开关状态，
            // 避免托盘再开一个独立日志窗口。与热键 OpenLog 走同一入口。
            _startPageVm.OpenLogWindowCommand.Execute(null);
        }

        private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainWindowViewModel vm)
            {
                await vm.CheckUpdateFromTrayAsync();
            }
        }

        private void OnExitClick(object sender, RoutedEventArgs e)
        {
            _isExitRequested = true;
            Application.Current.Shutdown();
        }

        public void ShowWindow()
        {
            this.Show();
            this.WindowState = WindowState.Normal;
            this.Activate();
        }

        public INavigationView GetNavigation() => RootNavigation;
        public bool Navigate(Type pageType) => _navigationService.Navigate(pageType);
        public void SetPageService(INavigationViewPageProvider pageProvider) => RootNavigation.SetPageProviderService(pageProvider);
        public void SetServiceProvider(IServiceProvider serviceProvider) { }
        public void CloseWindow() => Close();
    }
}