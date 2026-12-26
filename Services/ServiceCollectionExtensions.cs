using Microsoft.Extensions.DependencyInjection;
using TrustNTE.Helpers;   // AutoFishingPreviewRenderer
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
using TrustNTE.Services.Templates;
using TrustNTE.Services.VersionActivity;
using TrustNTE.ViewModels;
using TrustNTE.ViewModels.Pages;
using TrustNTE.ViewModels.Pages.VersionActivity.FishingCatchBattle;
using TrustNTE.Views;
using TrustNTE.Views.Pages;
using TrustNTE.Views.Pages.VersionActivity.FishingCatchBattle;
using Wpf.Ui;
using Wpf.Ui.DependencyInjection;

namespace TrustNTE.Services
{
    /// <summary>
    /// 服务的分区注册。原先这约 190 行全部堆在 App.OnStartup 里，每加一个模块都要回头改启动流程；
    /// 现在按「基础服务 / 任务模块 / ViewModel / 视图」四组拆开，OnStartup 只负责按顺序调用这四组。
    /// 补充：AddSingleton / AddTransient 只是登记类型，实例在第一次被解析时才创建；真正决定
    /// “启动时就构造哪些对象”的，是 OnStartup 里显式 GetRequiredService 的那几项和主窗口的依赖链。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 基础服务：配置、日志、输入、截图、窗口/对话框、导航、本地 API 等所有模块共用的单例。
        /// </summary>
        public static IServiceCollection AddTrustNteCore(this IServiceCollection services)
        {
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
            services.AddSingleton<IStartPageNavigator, StartPageNavigator>();   // 文档窗口 / 引导窗里的应用内跳转
            services.AddSingleton<IModelDownloadService, ModelDownloadService>();
            services.AddSingleton<IDialogService, DialogService>();
            services.AddSingleton<IFileDialogService, FileDialogService>();
            services.AddSingleton<IShellService, ShellService>();
            services.AddSingleton<IMapMatchService, MapMatchService>();
            services.AddSingleton<IPositionService, TrustNTE.Services.Position.PositionService>();
            services.AddSingleton<IHeadingService, TrustNTE.Services.Heading.MinimapHeadingService>();

            services.AddSingleton<IInputRouter, InputRouter>();
            services.AddSingleton<NteRenderContextManager>();
            services.AddSingleton<ICoordinateMapper, CoordinateMapper>();
            services.AddSingleton<TrustNTE.Services.Interfaces.IFontService, TrustNTE.Services.Fonts.FontService>();
            services.AddSingleton<TrustNTE.Services.Interfaces.IFontDownloadService, TrustNTE.Services.Fonts.FontDownloadService>();

            services.AddHttpClient<IRedeemCodeService, RedeemCodeService>();
            services.AddSingleton<IRedeemWindowService, RedeemWindowService>();
            services.AddSingleton<IDispatcherService, DispatcherService>();   // WPF UI 线程助手，保留
            services.AddSingleton<IClipboardService, ClipboardService>();
            services.AddSingleton<IStartupService, StartupService>();
            services.AddSingleton<LocalApiService>();
            // 抽卡分析抓包引擎
            services.AddSingleton<TrustNTE.Services.Interfaces.IGachaCaptureService, TrustNTE.Services.Gacha.GachaCaptureService>();

            // 导航与全局快捷键基础设施
            services.AddNavigationViewPageProvider();
            services.AddSingleton<INavigationService, NavigationService>();
            services.AddSingleton<IHotKeyService, HotKeyService>();

            return services;
        }

        /// <summary>
        /// 任务模块：各自动化任务的引擎、图集模板、守护，以及任务模块的 VM。
        /// </summary>
        public static IServiceCollection AddTaskModules(this IServiceCollection services)
        {
            services.AddSingleton<TrustNTE.Services.NteAutoDungeonTemplateService>(); // 自动副本图集
            // 副本进本：共用引擎 + 每副本一个薄 Flow
            services.AddSingleton<TrustNTE.Services.Dungeon.DungeonFlowEngine>();
            services.AddSingleton<TrustNTE.Services.Dungeon.ExperienceDungeonFlow>();
            services.AddSingleton<TrustNTE.Services.Dungeon.AbilityMaterialDungeonFlow>();
            services.AddSingleton<TrustNTE.Services.Dungeon.ArcPlateDungeonFlow>();
            services.AddSingleton<TrustNTE.Services.Dungeon.EmptyCurtainDungeonFlow>();
            services.AddSingleton<TrustNTE.Services.Dungeon.PilgrimageDungeonFlow>();
            services.AddSingleton<TrustNTE.Services.Dungeon.HuntDungeonFlow>();

            // 服务区（版本活动）
            services.AddSingleton<IVersionActivityCatalogService, VersionActivityCatalogService>();
            services.AddSingleton<IVersionActivityStateService, VersionActivityStateService>();
            services.AddSingleton<NteFishingCatchBattleTemplateService>();
            // 鱼获大作战配置：与 AppConfig.FishingCatchBattle 同实例，Runner 与 VM 共享、随 AppConfig 持久化
            services.AddSingleton(sp => sp.GetRequiredService<TrustNTE.Services.Interfaces.IConfigService>().Load().FishingCatchBattle);
            services.AddSingleton<SpearFishRunner>();

            // 每日活跃度
            services.AddSingleton<TrustNTE.Services.Triggers.DailyActiveTrigger>();
            // 环合检测（JS vision.HuanHe 数据源；与 QEnergyDetector 同级同构）
            services.AddSingleton<TrustNTE.Services.Triggers.HuanHeDetector>();

            // 工具箱
            services.AddSingleton<TrustNTE.Services.Toolkit.DevToolsWindowService>();
            services.AddSingleton<TrustNTE.Services.Interfaces.IToolkitService, TrustNTE.Services.Toolkit.ToolkitService>();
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

            // 一键兑换
            services.AddSingleton<TrustNTE.Services.AutoRedeemCode.RedemptionTemplateService>();
            services.AddSingleton<TrustNTE.Services.AutoRedeemCode.IRedemptionService,
                                  TrustNTE.Services.AutoRedeemCode.RedemptionService>();

            // 任务模块 VM（全部单例：页面来回切换时保留各任务的设置与运行状态）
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

            // 注册快捷键统筹服务（热键到各页面 VM 的入口，按键触发时按需解析 VM）
            services.AddSingleton<HotkeyCoordinatorService>();

            return services;
        }

        /// <summary>
        /// 页面与窗口的 ViewModel。
        /// </summary>
        public static IServiceCollection AddViewModels(this IServiceCollection services)
        {
            // 版本活动页的 VM 用 Transient：每次从容器解析它的视图时都得到一个全新的 VM，页面之间不共享状态。
            // 注意：页面实例是否被导航控件缓存复用由 WPF-UI 决定，这里不做“页面关闭即释放”的假设；
            // Dispose 里的事件解绑是兜底，保证实例被丢弃后不再收到事件。其余页面 VM 均为单例。
            services.AddTransient<VersionActivityPageViewModel>();
            services.AddTransient<FishingCatchBattleViewModel>();

            services.AddSingleton<MainWindowViewModel>();
            services.AddSingleton<StartPageViewModel>();
            services.AddSingleton<SettingsPageViewModel>();
            services.AddSingleton<RealTimePageViewModel>();
            services.AddSingleton<MapTrackingPageViewModel>();
            services.AddSingleton<SchedulerViewModel>();        // 调度器页
            services.AddSingleton<JsScriptViewModel>();         // JS 脚本页
            services.AddSingleton<RecordPageViewModel>();
            services.AddSingleton<PathPlayerPageViewModel>();   // 路线走位页（闭环 PathPlayer）
            services.AddSingleton<GachaAnalysisPageViewModel>(); // 抽卡分析页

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

            // 兑换码窗口 VM
            services.AddSingleton<TrustNTE.ViewModels.RedeemCodeWindowViewModel>();

            // DPS 窗口（同进程独立窗口 + MVVM，VM 全部单例）
            services.AddSingleton<TrustNTE.Services.Dps.DpsUiOptionsStore>();
            services.AddSingleton<TrustNTE.ViewModels.Dps.DpsSettingsViewModel>();
            services.AddSingleton<TrustNTE.ViewModels.Dps.DpsRiskViewModel>();
            services.AddSingleton<TrustNTE.ViewModels.Dps.DpsDashboardViewModel>();
            services.AddSingleton<TrustNTE.ViewModels.Dps.DpsCharacterDetailViewModel>();
            services.AddSingleton<TrustNTE.ViewModels.Dps.DpsWindowViewModel>();
            services.AddSingleton<IDpsWindowService, TrustNTE.Services.Dps.DpsWindowService>();

            // 工具箱 VM
            services.AddSingleton<TrustNTE.ViewModels.Toolkit.ToolkitSectionViewModel>();
            services.AddSingleton<TrustNTE.ViewModels.DevToolsWindowViewModel>();
            services.AddSingleton<TrustNTE.ViewModels.ScreenshotEditorViewModel>();

            return services;
        }

        /// <summary>
        /// 页面视图与主窗口。
        /// </summary>
        public static IServiceCollection AddViews(this IServiceCollection services)
        {
            // 版本活动视图（Transient）
            services.AddTransient<VersionActivityPage>();
            services.AddTransient<FishingCatchBattleView>();

            // 页面视图（Transient）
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
            services.AddTransient<GachaAnalysisPage>();         // 抽卡分析页
            services.AddTransient<AssistantPage>();
            services.AddTransient<HotKeySettingsPage>();
            services.AddTransient<SearchPage>();

            // 主窗口（单例）
            services.AddSingleton<MainWindow>();

            return services;
        }
    }
}
