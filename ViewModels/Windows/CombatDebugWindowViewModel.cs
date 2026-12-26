using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TrustNTE.Services;

namespace TrustNTE.ViewModels
{
    public partial class CombatDebugWindowViewModel : ObservableObject
    {
        [ObservableProperty] private BitmapSource? _previewImage;
        public event Action? WindowClosed;

        private readonly AutomationService _automation;   // 调试帧来源，构造时注入
        private int _isRendering = 0;

        public CombatDebugWindowViewModel(AutomationService automationService)
        {
            // 自动化服务由构造函数注入（原先从全局容器自取），窗口 VM 的依赖在签名里可见、可替换
            _automation = automationService;
            _automation.OnCombatDebugFrameCaptured += OnFrameCaptured;
        }

        private void OnFrameCaptured(BitmapSource bmp)
        {
            if (Interlocked.Exchange(ref _isRendering, 1) == 1) return;

            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                try
                {
                    PreviewImage = bmp;
                }
                finally
                {
                    Interlocked.Exchange(ref _isRendering, 0);
                }
            }));
        }

        public void NotifyClosed()
        {
            _automation.OnCombatDebugFrameCaptured -= OnFrameCaptured;
            WindowClosed?.Invoke();
        }
    }
}