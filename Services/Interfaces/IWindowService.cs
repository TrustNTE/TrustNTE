using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using TrustNTE.Models;
using TrustNTE.ViewModels;
using TrustNTE.ViewModels.Windows;

namespace TrustNTE.Services.Interfaces
{
    public interface IWindowService
    {
        void ShowLogWindow(ObservableCollection<string> logs, Action onClosed);
        void CloseLogWindow();
        void SendLogToWindows(string message);
        bool? ShowPromptDialog(PromptDialogViewModel viewModel);
        bool? ShowUpdateWindow(CheckUpdateWindowViewModel viewModel);
        void ShowPreviewWindow(object dataContext, Action onClosed);
        void ClosePreviewWindow();
        void ShowPipWindow(object dataContext, int corner, IntPtr gameHwnd);
        void HidePipWindow();
        void ShowOverlayWindow(object dataContext);
        void HideOverlayWindow();
        void UpdateOverlayPosition(int x, int y, int width, int height);
        void SetOverlayOpacity(double opacity);
        void SetOverlayBackgroundOpacity(double opacity);
        void SetOverlayTextOpacity(double opacity);
        void SetMaskAllowedLevels(IEnumerable<TrustNTE.Views.Controls.LogEntryLevel> levels);

        // ===== 快捷键遮罩提示（跟随日志遮罩：位于其正上方，日志遮罩隐藏时一并隐藏） =====
        /// <summary>设置提示内容。为空时提示遮罩不再显示。</summary>
        void SetHotkeyHintEntries(IReadOnlyList<TrustNTE.Models.HotkeyHintEntry> entries);
        /// <summary>设置提示遮罩的背景 / 文字透明度（与日志遮罩同一套数值）。</summary>
        void SetHotkeyHintStyle(double backgroundOpacity, double textOpacity);
        /// <summary>设置提示遮罩可视区显示的行数（超过后循环滚动）。提示窗口没创建时先记住，创建时再用。</summary>
        void SetHotkeyHintVisibleRows(int rows);
        /// <summary>设置提示遮罩的滚动速度（像素/秒）。提示窗口没创建时先记住，创建时再用。</summary>
        void SetHotkeyHintScrollSpeed(int pixelsPerSecond);
        /// <summary>提示遮罩内容实际高度（没有已配置的快捷键时为 0）。只测量，不显示、不移动。</summary>
        double GetHotkeyHintHeight();
        /// <summary>把提示遮罩摆到指定位置（其左上角）并显示（未创建则创建；内容为空则隐藏并返回 0）。返回其内容实际高度。</summary>
        double UpdateHotkeyHintPosition(int x, int y, int width);
        /// <summary>设置提示遮罩整体透明度（游戏在前台为 1，否则为 0）。</summary>
        void SetHotkeyHintOpacity(double opacity);
        void ShowAutoMusicDebugWindow(object dataContext);
        void ShowAboutWindow();

        void ShowStartErrorWindow();
        void ShowCombatDebugWindow(CombatDebugWindowViewModel viewModel);
        void CloseCombatDebugWindow();
        void ShowMapMatchDebugWindow(MapMatchDebugWindowViewModel viewModel);
        void CloseMapMatchDebugWindow();
        void ShowMinimapPreviewWindow(MinimapPreviewWindowViewModel viewModel);
        void CloseMinimapPreviewWindow();

        Window? ShowAutoFishingPreviewWindow(AutoFishingPreviewViewModel viewModel);
        void CloseAutoFishingPreviewWindow();

        /// <summary>非模态打开说明文档窗口（Markdown 内容已读入内存），用户可以边看文档边操作主界面。</summary>
        void ShowDocViewer(string title, string markdown);
        /// <summary>模态打开说明文档窗口，阻塞到用户关闭为止；主窗口已加载时作为其所有者。</summary>
        void ShowDocViewerDialog(string title, string markdown);
        /// <summary>Mirror酱 更新声明窗口。返回 true 表示用户同意并继续。</summary>
        bool ShowMirrorDisclaimer();
        /// <summary>Mirror酱 CDK 输入窗口。取消或关闭返回 null。</summary>
        string? ShowMirrorCdkInput();
        /// <summary>
        /// 黑白名单配置窗口。取消或关闭返回 null；
        /// 确认时返回三元组（列表模式, 白名单文本, 黑名单文本）。
        /// </summary>
        (string ListMode, string WhiteText, string BlackText)? ShowListConfig(string listMode, string whiteText, string blackText);
        /// <summary>模态打开字体包下载窗口，关闭后返回；调用方据此刷新字体列表。</summary>
        void ShowFontDownloadWindow();
        /// <summary>调度任务编辑对话框。取消或关闭返回 null，确认时返回编辑后的新对象。</summary>
        SchedulerTaskItem? ShowTaskEdit(SchedulerTaskItem task);
    }
}