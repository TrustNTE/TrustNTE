using System.Threading.Tasks;

namespace TrustNTE.Services.Interfaces
{
    /// <summary>
    /// 通用对话框服务。
    /// </summary>
    public interface IDialogService
    {
        /// <summary>
        /// 显示信息提示对话框。
        /// </summary>
        /// <param name="title">标题。</param>
        /// <param name="content">内容。</param>
        Task ShowInfoAsync(string title, string content);

        /// <summary>
        /// 显示确认对话框。
        /// </summary>
        /// <param name="title">标题。</param>
        /// <param name="content">内容。</param>
        /// <param name="confirmText">主按钮文字，默认「确定」；危险操作请显式传「删除」等动词，让用户一眼知道按下会发生什么。</param>
        /// <param name="cancelText">关闭按钮文字，默认「取消」。</param>
        /// <returns>true 表示用户点击了确认，false 表示取消或关闭。</returns>
        Task<bool> ShowConfirmAsync(string title, string content, string confirmText = "确定", string cancelText = "取消");

        /// <summary>
        /// 显示文本输入框（重命名等场景）。
        /// </summary>
        /// <param name="title">标题。</param>
        /// <param name="initialText">输入框初始文本，可为 null。</param>
        /// <returns>用户确认时返回输入的文本（已去掉首尾空白）；取消或关闭返回 null。</returns>
        Task<string?> ShowInputAsync(string title, string? initialText = null);

        /// <summary>
        /// 显示颜色选择器。
        /// </summary>
        /// <param name="currentHex">当前颜色，形如 "#RRGGBB"；非法或为 null 时由对话框使用默认色。</param>
        /// <returns>用户确认时返回 "#RRGGBB"；取消或关闭返回 null。</returns>
        Task<string?> ShowColorPickerAsync(string? currentHex = null);

        /// <summary>
        /// 显示网卡设置 / Npcap 安装引导弹窗（非模态，重复调用只置顶）。
        /// </summary>
        Task ShowNetworkSettingsAsync();
    }

    /// <summary>
    /// 文件对话框服务。
    /// </summary>
    public interface IFileDialogService
    {
        /// <summary>
        /// 弹出保存文件对话框。
        /// </summary>
        /// <param name="filter">文件筛选器。</param>
        /// <param name="defaultName">默认文件名。</param>
        /// <param name="initialDir">初始目录，为 null 或空时使用系统默认目录。</param>
        /// <returns>用户选择的完整文件路径；取消则返回 null。</returns>
        // initialDir 参数  可选，供 DispatcherPageViewModel 导出分组时不强制指定目录使用；
        string? PickSaveFile(string filter, string defaultName, string? initialDir = null);

        /// <summary>
        /// 弹出打开文件对话框。
        /// </summary>
        /// <param name="filter">文件筛选器。</param>
        /// <param name="initialDir">初始目录，为 null 或空时使用系统默认目录。</param>
        /// <param name="title">对话框标题，可为 null（使用系统默认）。</param>
        /// <returns>用户选择的完整文件路径；取消则返回 null。</returns>
        // PickOpenFile，供 DispatcherPageViewModel 导入分组使用，
        // 避免 ViewModel 直接引用 Microsoft.Win32.OpenFileDialog
        string? PickOpenFile(string filter, string? initialDir = null, string? title = null);

        /// <summary>
        /// 弹出选择文件夹对话框。
        /// </summary>
        /// <param name="description">对话框顶部的说明文字。</param>
        /// <param name="initialDirectory">初始目录，为 null 或空时使用系统默认目录。</param>
        /// <returns>用户选择的文件夹路径；取消则返回 null。</returns>
        string? PickFolder(string description, string? initialDirectory = null);
    }

    /// <summary>
    /// 系统外壳服务。
    /// </summary>
    public interface IShellService
    {
        /// <summary>
        /// 用资源管理器打开指定文件夹。
        /// </summary>
        /// <param name="path">文件夹路径。</param>
        void OpenFolder(string path);
    }
}