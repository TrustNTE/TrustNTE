using CommunityToolkit.Mvvm.Input;
using System;
using TrustNTE.Helpers;

namespace TrustNTE.ViewModels.Pages
{
    public partial class StartPageViewModel
    {
        [RelayCommand]
        private void BrowseGamePath()
        {
            // 文件对话框经服务弹出：VM 不再引用 Microsoft.Win32 的对话框类型，单测可以替换
            var path = _fileDialogService.PickOpenFile("可执行文件 (*.exe)|*.exe", title: "请选择异环启动器");
            if (path != null) GamePath = path;
        }

        [RelayCommand]
        private void AutoDetectGamePath()
        {
            var path = RegistryHelper.FindLauncherPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                GamePath = path;
                _logService.Log($"自动获取成功！启动器路径: {path}");
            }
            else
            {
                _logService.LogError("自动获取失败，注册表中未找到异环启动器，请手动浏览。");
            }
        }
    }
}