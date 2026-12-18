using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TrustNTE.Helpers;

namespace TrustNTE.Services.Game
{
    /// <summary>
    /// 读取异环启动器日志 NTEGame.log，替代启动阶段的截图模板识别。
    /// 只读日志，不修改游戏/启动器任何文件。
    /// </summary>
    public sealed class NteLauncherLogReader
    {
        private const int TailBytes = 512 * 1024;

        private readonly object _gate = new();
        private string? _logPath;
        private string _statusText = "未初始化";

        private static readonly Regex RoleIdRegex = new(@"""roleId""\s*:\s*""(?<v>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex SceneRegex = new(@"""sceneName""\s*:\s*""(?<v>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex PosRegex = new(@"""rolePosition""\s*:\s*""(?<v>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex NeedBytesRegex = new(@"needDownloadBytes\s*:\s*(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex PidRegex = new(@"\bpid:(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public sealed record Snapshot
        {
            public bool LogAvailable { get; init; }
            public bool LauncherReady { get; init; }
            public bool NeedUpdate { get; init; }
            public bool Updating { get; init; }
            public bool GameStarted { get; init; }
            public int? GamePid { get; init; }
            public bool GameWindowReady { get; init; }
            public bool LoginSuccess { get; init; }
            public bool InGame { get; init; }
        }

        public string StatusText
        {
            get { lock (_gate) return _statusText; }
        }

        /// <summary>
        /// 绑定日志路径。launcherExePath 可以是 NTELauncher 目录下的 NTEGame.exe，
        /// 也可以是安装根目录的 NTELauncher.exe。
        /// </summary>
        public bool Bind(string? launcherExePath = null)
        {
            lock (_gate)
            {
                var candidates = new List<string>();

                if (!string.IsNullOrWhiteSpace(launcherExePath) && File.Exists(launcherExePath))
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(launcherExePath));
                    if (!string.IsNullOrEmpty(dir))
                    {
                        candidates.Add(Path.Combine(dir, "UserData", "Log", "NTEGame.log"));
                        candidates.Add(Path.Combine(dir, "NTELauncher", "UserData", "Log", "NTEGame.log"));
                    }
                }

                var detected = RegistryHelper.FindLauncherPath();
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(detected));
                    if (!string.IsNullOrEmpty(dir))
                        candidates.Add(Path.Combine(dir, "UserData", "Log", "NTEGame.log"));
                }

                var found = candidates.FirstOrDefault(File.Exists);
                _logPath = found;
                _statusText = found == null ? "未找到 NTEGame.log" : $"已绑定 {found}";
                return found != null;
            }
        }

        public Snapshot Refresh()
        {
            lock (_gate)
            {
                if (_logPath == null && !Bind())
                    return new Snapshot();

                string[] lines;
                try
                {
                    using var fs = new FileStream(_logPath!, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);

                    long start = Math.Max(0, fs.Length - TailBytes);
                    fs.Position = start;
                    var buf = new byte[fs.Length - start];
                    int read = 0;
                    while (read < buf.Length)
                    {
                        int n = fs.Read(buf, read, buf.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }

                    // ASCII 标记不受 GBK/UTF-8 中文差异影响；用 UTF8 容错解码即可。
                    var text = Encoding.UTF8.GetString(buf, 0, read);
                    lines = text.Split('\n');
                }
                catch (Exception ex)
                {
                    _statusText = $"读取失败: {ex.Message}";
                    return new Snapshot();
                }

                int ready = -1, launch = -1, updateBegin = -1, updateFinish = -1;
                int gameStart = -1, gameReady = -1, loginOk = -1, logout = -1;
                int validRole = -1, emptyRole = -1, needUpdateLine = -1;
                int? pid = null;

                for (int i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];

                    if (line.Contains("all ready, wait for start game", StringComparison.OrdinalIgnoreCase))
                        ready = i;
                    if (line.Contains("[GameClientAgent::launchGame]  start game", StringComparison.OrdinalIgnoreCase))
                        launch = i;
                    if (line.Contains("GameClientAgent::beginUpdateGame", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("onBeginAutoInstllOrUpdateGame", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("New version found", StringComparison.OrdinalIgnoreCase))
                        updateBegin = i;
                    if (line.Contains("onUpdateFinish", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("update finished with error", StringComparison.OrdinalIgnoreCase))
                        updateFinish = i;
                    if (line.Contains("GameLifecycleMgr::createProcess] run game", StringComparison.OrdinalIgnoreCase))
                    {
                        gameStart = i;
                        var m = PidRegex.Match(line);
                        if (m.Success && int.TryParse(m.Groups[1].Value, out var p)) pid = p;
                    }
                    if (line.Contains("processGameWnd] gameReady", StringComparison.OrdinalIgnoreCase))
                        gameReady = i;
                    if (line.Contains("user login success", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("onNotifyLoginSuccess", StringComparison.OrdinalIgnoreCase))
                        loginOk = i;
                    if (line.Contains("onUserLoginLost", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("gameRunning] game wnd is bad", StringComparison.OrdinalIgnoreCase))
                        logout = i;

                    if (line.Contains("onBaseResCheckFinished", StringComparison.OrdinalIgnoreCase) &&
                        NeedBytesRegex.Match(line) is { Success: true } bm &&
                        int.TryParse(bm.Groups[1].Value, out var bytes) && bytes > 0)
                        needUpdateLine = i;

                    if (line.Contains("CHDGamePlayerMgr::setRoleInfo", StringComparison.OrdinalIgnoreCase))
                    {
                        // extraInfo 是 JSON 字符串，里面的引号被转义：\"sceneName\":\"...\"
                        var normalized = line.Replace("\\\"", "\"");
                        var scene = SceneRegex.Match(normalized);
                        var pos = PosRegex.Match(normalized);
                        var role = RoleIdRegex.Match(normalized);
                        bool hasRole = role.Success && !string.IsNullOrWhiteSpace(role.Groups["v"].Value);
                        bool hasScene = scene.Success && !string.IsNullOrWhiteSpace(scene.Groups["v"].Value);
                        bool hasPos = pos.Success && !string.IsNullOrWhiteSpace(pos.Groups["v"].Value);

                        if (hasRole && hasScene && hasPos) validRole = i;
                        else emptyRole = i;
                    }
                }

                bool needUpdate = Math.Max(updateBegin, needUpdateLine) > updateFinish;
                bool updating = updateBegin > updateFinish && updateBegin >= 0;
                bool inGame = validRole > Math.Max(emptyRole, logout) &&
                              (loginOk < 0 || validRole > loginOk);

                var snap = new Snapshot
                {
                    LogAvailable = true,
                    LauncherReady = ready > launch,
                    NeedUpdate = needUpdate,
                    Updating = updating,
                    GameStarted = gameStart >= 0,
                    GamePid = pid,
                    GameWindowReady = gameReady >= 0,
                    LoginSuccess = loginOk >= 0,
                    InGame = inGame
                };

                _statusText = $"就绪={snap.LauncherReady} 更新={snap.NeedUpdate}/{snap.Updating} " +
                              $"启动={snap.GameStarted} 窗口={snap.GameWindowReady} 登录={snap.LoginSuccess} 在局内={snap.InGame}";
                return snap;
            }
        }
    }
}
