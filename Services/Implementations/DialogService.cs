using System;
using System.Threading.Tasks;
using TrustNTE.Helpers.Presentation;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Windows;
using TrustNTE.Views.Windows;

namespace TrustNTE.Services.Implementations
{
    public class DialogService : IDialogService
    {
        private readonly IConfigService _configService;
        private readonly ILogService _logService;

        public DialogService(IConfigService configService, ILogService logService)
        {
            _configService = configService;
            _logService = logService;
        }

        public async Task ShowInfoAsync(string title, string content)
        {
            await UiMessageBox.InfoAsync(title, content, okText: "确定");
        }

        public Task<bool> ShowConfirmAsync(string title, string content, string confirmText = "确定", string cancelText = "取消")
        {
            return UiMessageBox.ConfirmAsync(title, content, confirmText, cancelText);
        }

        public Task<string?> ShowInputAsync(string title, string? initialText = null)
        {
            // RenameDialog 是模态同步对话框；调用方都是 UI 线程上的命令，这里直接弹出，
            // 用 Task 包装是为了让 ViewModel 只依赖可替换的接口，单测里可以替换成返回固定值的实现。
            return Task.FromResult(RenameDialog.Show(title, initialText ?? string.Empty));
        }

        public Task<string?> ShowColorPickerAsync(string? currentHex = null)
        {
            using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };

            try
            {
                if (!string.IsNullOrEmpty(currentHex))
                    dialog.Color = System.Drawing.ColorTranslator.FromHtml(currentHex);
            }
            catch
            {
                // 当前值不是合法颜色串时让对话框使用系统默认色，不因为一个显示值阻断取色
            }

            return Task.FromResult(dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                ? $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}"
                : null);
        }

        public Task ShowNetworkSettingsAsync()
        {
            NetworkSettingsWindow.ShowInstance(new NetworkSettingsViewModel(_configService, _logService));
            return Task.CompletedTask;
        }
    }
}
