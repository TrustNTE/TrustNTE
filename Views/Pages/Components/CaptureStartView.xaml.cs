using System.Collections;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;

namespace TrustNTE.Views.Pages.Components;

/// <summary>
/// 抓包启动页公共视图（DPS / 抽卡分析共用）：标题、说明与数据绑定由宿主传入。
/// </summary>
public partial class CaptureStartView : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(CaptureStartView), new PropertyMetadata("启动抓包"));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(CaptureStartView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DevicesProperty = DependencyProperty.Register(
        nameof(Devices), typeof(IEnumerable), typeof(CaptureStartView), new PropertyMetadata(null));

    public static readonly DependencyProperty SelectedDeviceProperty = DependencyProperty.Register(
        nameof(SelectedDevice), typeof(object), typeof(CaptureStartView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty ProbeTextProperty = DependencyProperty.Register(
        nameof(ProbeText), typeof(string), typeof(CaptureStartView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RiskAgreedProperty = DependencyProperty.Register(
        nameof(RiskAgreed), typeof(bool), typeof(CaptureStartView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty ErrorTextProperty = DependencyProperty.Register(
        nameof(ErrorText), typeof(string), typeof(CaptureStartView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RefreshCommandProperty = DependencyProperty.Register(
        nameof(RefreshCommand), typeof(ICommand), typeof(CaptureStartView), new PropertyMetadata(null));

    public static readonly DependencyProperty StartCommandProperty = DependencyProperty.Register(
        nameof(StartCommand), typeof(ICommand), typeof(CaptureStartView), new PropertyMetadata(null));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public IEnumerable? Devices
    {
        get => (IEnumerable?)GetValue(DevicesProperty);
        set => SetValue(DevicesProperty, value);
    }

    public object? SelectedDevice
    {
        get => GetValue(SelectedDeviceProperty);
        set => SetValue(SelectedDeviceProperty, value);
    }

    public string ProbeText
    {
        get => (string)GetValue(ProbeTextProperty);
        set => SetValue(ProbeTextProperty, value);
    }

    public bool RiskAgreed
    {
        get => (bool)GetValue(RiskAgreedProperty);
        set => SetValue(RiskAgreedProperty, value);
    }

    public string ErrorText
    {
        get => (string)GetValue(ErrorTextProperty);
        set => SetValue(ErrorTextProperty, value);
    }

    public ICommand? RefreshCommand
    {
        get => (ICommand?)GetValue(RefreshCommandProperty);
        set => SetValue(RefreshCommandProperty, value);
    }

    public ICommand? StartCommand
    {
        get => (ICommand?)GetValue(StartCommandProperty);
        set => SetValue(StartCommandProperty, value);
    }

    public CaptureStartView()
    {
        InitializeComponent();
    }

    /// <summary>打开 Npcap 官网（只跳外部默认浏览器，避免宿主 Frame 内嵌网页）。</summary>
    private void OnNpcapLinkClick(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // 打开浏览器失败时忽略
        }
    }
}