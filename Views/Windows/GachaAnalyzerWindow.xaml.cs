using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using TrustNTE.ViewModels.Pages;
using TrustNTE.Views.Pages;

namespace TrustNTE.Views.Windows
{
    /// <summary>
    /// 抽卡分析独立窗口（不占用主窗口页面区）。宿主复用 GachaAnalysisPage。
    /// 窗口外观与 DpsAnalyzerWindow 保持统一：圆角透明窗体、44px 标题栏、同一套按钮。
    /// 启动页与 DPS 启动页同尺寸（760×520）；抓包开始进入工作层后自动扩展到 1280×840，停止后收回。
    /// </summary>
    public partial class GachaAnalyzerWindow : Window
    {
        private const double StartupWidth = 760;
        private const double StartupHeight = 520;
        private const double WorkWidth = 1280;
        private const double WorkHeight = 840;

        // ===== Win32：WM_NCHITTEST 边缘拖拽（WindowStyle=None + AllowsTransparency 补回缩放边框）=====
        private const int WM_NCHITTEST = 0x0084;
        private const int HTLEFT = 10;
        private const int HTRIGHT = 11;
        private const int HTTOP = 12;
        private const int HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14;
        private const int HTBOTTOM = 15;
        private const int HTBOTTOMLEFT = 16;
        private const int HTBOTTOMRIGHT = 17;
        private const int ResizeBorderThickness = 6;

        private readonly GachaAnalysisPageViewModel _viewModel;

        public GachaAnalyzerWindow(GachaAnalysisPageViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;
            Host.Content = new GachaAnalysisPage(viewModel);

            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            Closed += OnWindowClosed;

            Width = viewModel.IsWorking ? WorkWidth : StartupWidth;
            Height = viewModel.IsWorking ? WorkHeight : StartupHeight;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var source = (HwndSource?)HwndSource.FromVisual(this);
            source?.AddHook(WndProc);
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(GachaAnalysisPageViewModel.IsWorking)) return;
            Dispatcher.BeginInvoke(new Action(() => ApplyWindowSize(_viewModel.IsWorking)));
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            Closed -= OnWindowClosed;
        }

        private void ApplyWindowSize(bool working)
        {
            var targetW = working ? WorkWidth : StartupWidth;
            var targetH = working ? WorkHeight : StartupHeight;
            if (Math.Abs(Width - targetW) < 0.5 && Math.Abs(Height - targetH) < 0.5) return;

            if (IsLoaded)
            {
                var centerX = Left + Width / 2;
                var centerY = Top + Height / 2;
                Width = targetW;
                Height = targetH;
                Left = Math.Max(0, centerX - targetW / 2);
                Top = Math.Max(0, centerY - targetH / 2);
            }
            else
            {
                Width = targetW;
                Height = targetH;
            }
        }

        private void OnTitlebarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_NCHITTEST)
            {
                var screenX = (short)(lParam.ToInt64() & 0xFFFF);
                var screenY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var pos = PointFromScreen(new System.Windows.Point(screenX, screenY));

                if (pos.X >= 0 && pos.X <= ActualWidth && pos.Y >= 0 && pos.Y <= ActualHeight)
                {
                    var left = pos.X <= ResizeBorderThickness;
                    var right = pos.X >= ActualWidth - ResizeBorderThickness;
                    var top = pos.Y <= ResizeBorderThickness;
                    var bottom = pos.Y >= ActualHeight - ResizeBorderThickness;

                    if (top && left) { handled = true; return (IntPtr)HTTOPLEFT; }
                    if (top && right) { handled = true; return (IntPtr)HTTOPRIGHT; }
                    if (bottom && left) { handled = true; return (IntPtr)HTBOTTOMLEFT; }
                    if (bottom && right) { handled = true; return (IntPtr)HTBOTTOMRIGHT; }
                    if (left) { handled = true; return (IntPtr)HTLEFT; }
                    if (right) { handled = true; return (IntPtr)HTRIGHT; }
                    if (top) { handled = true; return (IntPtr)HTTOP; }
                    if (bottom) { handled = true; return (IntPtr)HTBOTTOM; }
                }
            }
            return IntPtr.Zero;
        }

        private void OnMinimizeClick(object sender, RoutedEventArgs e)
            => WindowState = WindowState.Minimized;

        private void OnCloseClick(object sender, RoutedEventArgs e)
            => Close();
    }
}