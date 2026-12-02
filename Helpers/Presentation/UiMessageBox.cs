using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;
// 消歧义：项目 GlobalUsings 同时引入了 WPF-UI / WPF / WinForms，以下类型多家同名，显式钉死用 WPF 版
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace TrustNTE.Helpers.Presentation;

/// <summary>
/// 主题化消息框：跟随 WPF-UI 深浅主题，正文用程序 logo（Assets\titlelogo.png），
/// 标题栏图标用 Assets\titlelogo.ico。替代 System.Windows.MessageBox（Win32 经典样式，不适应主题）。
/// </summary>
public static class UiMessageBox
{
    private static ImageSource? _appIcon;
    private static ImageSource? _logoImage;

    /// <summary>确认框：返回 true = 用户点了主按钮（如「删除」）。</summary>
    public static async Task<bool> ConfirmAsync(string title, string message,
        string confirmText = "删除", string cancelText = "取消")
    {
        var box = Create(title, BuildBody(message));
        box.PrimaryButtonText = confirmText;
        box.CloseButtonText = cancelText;
        var result = await box.ShowDialogAsync();
        return result == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    /// <summary>信息框：只有一个「好的」按钮。</summary>
    public static async Task InfoAsync(string title, string message)
    {
        var box = Create(title, BuildBody(message));
        box.CloseButtonText = "好的";
        await box.ShowDialogAsync();
    }

    private static Wpf.Ui.Controls.MessageBox Create(string title, object content)
    {
        var owner = Application.Current.MainWindow;
        return new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = content,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 360,
            MaxWidth = 560,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Owner = owner,
            Icon = TryLoadAppIcon()
        };
    }

    private static StackPanel BuildBody(string message)
    {
        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 420
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(8, 4, 8, 8)
        };

        // 正文左侧放程序 logo；资源缺失时只显示文字，不崩
        var logo = TryLoadLogoImage();
        if (logo is not null)
        {
            var image = new Image
            {
                Source = logo,
                Width = 32,
                Height = 32,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            panel.Children.Add(image);
        }

        panel.Children.Add(text);
        return panel;
    }

    /// <summary>标题栏图标（titlelogo.ico）。</summary>
    private static ImageSource? TryLoadAppIcon()
    {
        try
        {
            _appIcon ??= new BitmapImage(new Uri("pack://application:,,,/Assets/titlelogo.ico"));
            return _appIcon;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>正文 logo（titlelogo.png）。</summary>
    private static ImageSource? TryLoadLogoImage()
    {
        try
        {
            if (_logoImage is null)
            {
                var bmp = new BitmapImage(new Uri("pack://application:,,,/Assets/titlelogo.png"));
                bmp.Freeze(); // 跨线程安全 + 提升渲染性能
                _logoImage = bmp;
            }
            return _logoImage;
        }
        catch
        {
            return null;
        }
    }
}
