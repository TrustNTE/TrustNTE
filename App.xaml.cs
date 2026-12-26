using Microsoft.Extensions.DependencyInjection;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TrustNTE.Helpers;
using TrustNTE.Services;
using TrustNTE.Services.Implementations;
using TrustNTE.Services.Interfaces;
using TrustNTE.Services.Interfaces.Implementations;   // LogService
using TrustNTE.ViewModels;
using TrustNTE.Views;
using Wpf.Ui;
using Wpf.Ui.Appearance;




namespace TrustNTE
{
    public partial class App : Application
    {
        public static IServiceProvider ServiceProvider { get; private set; } = null!;

        // 区分 --start 和 --auto 的属性
        private static readonly HashSet<string> _loggedCrashKeys = new();
        public static bool IsAutoStartCommand { get; private set; } = false;  // --auto 或 --start：静默后台
        public static bool IsAutoStartEngine { get; private set; } = false;   // 仅 --start：静默并自动开启引擎

        private static Mutex? _mutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            try { System.IO.Directory.CreateDirectory(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs")); } catch { }

            // 更新器自更新落地：更新器运行时无法覆盖自身，发布包把新版更新器同时放成 TrustNTE.update.exe.new，
            // 由主程序在更新器已退出后启动时换成正式文件，避免主程序内置的 UpdaterSha256 与磁盘上的旧更新器对不上
            TryApplyPendingUpdater();
            _mutex = new Mutex(true, @"Local\TrustNTE_SingleInstance", out bool createdNew);
            if (!createdNew)
            {
                System.Windows.MessageBox.Show("TrustNTE 已经在运行中！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                Environment.Exit(0);
                return;
            }

            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ElevationHelper.EnsureElevated();

            base.OnStartup(e);

            // 分别解析参数
            if (e.Args.Contains("--auto"))
            {
                IsAutoStartCommand = true; // 静默待命
            }
            if (e.Args.Contains("--start"))
            {
                IsAutoStartCommand = true; // 静默隐藏
                IsAutoStartEngine = true;  // 并自动开启截图引擎
            }

            TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                args.SetObserved();
                var ex = args.Exception?.InnerException;
                if (ex is not TaskCanceledException && ex is not OperationCanceledException)
                {
                    Debug.WriteLine($"[全局拦截] 未处理的 Task 异常: {ex?.Message}");
                }
            };

            this.DispatcherUnhandledException += (s, args) =>
            {
                try
                {
                    if (args.Exception is TaskCanceledException || args.Exception is OperationCanceledException)
                    { args.Handled = true; return; }

                    string key = args.Exception.GetType().Name + "|" +
                                 (args.Exception.InnerException?.Message ?? args.Exception.Message);

                    // 只有第一次出现该异常时才写日志
                    if (_loggedCrashKeys.Add(key))
                    {
                        string logDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                        System.IO.Directory.CreateDirectory(logDir);
                        System.IO.File.AppendAllText(
                            System.IO.Path.Combine(logDir, "ui_crash.log"),
                            $"[{DateTime.Now:HH:mm:ss}] {args.Exception}\n---\n");
                    }
                    args.Handled = true;
                }
                catch { args.Handled = true; }
            };

            try
            {
                WaitForUpdaterExit(e.Args);

                // 注册内容已拆到 Services/ServiceCollectionExtensions.cs（基础服务 → 任务模块 → VM → 视图）。
                // 这四步只登记类型，实例要到第一次被解析时才创建，所以调用顺序不影响启动时构造哪些对象。
                var services = new ServiceCollection();
                services.AddTrustNteCore();
                services.AddTaskModules();
                services.AddViewModels();
                services.AddViews();
                ServiceProvider = services.BuildServiceProvider();

                WireTaskLanes();

                var configService = ServiceProvider.GetRequiredService<IConfigService>();
                var config = configService.Load();
                var logServiceForDev = ServiceProvider.GetRequiredService<ILogService>();
                logServiceForDev.VerboseEnabled = config.IsDeveloperMode || Debugger.IsAttached;

                if (config.EnableLocalApi)
                {
                    var apiService = ServiceProvider.GetRequiredService<LocalApiService>();
                    apiService.Start();
                }

                // 字体 / 语言 / 主题必须在创建主窗口之前生效，否则主窗口会用默认值渲染一次再跳变
                ApplyUiEnvironment(config, configService);

                // 强行拉起快捷键统筹服务！启动即生效，无需点开快捷键设置页 启动软件即可使用快捷键
                ServiceProvider.GetRequiredService<HotkeyCoordinatorService>();

                // 「热加载」开关（默认关）：启动后后台线程预加载大地图等重资产。
                // 大地图本身已是后台懒加载（永不卡 UI），这里只是让它提前开始，首次地图匹配零等待。
                if (config.BackgroundPreload)
                    ServiceProvider.GetRequiredService<TrustNTE.Services.Interfaces.IMapMatchService>().Warmup();

                MainWindow mainWindow = ServiceProvider.GetRequiredService<MainWindow>();
                mainWindow.Show();
                if (e.Args.Contains("--dps"))
                    ServiceProvider.GetRequiredService<IDpsWindowService>().ShowDpsAnalyzer();

                if (IsAutoStartCommand)
                {
                    mainWindow.Hide();
                }

                //     如果是 --start，自动开启截图引擎，并将日志写入文件
                if (IsAutoStartEngine)
                {
                    var logService = ServiceProvider.GetRequiredService<ILogService>();
                    try
                    {
                        // 引擎实例由 WireTaskLanes 装配过，这里从容器取同一个单例后启动
                        ServiceProvider.GetRequiredService<AutomationService>().Start();
                        logService.Log("[自启] 已自动开启截图引擎。");
                    }
                    catch (Exception ex)
                    {
                        logService.LogError($"[自启] 引擎启动失败: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"启动失败，错误信息：\n{ex.Message}\n\n堆栈：\n{ex.StackTrace}", "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
                System.Windows.Application.Current.Shutdown();
            }
        }

        /// <summary>
        /// 启动装配：把运行期才能接好的几处关系集中连好。
        /// 这些关系没法只靠构造函数表达（调度器与自动化引擎互相引用、守护服务要主动启动），
        /// 原先它们和一百多行注册代码混在 OnStartup 里；现在单独成方法，阅读启动流程时一眼能看出
        /// “容器建好之后到底接了哪几根线”，也不再有服务自己回到全局容器里找对象。
        /// </summary>
        private void WireTaskLanes()
        {
            // 装配任务车道互斥
            var laneCoordinator = ServiceProvider.GetRequiredService<TaskLaneCoordinator>();
            var automationSvc = ServiceProvider.GetRequiredService<AutomationService>();
            var scheduler = ServiceProvider.GetRequiredService<SchedulerService>();

            laneCoordinator.Bind(scheduler);
            automationSvc.Triggers.ExtraBusyCheck = () => scheduler.IsRunning;
            // 注入断线时的清场钩子
            automationSvc.Supervisor.OnLanesStop = () => scheduler.Stop();

            // 引擎守护在引擎启动失败时要弹引导窗，它依赖的三个对象在这里显式登记，
            // 替代它原先从 App.ServiceProvider 自取的做法，依赖关系在调用处可见。
            EngineGuard.Initialize(
                automationSvc,
                ServiceProvider.GetRequiredService<ILogService>(),
                ServiceProvider.GetRequiredService<IStartPageNavigator>());

            // 鼠标被抢走守卫：任务运行时监测前台，超过阈值暂停任务并弹窗
            ServiceProvider.GetRequiredService<TrustNTE.Services.Game.MouseStealGuardService>().Start();
        }

        /// <summary>
        /// 启动环境：界面字体、界面语言、主题。
        /// 必须在创建主窗口之前完成：字体与主题走的是全局资源，先设置，随后创建的窗口才能直接拿到正确的值。
        /// </summary>
        private void ApplyUiEnvironment(TrustNTE.Models.AppConfig config, IConfigService configService)
        {
            // [界面字体] 应用保存的字体（必须在创建主窗口前；全局样式是 DynamicResource，窗口页面自动跟随）
            try
            {
                var fontService = ServiceProvider.GetRequiredService<TrustNTE.Services.Interfaces.IFontService>();
                string actualFontId = fontService.ApplyFont(config.UiFontId);
                if (actualFontId != config.UiFontId)
                {
                    config.UiFontId = actualFontId; // 回退时把实际生效的 ID 写回配置
                    configService.Save(config);
                }
            }
            catch (Exception fontEx)
            {
                System.Diagnostics.Debug.WriteLine($"[字体] 启动应用字体失败: {fontEx.Message}");
            }

            TranslationService.Instance.LoadLanguage(config.UiLanguage);

            if (config.AppTheme == "浅色")
                ApplicationThemeManager.Apply(ApplicationTheme.Light);
            else if (config.AppTheme == "深色")
                ApplicationThemeManager.Apply(ApplicationTheme.Dark);
            else
                ApplicationThemeManager.Apply(ApplicationTheme.Unknown);
        }

        private void WaitForUpdaterExit(string[] args)
        {
            var arg = args.FirstOrDefault(x => x.StartsWith("--restart-from-pid=", StringComparison.Ordinal));
            if (arg == null) return;

            if (!int.TryParse(arg[(arg.IndexOf('=') + 1)..], out var pid)) return;

            try
            {
                using var oldProc = Process.GetProcessById(pid);
                if (oldProc.ProcessName != "TrustNTE.update") return;
                oldProc.WaitForExit(3000);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }

        private static void TryApplyPendingUpdater()
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                string pending = System.IO.Path.Combine(dir, "TrustNTE.update.exe.new");
                string target = System.IO.Path.Combine(dir, "TrustNTE.update.exe");
                if (!System.IO.File.Exists(pending)) return;

                // 内容相同说明更新器没有变化：直接删掉占位文件，不在安装目录里多留一份更新器
                if (System.IO.File.Exists(target))
                {
                    byte[] pendingHash = System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(pending));
                    byte[] targetHash = System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(target));
                    if (pendingHash.AsSpan().SequenceEqual(targetHash))
                    {
                        System.IO.File.Delete(pending);
                        return;
                    }
                }
                System.IO.File.Move(pending, target, overwrite: true);
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                var autoService = ServiceProvider?.GetService<AutomationService>();

                // ① 幽灵守护收尸：IdleGuard + 引擎 + 派发器，一次性全发停止信号
                //    （_idleGuardCts 从创建起无人取消，只有这里能杀掉守护线程）
                autoService?.ShutdownForExit();

                // ② 任务先停（在引擎停止信号前，避免收尾期又被拉起）
                Task.Run(() => TaskRuntimeRegistry.StopAllAsync(TimeSpan.FromSeconds(2))).Wait(TimeSpan.FromSeconds(2.5));

                // ③ 其余组件发停止信号
                var schedulerSvc = ServiceProvider?.GetService<SchedulerService>();
                schedulerSvc?.Stop();

                var apiService = ServiceProvider?.GetService<LocalApiService>();
                apiService?.Stop();

                // ④ 引擎停止信号（幂等：ShutdownForExit 已 Cancel 过，这里显式表达语义）
                autoService?.Stop();

                // ⑤ [退出生死线] 等引擎 finally 真正跑完再退。
                //    finally 顺序：StopCapture → 等业务闲 → ReleaseAllHeldKeys → ...
                //    没有这一行，进程死在等待窗口内，keyup 永远不会发出——
                //    游戏角色会按着方向键走到天涯海角。
                autoService?.WaitForExit(3000);

                // ⑥ 兜底：抬起所有按住的键（双保险，即使 ⑤ 超时也再抬一次）
                ServiceProvider?.GetService<IInputRouter>()?.ReleaseAllHeldKeys(IntPtr.Zero);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[退出异常] {ex.Message}"); }

            // 配置防抖兜底：Save 只登记 500ms 后写盘，延迟任务会随进程终止而不执行。
            // 用户改完设置立刻关程序时，不补这一次落盘，最后一次改动就会丢。
            try { ServiceProvider?.GetService<IConfigService>()?.Flush(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[退出异常] 配置落盘失败: {ex.Message}"); }

            if (ServiceProvider?.GetService<ILogService>() is LogService logService) logService.Flush();

            // 容器 Dispose 会连带 Dispose 所有 singleton（含 StartPageViewModel：
            // 退订日志事件 + 销毁日志刷新 timer）
            if (ServiceProvider is IDisposable disposable) disposable.Dispose();

            if (_mutex != null)
            {
                try { _mutex.ReleaseMutex(); }
                catch (ApplicationException) { }
                finally { _mutex.Dispose(); _mutex = null; }
            }

            base.OnExit(e);
        }
    }
}
