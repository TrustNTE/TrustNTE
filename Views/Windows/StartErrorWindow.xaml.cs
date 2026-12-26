using System;
using System.Windows;
using Wpf.Ui.Controls;
using TrustNTE.Services.Interfaces;

namespace TrustNTE.Views.Windows
{
    public partial class StartErrorWindow : FluentWindow
    {
        // 跳转逻辑收口到 IStartPageNavigator：窗口不再到全局容器里自行取页面 VM 与导航服务
        private readonly IStartPageNavigator _startPageNavigator;

        public StartErrorWindow(IStartPageNavigator startPageNavigator)
        {
            InitializeComponent();
            _startPageNavigator = startPageNavigator;

            // 无 Owner 时（如快捷键触发、主窗未就绪）CenterOwner 会退化为屏幕左上角，
            // 这里统一兜底为居中，保证置顶激活时肉眼可见。
            this.Loaded += (_, _) =>
            {
                if (Owner == null)
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + (wa.Width - ActualWidth) / 2;
                    Top = wa.Top + (wa.Height - ActualHeight) / 2;
                }
            };
        }

        private void GotoCapture_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // goto-interval 会触发启动页把截图设置面板撑开
                _startPageNavigator.NavigateTo("goto-interval");
                this.Close();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StartErrorWindow] 跳转失败: {ex.Message}");
                this.Close(); 
            }
        }
    }
}