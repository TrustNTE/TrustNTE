using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using TrustNTE.Models.Macro;
using TrustNTE.Services;
using TrustNTE.Services.Interfaces;
using TrustNTE.Services.Macro;
using TrustNTE.Views.Windows;
using TrustNTE.Helpers.Presentation;

namespace TrustNTE.ViewModels.Pages
{
    /// <summary>宏列表行（只读展示，无需通知）。</summary>
    public sealed class MacroFileRow
    {
        public string FileName { get; }
        public string DisplayName { get; }
        public string ModifiedText { get; }
        public string SizeText { get; }
        public string StepsText { get; }

        public MacroFileRow(string fileName, string modifiedText, string sizeText, string stepsText)
        {
            FileName = fileName;
            DisplayName = Path.GetFileNameWithoutExtension(fileName);
            ModifiedText = modifiedText;
            SizeText = sizeText;
            StepsText = stepsText;
        }
    }

    public partial class RecordPageViewModel : ObservableObject, IDisposable, TaskRuntimeRegistry.ITaskRuntime
    {
        private readonly AutomationService _automationService;
        private readonly IDialogService _dialogService;
        private readonly IFileDialogService _fileDialogService;
        private readonly IShellService _shellService;
        private readonly MacroPlayer _macroPlayer;
        private readonly ILogService _log;
        private readonly TaskLaneCoordinator _laneCoordinator;
        private readonly DispatcherTimer _timer;

        private IMacroSession? _currentSession;
        private Task? _playTask;

        public string TaskName => "键鼠宏回放";

        private static readonly JsonSerializerOptions MacroJsonOpts = new()
        {
            Converters = { new JsonStringEnumConverter() }
        };

        private static string MacroDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "Macros");

        [ObservableProperty]
        private bool _isRecording;

        [ObservableProperty]
        private bool _isPlaying;

        [ObservableProperty]
        private string _statusText = "准备就绪";

        [ObservableProperty]
        private string _recordTime = "00:00:00";

        // ★ 新增：保存命名 + 自动保存 + 宏列表
        [ObservableProperty]
        private string _macroName = string.Empty;

        [ObservableProperty]
        private bool _autoSaveOnStop = true; // 默认勾选：停止录制即自动保存

        public ObservableCollection<MacroFileRow> MacroFiles { get; } = new();

        public RecordPageViewModel(
            AutomationService automationService,
            IDialogService dialogService,
            IFileDialogService fileDialogService,
            IShellService shellService,
            MacroPlayer macroPlayer,
            ILogService log,
            TaskLaneCoordinator laneCoordinator)
        {
            _automationService = automationService;
            _dialogService = dialogService;
            _fileDialogService = fileDialogService;
            _shellService = shellService;
            _macroPlayer = macroPlayer;
            _log = log;
            _laneCoordinator = laneCoordinator;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += (s, e) =>
            {
                if (IsRecording && _currentSession != null)
                {
                    var ts = TimeSpan.FromMilliseconds(_currentSession.CurrentDuration);
                    RecordTime = ts.ToString(@"hh\:mm\:ss");
                    StatusText = $"正在录制... (事件数: {_currentSession.EventCount})";
                }
                else if (IsPlaying)
                {
                    StatusText = "正在回放...";
                }
            };

            RefreshMacros();
        }

        [RelayCommand]
        private void OpenDirectory()
        {
            Directory.CreateDirectory(MacroDir);
            _shellService.OpenFolder(MacroDir);
        }

        /// <summary>打开宏录制使用指南（Assets\Docs）。</summary>
        [RelayCommand]
        private void OpenDoc()
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Docs", "RecordUsageGuide.md");
            var md = File.Exists(path) ? File.ReadAllText(path) : "# 文档缺失\r\n" + path;
            new DocViewerWindow("宏录制使用指南", md).Show();
        }

        [RelayCommand]
        private async Task ToggleRecordAsync()
        {
            if (!IsRecording)
            {
                // 引擎守卫：未就绪时弹 StartErrorWindow 引导（与调度器/回放一致）
                if (!EngineGuard.EnsureReady()) return;

                // 引擎在跑但窗口未绑定（罕见兜底）
                if (_automationService.CurrentHwnd == IntPtr.Zero)
                {
                    await _dialogService.ShowInfoAsync("无法录制", "请先前往【启动】页面绑定游戏窗口！");
                    return;
                }

                // 录制前清场（防止调度器/任务模块的注入输入被全局钩子录进宏）
                try
                {
                    await _laneCoordinator.PreemptForUserTaskAsync();
                    _log.LogInfo("[录制页] 录制前清场完成");
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[录制页] 录制前清场失败（忽略继续）: {ex.Message}");
                }

                _currentSession = new MacroSession(_automationService.CurrentHwnd);
                IsRecording = true;
                _timer.Start();
            }
            else
            {
                var session = _currentSession;
                if (AutoSaveOnStop && session is { EventCount: > 0 })
                {
                    // ★ 自动保存：不弹窗直接落盘，成功后内部释放并清空会话
                    IsRecording = false;
                    _timer.Stop();
                    StatusText = "正在自动保存…";
                    await SaveSessionAsync(session, silent: true);
                }
                else
                {
                    if (AutoSaveOnStop && session is { EventCount: 0 })
                        _log.LogWarning("[录制页] 自动保存跳过：本次未录到任何事件");
                    StopRecording();
                    StatusText = "录制已停止，请点击保存";
                }
            }
        }

        private void StopRecording()
        {
            IsRecording = false;
            _timer.Stop();
            _currentSession?.Dispose();
        }

        [RelayCommand]
        private async Task SaveRecordAsync()
        {
            if (IsRecording) StopRecording();

            var session = _currentSession;
            if (session == null || session.EventCount == 0)
            {
                await _dialogService.ShowInfoAsync("提示", "没有录制的数据。");
                return;
            }

            await SaveSessionAsync(session);
        }

        /// <summary>保存会话为宏文件。名称框有值→用它（重名自动 -2、-3 递增）；留空→默认名 Nte_年月日_时分秒。不再弹保存对话框，要存别处用列表里的「导出」。</summary>
        private async Task SaveSessionAsync(IMacroSession session, bool silent = false)
        {
            if (!_automationService.TryGetClientRegion(out var gx, out var gy, out var gw, out var gh, out var dpi))
            {
                StatusText = "保存失败：请先绑定游戏窗口";
                await _dialogService.ShowInfoAsync("无法保存", "请先绑定游戏窗口");
                return;
            }

            var info = new MacroInfo { X = gx, Y = gy, Width = gw, Height = gh, RecordDpi = dpi };
            var mergedMacro = session.GetMergedMacro(info);

            // 命名：输入了就用输入（自动编号）；留空用默认名。不再弹对话框。
            var baseName = string.IsNullOrWhiteSpace(MacroName)
                ? $"Nte_{DateTime.Now:yyyyMMdd_HHmmss}"
                : SanitizeFileName(MacroName.Trim());

            Directory.CreateDirectory(MacroDir);
            var filePath = UniqueMacroPath(baseName);
            _log.LogInfo($"[录制页] 保存宏: {Path.GetFileName(filePath)}");

            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                Converters = { new JsonStringEnumConverter() }
            };
            try
            {
                using var fs = File.Create(filePath);
                await JsonSerializer.SerializeAsync(fs, mergedMacro, jsonOptions);
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 保存失败: {ex.Message}");
                StatusText = "保存失败";
                await _dialogService.ShowInfoAsync("保存失败", ex.Message);
                return;
            }

            StatusText = $"已保存: {Path.GetFileName(filePath)}";
            if (!silent) await _dialogService.ShowInfoAsync("成功", "宏已保存！");

            // 录制停止路径会话已 Dispose 但数据仍可读，成功后再释放一次保平安
            session.Dispose();      // 用非空参数释放
            _currentSession = null; // 字段只负责置空

            // 连续保存自动 -2、-3 递增，不用重复输入
            RefreshMacros(); // 列表立即出现新宏
        }

        /// <summary>宏名自动编号：尾部 -数字 先剥掉，再找第一个空位（血条 → 血条-2 → 血条-3…）。</summary>
        private string UniqueMacroPath(string rawName)
        {
            var baseName = System.Text.RegularExpressions.Regex.Replace(rawName, @"-\d+$", "");
            if (string.IsNullOrEmpty(baseName)) baseName = "未命名宏";
            var p = Path.Combine(MacroDir, baseName + ".json");
            for (var n = 2; File.Exists(p); n++)
                p = Path.Combine(MacroDir, $"{baseName}-{n}.json");
            return p;
        }

        private static string SanitizeFileName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        // ---------- 宏列表 ----------

        /// <summary>扫描宏目录生成列表（按修改时间倒序；解析失败的标「损坏」）。</summary>
        [RelayCommand]
        private void RefreshMacros()
        {
            MacroFiles.Clear();
            Directory.CreateDirectory(MacroDir);
            foreach (var f in Directory.GetFiles(MacroDir, "*.json").OrderByDescending(File.GetLastWriteTime))
            {
                var fi = new FileInfo(f);
                var steps = TryReadStepCount(f);
                MacroFiles.Add(new MacroFileRow(
                    fi.Name,
                    fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    fi.Length < 1024 ? $"{fi.Length} B" : $"{fi.Length / 1024.0:F1} KB",
                    steps < 0 ? "损坏" : $"{steps} 步"));
            }
        }

        private static int TryReadStepCount(string path)
        {
            try
            {
                var mf = JsonSerializer.Deserialize<MacroFile>(File.ReadAllText(path), MacroJsonOpts);
                var n = mf?.MacroEvents.Count ?? 0;
                return n == 0 ? -1 : n;
            }
            catch { return -1; } // 解析失败按损坏显示，不让单个坏文件炸整个列表
        }

        [RelayCommand]
        private async Task ReplayMacroAsync(MacroFileRow? row)
        {
            if (row == null) return;
            if (IsPlaying) { await _dialogService.ShowInfoAsync("提示", "正在回放中，请先停止。"); return; }
            if (!EngineGuard.EnsureReady()) return;
            await PlayFromFileAsync(Path.Combine(MacroDir, row.FileName));
        }

        /// <summary>用系统默认编辑器打开宏 JSON（可视化编辑器为后续功能）。</summary>
        [RelayCommand]
        private void EditMacro(MacroFileRow? row)
        {
            if (row == null) return;
            var path = Path.Combine(MacroDir, row.FileName);
            if (!File.Exists(path)) { RefreshMacros(); return; }
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 打开宏文件失败: {ex.Message}");
            }
        }

        [RelayCommand]
        private void RenameMacro(MacroFileRow? row)
        {
            if (row == null || IsPlaying) return;
            var oldPath = Path.Combine(MacroDir, row.FileName);
            if (!File.Exists(oldPath)) { RefreshMacros(); return; }

            var newName = RenameDialog.Show("重命名宏", row.DisplayName);
            if (string.IsNullOrWhiteSpace(newName)) return;
            newName = SanitizeFileName(newName.Trim());

            var newPath = Path.Combine(MacroDir, newName + ".json");
            if (string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(newPath))
            {
                _log.LogWarning($"[录制页] 重命名失败：「{newName}」已存在");
                return;
            }
            try
            {
                File.Move(oldPath, newPath);
                _log.LogInfo($"[录制页] 已重命名: {row.FileName} → {newName}.json");
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 重命名失败: {ex.Message}");
            }
            RefreshMacros();
        }

        [RelayCommand]
        private async Task DeleteMacroAsync(MacroFileRow? row)
        {
            if (row == null || IsPlaying) return;
            var path = Path.Combine(MacroDir, row.FileName);

            if (!await UiMessageBox.ConfirmAsync("删除宏",
                    $"确定删除宏「{row.DisplayName}」吗？此操作不可恢复。"))
                return;

            try
            {
                File.Delete(path);
                _log.LogInfo($"[录制页] 已删除宏: {row.FileName}");
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 删除失败: {ex.Message}");
            }
            RefreshMacros();
        }

        /// <summary>导出：把宏另存到任意位置（分享给别人）。</summary>
        [RelayCommand]
        private void ExportMacro(MacroFileRow? row)
        {
            if (row == null) return;
            var src = Path.Combine(MacroDir, row.FileName);
            if (!File.Exists(src)) { RefreshMacros(); return; }

            var target = _fileDialogService.PickSaveFile("宏文件 (*.json)|*.json", row.FileName, MacroDir);
            if (target == null) return;
            if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(src), StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                File.Copy(src, target, overwrite: true);
                _log.LogInfo($"[录制页] 已导出宏到: {target}");
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 导出失败: {ex.Message}");
            }
        }

        /// <summary>导入：把别处的宏复制进 MacroDir（与调度器「选择宏文件」同模式）。</summary>
        [RelayCommand]
        private void ImportMacro()
        {
            var path = _fileDialogService.PickOpenFile("宏文件 (*.json)|*.json", MacroDir);
            if (path == null) return;
            Directory.CreateDirectory(MacroDir);
            var fileName = Path.GetFileName(path);
            var target = Path.Combine(MacroDir, fileName);
            if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Copy(path, target, overwrite: true); }
                catch (Exception ex)
                {
                    _log.LogError($"[录制页] 导入失败: {ex.Message}");
                    return;
                }
            }
            _log.LogInfo($"[录制页] 已导入宏: {fileName}");
            RefreshMacros();
        }

        // ---------- 回放 ----------

        /// <summary>选择宏文件回放；再次点击停止并释放所有按键。</summary>
        [RelayCommand]
        private async Task TogglePlayAsync()
        {
            if (IsPlaying)
            {
                _macroPlayer.Stop();
                StatusText = "回放已停止";
                return;
            }

            if (IsRecording)
            {
                await _dialogService.ShowInfoAsync("提示", "请先停止录制再回放宏。");
                return;
            }

            if (!EngineGuard.EnsureReady()) return;

            var path = _fileDialogService.PickOpenFile("宏文件 (*.json)|*.json", MacroDir);
            if (path == null) return;

            await PlayFromFileAsync(path);
        }

        /// <summary>加载并回放指定宏文件（按钮选文件与列表回放共用一条路径）。</summary>
        private async Task PlayFromFileAsync(string path)
        {
            if (IsRecording)
            {
                await _dialogService.ShowInfoAsync("提示", "请先停止录制再回放宏。");
                return;
            }

            MacroFile macro;
            try
            {
                macro = JsonSerializer.Deserialize<MacroFile>(await File.ReadAllTextAsync(path), MacroJsonOpts)
                        ?? throw new InvalidOperationException("宏文件内容为空");
                if (macro.MacroEvents.Count == 0) throw new InvalidOperationException("宏文件没有事件");
                if (macro.Info.Width <= 0 || macro.Info.Height <= 0) throw new InvalidOperationException("宏文件缺少画面尺寸信息");
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 读取宏失败: {ex.Message}");
                await _dialogService.ShowInfoAsync("无法回放", $"读取宏文件失败：{ex.Message}");
                return;
            }

            var hwnd = _automationService.CurrentHwnd;
            if (hwnd == IntPtr.Zero || !_automationService.TryGetClientRegion(out _, out _, out var w, out var h, out _))
            {
                await _dialogService.ShowInfoAsync("无法回放", "请先绑定游戏窗口并开启截图引擎。");
                return;
            }

            try
            {
                await _laneCoordinator.PreemptForUserTaskAsync();
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[录制页] 启动前清场失败（忽略继续）: {ex.Message}");
            }

            _playTask = _macroPlayer.PlayAsync(macro, hwnd, w, h);
            IsPlaying = true;
            _timer.Start();
            StatusText = "正在回放...";

            TaskRuntimeRegistry.Register(this);
            try
            {
                await _playTask;
                StatusText = "回放完成";
            }
            catch (OperationCanceledException)
            {
                StatusText = "回放已停止";
            }
            catch (Exception ex)
            {
                StatusText = "回放失败";
                _log.LogError($"[录制页] 回放失败: {ex.Message}");
                await _dialogService.ShowInfoAsync("回放失败", ex.Message);
            }
            finally
            {
                TaskRuntimeRegistry.Unregister(this);
                _playTask = null;
                IsPlaying = false;
                _timer.Stop();
            }
        }

        /// <summary>供任务车道在启动其它任务时停止回放。</summary>
        public async Task StopAsync(TimeSpan timeout)
        {
            _macroPlayer.Stop();
            var task = _playTask;
            if (task != null)
                try { await task.WaitAsync(timeout); } catch { /* 等待超时不影响停止结果 */ }
        }

        /// <summary>宏回放需要用户选择文件，不参与守护恢复。</summary>
        public bool TryStart() => false;

        public void Dispose()
        {
            _timer.Stop();
            if (IsPlaying) _macroPlayer.Stop();
            StopRecording();
        }
    }
}