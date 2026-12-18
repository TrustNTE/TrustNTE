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
using TrustNTE.Services.Dps;
using TrustNTE.Services.Dps.LocalV2;
using TrustNTE.Services.Fishing;
using TrustNTE.Services.Game;
using TrustNTE.Services.Implementations;
using TrustNTE.Services.Interfaces;
using TrustNTE.Services.Interfaces.Implementations;
using TrustNTE.Services.Macro;
using TrustNTE.Services.Scripting;
using TrustNTE.Services.SpearFish;
using TrustNTE.Services.VersionActivity;
using TrustNTE.ViewModels;
using TrustNTE.ViewModels.Pages;
using TrustNTE.ViewModels.Pages.VersionActivity.FishingCatchBattle;
using TrustNTE.Views;
using TrustNTE.Views.Pages;
using TrustNTE.Views.Pages.VersionActivity.FishingCatchBattle;
using Wpf.Ui;
using Wpf.Ui.Appearance;
using Wpf.Ui.DependencyInjection;
using TrustNTE.Services.Templates;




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

                var services = new ServiceCollection();

                // 基础服务
                services.AddSingleton<IConfigService, ConfigService>();
                services.AddSingleton<IGameService, GameService>();
                services.AddSingleton<IInputService, InputService>();
                services.AddSingleton<INteInteractionService, NteInteractionService>();
                services.AddSingleton<ILogService, LogService>();
                services.AddSingleton<IDpsCoreService, DpsLocalEngineV2>();
                services.AddSingleton<IOcrService, OnnxOcrService>();

                services.AddSingleton<LauncherService>();
                services.AddSingleton<AutomationService>();
                services.AddSingleton<IAutomationContext>(sp => sp.GetRequiredService<AutomationService>());
                services.AddSingleton<UpdateService>();
                services.AddSingleton<ScriptEngineService>();
                services.AddSingleton<SchedulerService>();    
                services.AddSingleton<TaskLaneCoordinator>();
                services.AddTransient<MacroPlayer>();   // 调度器与录制页各持独立实例，避免回放状态互相覆盖
                services.AddSingleton<IWindowService, WindowService>();
                services.AddSingleton<IModelDownloadService, ModelDownloadService>();
                services.AddSingleton<IDialogService, DialogService>();
                services.AddSingleton<IFileDialogService, FileDialogService>();
                services.AddSingleton<IShellService, ShellService>();
                services.AddSingleton<IMapMatchService, MapMatchService>();
                services.AddSingleton<IPositionService, TrustNTE.Services.Position.PositionService>();
                services.AddSingleton<IHeadingService, TrustNTE.Services.Heading.MinimapHeadingService>();
                services.AddSingleton<TrustNTE.Services.NteAutoDungeonTemplateService>(); // 自动副本图集
                // 副本进本：共用引擎 + 每副本一个薄 Flow
                services.AddSingleton<TrustNTE.Services.Dungeon.DungeonFlowEngine>();
                services.AddSingleton<TrustNTE.Services.Dungeon.ExperienceDungeonFlow>();
                services.AddSingleton<TrustNTE.Services.Dungeon.AbilityMaterialDungeonFlow>();
                services.AddSingleton<TrustNTE.Services.Dungeon.ArcPlateDungeonFlow>();
                services.AddSingleton<TrustNTE.Services.Dungeon.EmptyCurtainDungeonFlow>();
                services.AddSingleton<TrustNTE.Services.Dungeon.PilgrimageDungeonFlow>();
                services.AddSingleton<TrustNTE.Services.Dungeon.HuntDungeonFlow>();

                services.AddSingleton<TrustNTE.ViewModels.RedeemCodeWindowViewModel>();
                services.AddSingleton<IInputRouter, InputRouter>();
                services.AddSingleton<NteRenderContextManager>();
                services.AddSingleton<ICoordinateMapper, CoordinateMapper>();
                services.AddSingleton<TrustNTE.Services.Interfaces.IFontService, TrustNTE.Services.Fonts.FontService>();
                services.AddSingleton<TrustNTE.Services.Interfaces.IFontDownloadService, TrustNTE.Services.Fonts.FontDownloadService>();

                // 服务区（版本活动）
                services.AddSingleton<IVersionActivityCatalogService, VersionActivityCatalogService>();
                services.AddSingleton<IVersionActivityStateService, VersionActivityStateService>();
                services.AddSingleton<NteFishingCatchBattleTemplateService>();
                // 鱼获大作战配置：与 AppConfig.FishingCatchBattle 同实例，Runner 与 VM 共享、随 AppConfig 持久化
                services.AddSingleton(sp => sp.GetRequiredService<TrustNTE.Services.Interfaces.IConfigService>().Load().FishingCatchBattle);
                services.AddSingleton<SpearFishRunner>();


                // VM 区（Transient —— 页面关闭即释放，Dispose 已解绑事件，无泄漏）
                services.AddTransient<VersionActivityPageViewModel>();
                services.AddTransient<FishingCatchBattleViewModel>();

                // UI 视图区（Transient，与 StartPage 惯例一致）
                services.AddTransient<VersionActivityPage>();
                services.AddTransient<FishingCatchBattleView>();


                //每日活跃度
                services.AddSingleton<TrustNTE.Services.Triggers.DailyActiveTrigger>();
                //环合检测(JS vision.HuanHe 数据源;与 QEnergyDetector 同级同构)
                services.AddSingleton<TrustNTE.Services.Triggers.HuanHeDetector>();




                // ── 工具箱 ──
                services.AddSingleton<TrustNTE.Services.Toolkit.DevToolsWindowService>();
                services.AddSingleton<TrustNTE.Services.Interfaces.IToolkitService, TrustNTE.Services.Toolkit.ToolkitService>();
                services.AddSingleton<TrustNTE.ViewModels.Toolkit.ToolkitSectionViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.DevToolsWindowViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.ScreenshotEditorViewModel>();
                services.AddSingleton<TrustNTE.Services.Toolkit.MagnifierService>();
                services.AddSingleton<TrustNTE.Services.Toolkit.ImageEditorWindowService>();



                // 图集与守护
                services.AddSingleton<FishingTemplateService>();
                services.AddSingleton<AutoStoryTemplateService>();
                services.AddSingleton<NteGameStateTemplateService>();
                services.AddSingleton<NteMacroTemplateService>();
                services.AddSingleton<NteLauncherLogReader>();
                services.AddSingleton<GameSupervisorService>();
                // 主界面自救（房子+气泡=主界面；ESC 自救循环，失败可按设置重启游戏）
                services.AddSingleton<TrustNTE.Services.Detectors.NteSelfRescueTemplateService>();
                services.AddSingleton<TrustNTE.Services.Detectors.NteSelfRescueDetector>();
                services.AddSingleton<TrustNTE.Services.Detectors.NteSelfRescueRunner>();
                // 鼠标被抢走守卫：任务运行时连续被抢 N 次 → 暂停任务 + 弹置顶提示
                services.AddSingleton<TrustNTE.Services.Game.MouseStealGuardService>();
                // 前台闸门：失焦时任务原地挂起（不停止），回到游戏自动继续
                services.AddSingleton<TrustNTE.Services.Game.GameForegroundGate>();

                // 钓鱼模块子服务
                services.AddTransient<FishingBarController>();
                services.AddTransient<AutoFishingPreviewRenderer>();

                services.AddHttpClient<IRedeemCodeService, RedeemCodeService>();
                services.AddSingleton<IRedeemWindowService, RedeemWindowService>();
                services.AddSingleton<IDispatcherService, DispatcherService>();   // WPF UI 线程助手，保留
                services.AddSingleton<IClipboardService, ClipboardService>();
                services.AddSingleton<IStartupService, StartupService>();
                services.AddSingleton<LocalApiService>();
                // 抽卡分析抓包引擎
                services.AddSingleton<TrustNTE.Services.Interfaces.IGachaCaptureService, TrustNTE.Services.Gacha.GachaCaptureService>();


                // ViewModels
                services.AddSingleton<MainWindowViewModel>();
                services.AddSingleton<StartPageViewModel>();
                services.AddSingleton<SettingsPageViewModel>();
                services.AddSingleton<RealTimePageViewModel>();
                services.AddSingleton<MapTrackingPageViewModel>();
                services.AddSingleton<SchedulerViewModel>();        // 调度器页
                services.AddSingleton<JsScriptViewModel>();         // JS 脚本页
                services.AddSingleton<RecordPageViewModel>();
                services.AddSingleton<PathPlayerPageViewModel>();   // 路线走位页（闭环 PathPlayer）
                services.AddSingleton<GachaAnalysisPageViewModel>(); //抽卡分析页
                 // ===== DPS 窗口（同进程独立窗口 + MVVM，VM 全部单例） =====
                services.AddSingleton<TrustNTE.Services.Dps.DpsUiOptionsStore>();
                services.AddSingleton<TrustNTE.ViewModels.Dps.DpsSettingsViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Dps.DpsRiskViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Dps.DpsDashboardViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Dps.DpsCharacterDetailViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Dps.DpsWindowViewModel>();
                services.AddSingleton<IDpsWindowService, TrustNTE.Services.Dps.DpsWindowService>();


                services.AddSingleton<TaskSettingsPageViewModel>();
                services.AddSingleton<AutoDungeonPageViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.DungeonModules.DungeonSettingsViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.DungeonModules.ExperienceDungeonViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.DungeonModules.AbilityMaterialDungeonViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.DungeonModules.ArcPlateDungeonViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.DungeonModules.EmptyCurtainDungeonViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.DungeonModules.PilgrimageDungeonViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.DungeonModules.HuntDungeonViewModel>();
                services.AddSingleton<HotKeySettingsPageViewModel>();
                services.AddTransient<AssistantPageViewModel>();

                // 全局功能搜索（搜索服务 + 搜索页 VM）
                services.AddSingleton<ISearchService, SearchService>();
                services.AddSingleton<SearchPageViewModel>();

                // Task Modules
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoCombatViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoFishingViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoHuntViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoRedeemViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoMusicViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoPawViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoApartmentViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoFountainViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoMarketViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoGiftViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoVolleyballHeartViewModel>();
                services.AddSingleton<TrustNTE.ViewModels.Pages.TaskModules.AutoPilgrimageViewModel>();

                // UI 视图
                services.AddNavigationViewPageProvider();
                services.AddSingleton<INavigationService, NavigationService>();
                services.AddTransient<StartPage>();
                services.AddTransient<SettingsPage>();
                services.AddTransient<RealTimePage>();
                services.AddTransient<TaskSettingsPage>();
                services.AddTransient<AutoDungeonPage>();
                services.AddTransient<SchedulerPage>();             // 调度器页
                services.AddTransient<JsScriptPage>();              // JS 脚本页
                services.AddTransient<RecordPage>();
                services.AddTransient<MapTrackingPage>();           // 地图追踪页
                services.AddTransient<PathPlayerPage>();            // 路线走位（嵌在地图追踪页标签内）
                services.AddTransient<GachaAnalysisPage>(); // 抽卡分析页

                services.AddTransient<AssistantPage>();
                services.AddSingleton<MainWindow>();
                services.AddSingleton<IHotKeyService, HotKeyService>();
                services.AddTransient<HotKeySettingsPage>();
                services.AddTransient<SearchPage>();

                // 一键兑换
                services.AddSingleton<TrustNTE.Services.AutoRedeemCode.RedemptionTemplateService>();
                services.AddSingleton<TrustNTE.Services.AutoRedeemCode.IRedemptionService,
                                      TrustNTE.Services.AutoRedeemCode.RedemptionService>();
                // 注册快捷键统筹服务
                services.AddSingleton<HotkeyCoordinatorService>();
                ServiceProvider = services.BuildServiceProvider();

                // 装配任务车道互斥
                var laneCoordinator = ServiceProvider.GetRequiredService<TaskLaneCoordinator>();
                var automationSvc = ServiceProvider.GetRequiredService<AutomationService>();
                var scheduler = ServiceProvider.GetRequiredService<SchedulerService>();

                laneCoordinator.Bind(scheduler);
                automationSvc.Triggers.ExtraBusyCheck = () => scheduler.IsRunning;
                //注入断线时的清场钩子
                automationSvc.Supervisor.OnLanesStop = () => scheduler.Stop();

                // 鼠标被抢走守卫：任务运行时监测前台，超过阈值暂停任务并弹窗
                ServiceProvider.GetRequiredService<TrustNTE.Services.Game.MouseStealGuardService>().Start();

                var configService = ServiceProvider.GetRequiredService<IConfigService>();
                var config = configService.Load();
                var logServiceForDev = ServiceProvider.GetRequiredService<ILogService>();
                logServiceForDev.VerboseEnabled = config.IsDeveloperMode || Debugger.IsAttached;


                if (config.EnableLocalApi)
                {
                    var apiService = ServiceProvider.GetRequiredService<LocalApiService>();
                    apiService.Start();
                }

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
                        automationSvc.Start();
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
