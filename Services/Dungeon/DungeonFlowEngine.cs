using OpenCvSharp;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Helpers;
using TrustNTE.Models.Dungeon;
using TrustNTE.Models.Pathing;
using TrustNTE.Services.Detectors;
using TrustNTE.Services.Game;
using TrustNTE.Services.Interfaces;
using TrustNTE.Services.Pathing;

namespace TrustNTE.Services.Dungeon
{
    /// <summary>
    /// 副本进本共用引擎（数据驱动）。所有副本 Flow 只负责给出 <see cref="DungeonRoute"/>，
    /// 逐步识别 / 点击 / 校验 / 滚动 / 传送全部在这里统一执行。
    /// <para>
    /// 输入跟随引擎：点击与按键一律走 <see cref="IInputRouter"/>（CurrentDrive，
    /// 即界面选的物理/通用/后台点击），不自作主张写死物理。
    /// <para>
    /// ★ 列表滑动是例外，固定走物理鼠标，与界面选的物理/通用/后台无关：
    /// 游戏列表控件只认真实鼠标消息，通用(UE 注入)/后台(窗口消息)都驱动不了滑动，
    /// 实测切到这两种引擎时点击正常、唯独滑动失效。故滚轮 <see cref="Win32Input.MouseWheel"/>
    /// 与拖拽 <see cref="Win32Input.MouseDrag"/> 一律用 SendInput 真鼠标事件。
    /// 物理鼠标要求游戏窗口在前台，前台闸门在非物理驱动下不拦，因此滑动前额外
    /// 主动把游戏窗口切回前台（<see cref="EnsureForegroundForPhysicalScroll"/>）。
    /// </para>
    /// </para>
    /// </summary>
    public sealed class DungeonFlowEngine
    {
        private const int VkF1 = 0x70;
        private const int PollMs = 150;
        private const int StepTimeoutMs = 15000;
        private const int AfterF1DelayMs = 1200;
        private const int AfterClickMs = 700;
        private const double Threshold = 0.82;

        // 段级重放（这里只留 1 次回退：失败一轮再归一重放一轮）
        private const int MaxReplayAttempts = 2;

        // 段入口校验：按完 F1 后最多等 4×400ms 确认探索指南出现
        private const int GuideAnchorTries = 4;
        private const int GuideAnchorDelayMs = 400;

        // 滚动参数：贵腐巢母所在列表吃滚轮
        private const int ScrollDelta = -360;      // 单次滚动量（负值=向下）
        private const int ScrollIntervalMs = 900;  // 相邻两次滚动间隔

        // 拖拽参数：异象追猎的海囚/囿巢鸟/斑蝶所在列表不吃滚轮，只能按住左键往上拖
        private const int DragDy = -240;           // 单次拖拽垂直位移（负=往上拖，把下方项拖进视野）
        private const int DragSteps = 10;          // 分几步拖，越像真人越容易被列表识别为拖拽
        private const int DragStepDelayMs = 25;    // 每步间隔
        private const int DragIntervalMs = 700;    // 相邻两次拖拽间隔
        private const int DragJumpGuardPx = 120;   // 拖拽中光标相邻两步突跳超过此值 = 玩家甩鼠标，作废本次
        private const int MaxDragAborts = 3;       // 连续作废上限，超过则本步放弃（交上层重放），避免玩家一直占用时死循环

        // 光标偏离列表锚点超过此距离（物理像素）即判定"鼠标被玩家抢走"。
        // 系统抖动远小于该值，玩家手动抓取通常是几百上千像素的位移。
        private const int MouseGrabTolerancePx = 40;

        private readonly AutomationService _automation;
        private readonly IInputRouter _router;
        private readonly ILogService _log;
        private readonly NteAutoDungeonTemplateService _templates;
        private readonly NteSelfRescueRunner _selfRescue;
        private readonly NteSelfRescueDetector _selfRescueDetector;
        private readonly IConfigService _config;
        private readonly GameForegroundGate _gate;
        private readonly IPositionService _position;
        private readonly IHeadingService _heading;

        public DungeonFlowEngine(
            AutomationService automation,
            IInputRouter router,
            ILogService log,
            NteAutoDungeonTemplateService templates,
            NteSelfRescueRunner selfRescue,
            NteSelfRescueDetector selfRescueDetector,
            IConfigService config,
            GameForegroundGate gate,
            IPositionService position,
            IHeadingService heading)
        {
            _automation = automation;
            _router = router;
            _log = log;
            _templates = templates;
            _selfRescue = selfRescue;
            _selfRescueDetector = selfRescueDetector;
            _config = config;
            _gate = gate;
            _position = position;
            _heading = heading;
        }

        public async Task<bool> RunAsync(DungeonRoute route, CancellationToken token)
        {
            var hwnd = _automation.CurrentHwnd;
            if (hwnd == IntPtr.Zero)
            {
                _log.LogError($"[{route.Tag}] 无法启动：请先开启截图器（启动页）");
                return false;
            }

            string drive = _router.CurrentDrive.ToConfigString();

            // 模板预检：缺任何一张直接报清楚，别让用户干等超时（走位/交互步不用图集，跳过）
            foreach (var step in route.Steps)
            {
                if (step.Action is StepAction.Walk or StepAction.Interact) continue;
                if (!_templates.HasTemplate(step.Group))
                {
                    _log.LogError($"[{route.Tag}] 图集缺少模板 {step.Group}（检查 Assets\\Nte_AutoDungeon 的 png/json）");
                    return false;
                }
            }

            for (int attempt = 1; attempt <= MaxReplayAttempts; attempt++)
            {
                token.ThrowIfCancellationRequested();

                // 前台闸门：玩家抢走焦点时原地等，任务不停止、进度不丢
                await _gate.WaitAsync(token);

                // ① 状态归一：只认三个可信落点（主界面 / 探索指南已开 / 已在副本内），其余一律先自救
                var anchor = ResolveAnchor(route);
                _log.LogDebug($"[{route.Tag}] 第 {attempt}/{MaxReplayAttempts} 轮 · 落点={anchor}");

                if (anchor == DungeonAnchor.InDomain)
                {
                    // 已在副本内就不再走"回主界面"流程，否则 ESC 只会打开秘境菜单
                    _log.LogInfo($"[{route.Tag}] 已在副本内（剩余敌人可见），无需进本，直接结束。");
                    return true;
                }

                if (anchor == DungeonAnchor.Unknown)
                {
                    _log.LogDebug($"[{route.Tag}] 落点未知，先自救回主界面");
                    var rescue = await _selfRescue.EnsureMainUiAsync(token);
                    _log.LogDebug($"[{route.Tag}] 自救结果={rescue}");
                    if (rescue is SelfRescueOutcome.Failed or SelfRescueOutcome.Restarting)
                    {
                        _log.LogWarning($"[{route.Tag}] 自救未成功（{rescue}），本次进本放弃。");
                        return false;
                    }
                    anchor = ResolveAnchor(route);
                }

                // ② 到达段入口：主界面按 F1；指南已开绝不能重按（F1 是开关，再按会关掉）
                if (anchor == DungeonAnchor.MainUi)
                {
                    _log.LogInfo($"[{route.Tag}][{drive}] 按 F1 打开探索指南");
                    _router.KeyPress(hwnd, VkF1);
                    await Task.Delay(AfterF1DelayMs, token);
                }
                else if (anchor == DungeonAnchor.GuideOpen)
                {
                    _log.LogInfo($"[{route.Tag}][{drive}] 探索指南已打开，跳过 F1，直接重放步骤");
                }

                //确认不了就不打步骤，免得在错误界面上乱点
                if (!await WaitForGuideAsync(route, token))
                {
                    _log.LogWarning($"[{route.Tag}] 未确认探索指南，第 {attempt}/{MaxReplayAttempts} 轮不执行步骤，准备下一轮");
                    continue;
                }

                // ③ 段内重放：步骤都幂等（Verify 只记日志，列表/前往/传送重复点无副作用），一律从第 0 步走
                if (await ReplayStepsAsync(route, hwnd, drive, token))
                {
                    _log.LogInfo($"[{route.Tag}][{drive}] ✅ 已完成进本流程：{route.Name}");
                    return true;
                }

                _log.LogWarning($"[{route.Tag}] 第 {attempt}/{MaxReplayAttempts} 轮重放未完成，准备下一轮");
            }

            _log.LogError($"[{route.Tag}] 连续 {MaxReplayAttempts} 轮未能进本，放弃。");
            return false;
        }

        /// <summary>
        /// 段内重放：从第 0 步走到最后一步。返回 false 表示某步超时，由外层决定重放还是放弃。
        /// 不做步骤级续跑——状态在游戏里，内存里的步骤号一重启就失配。
        /// </summary>
        private async Task<bool> ReplayStepsAsync(DungeonRoute route, IntPtr hwnd, string drive, CancellationToken token)
        {
            foreach (var step in route.Steps)
            {
                // 走位 / 交互不用图集，单独执行；失败同样交上层重放
                if (step.Action == StepAction.Walk)
                {
                    if (!await WalkStepAsync(route, step, hwnd, drive, token)) return false;
                    continue;
                }
                if (step.Action == StepAction.Interact)
                {
                    if (!await InteractStepAsync(route, step, hwnd, token)) return false;
                    continue;
                }

                var probe = await WaitForTemplateAsync(step, hwnd, drive, token);
                if (probe == null || !probe.Matched)
                {
                    // 超时汇总：把最后看到的最佳分数带出来，并做一次全屏扫描定位真实位置
                    string diag = probe == null
                        ? "无画面帧（截图器未出帧？）"
                        : $"ROI 内最佳分={probe.Score:F3}/阈值{probe.Threshold:F2} 位置({probe.BestLoc.X},{probe.BestLoc.Y})";
                    _log.LogWarning($"[{route.Tag}][{drive}] 步骤「{step.LogText}」等待 {StepTimeoutMs / 1000}s 未识别到 {step.Group}，已中止｜{diag}");
                    ScanWholeScreenForDiagnosis(step, drive);
                    return false;
                }
                var hit = probe.Hit;

                var hitRect = hit.Value;
                switch (step.Action)
                {
                    case StepAction.Verify:
                        // 认证页 / 探索指南：只证明"找到了 XX 页面"，不点击，避免乱点或走丢
                        _log.LogInfo($"[{route.Tag}][{drive}] 找到了 {step.LogText} [定位({hitRect.X},{hitRect.Y})]");
                        break;

                    case StepAction.Teleport:
                    case StepAction.Click:
                    default:
                        // 发送前再一次过闸门：确保按键/点击落在游戏窗口上，而不是玩家正在用的程序
                        await _gate.WaitAsync(token);
                        var (cx, cy) = ClickCenter(hitRect);
                        var (px, py) = _router.ClickLogical(hwnd, cx, cy);
                        string act = step.Action == StepAction.Teleport ? "传送" : "点击";
                        _log.LogInfo($"[{route.Tag}][{drive}] {step.LogText} [{act} · 逻辑({cx},{cy})→客户区({px},{py})]");
                        await Task.Delay(AfterClickMs, token);
                        break;
                }
            }

            return true;
        }

        /// <summary>
        /// 落点探测主界面 / 已在副本内 / 探索指南已开 / 未知。
        /// 顺序有讲究：副本内必须先于"未知"，否则 Unknown 兜底会按 ESC 把玩家退出副本。
        /// </summary>
        private DungeonAnchor ResolveAnchor(DungeonRoute route)
        {
            using var frame = _automation.GetLatestFrame();
            if (frame == null || frame.Empty())
            {
                _log.LogDebug($"[{route.Tag}] 落点探测：无画面帧");
                return DungeonAnchor.Unknown;
            }

            var obs = _selfRescueDetector.Observe(frame);
            if (obs.IsMainUi) return DungeonAnchor.MainUi;

            // 剩余敌人是副本 HUD，命中即认为已进本
            if (obs.Scene == SelfRescueScene.Combat) return DungeonAnchor.InDomain;

            var guide = DungeonSteps.ExplorationGuide;
            if (_templates.HasTemplate(guide.Group) &&
                _templates.MatchAny(frame, guide.Roi, guide.Group, Threshold) != null)
                return DungeonAnchor.GuideOpen;

            _log.LogDebug($"[{route.Tag}] 落点探测：场景={obs.Scene} 可见：{obs.DescribeVisible()}");
            return DungeonAnchor.Unknown;
        }

        /// <summary>段入口校验：轮询确认探索指南在画面上（F1 动画/加载有延迟）。</summary>
        private async Task<bool> WaitForGuideAsync(DungeonRoute route, CancellationToken token,
            int tries = GuideAnchorTries, int delayMs = GuideAnchorDelayMs)
        {
            for (int i = 0; i < tries; i++)
            {
                if (ResolveAnchor(route) == DungeonAnchor.GuideOpen) return true;
                await Task.Delay(delayMs, token);
            }
            return false;
        }

        /// <summary>落点：只认几个可信界面，其余都是 Unknown。</summary>
        private enum DungeonAnchor { Unknown, MainUi, GuideOpen, InDomain }

        /// <summary>
        /// 等待模板命中；需要滚动的步骤会在等待期间周期性向下滚动列表。
        /// 每帧结果写入 DEBUG 通道（需开开发者模式），超时由调用方做全屏诊断。
        /// </summary>
        private async Task<MatchProbe?> WaitForTemplateAsync(DungeonStep step, IntPtr hwnd, string drive, CancellationToken token)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(StepTimeoutMs);
            var nextScrollAt = DateTime.UtcNow.AddMilliseconds(600); // 先给一帧时间匹配当前画面
            var nextProbeLogAt = DateTime.MinValue;   // DEBUG 日志节流：每 600ms 一条，避免刷屏
            int scrollCount = 0;                       // 本步骤已触发的滚动次数（DEBUG 用）
            bool cursorPrepared = false;              // 光标是否已移到列表区（只在首次滚动前做一次）
            Win32Input.POINT scrollAnchor = default;  // 列表锚点（屏幕坐标）：用来判断鼠标是否被玩家抢走
            bool grabActive = false;                  // 当前是否处于"玩家占用鼠标"事件内（同一次占用只提示一条日志）
            int dragAborts = 0;                       // 连续作废次数：拖拽中途玩家抢鼠标，本次不算、重来
            MatchProbe last = new(null, -9, default, 0, Threshold);

            while (DateTime.UtcNow < deadline)
            {
                token.ThrowIfCancellationRequested();

                // 前台闸门：失焦时原地等待，等待时长不计入步骤超时（否则玩家看两眼回来就超时了）
                if (!_gate.IsForeground)
                {
                    var pausedAt = DateTime.UtcNow;
                    await _gate.WaitAsync(token);
                    deadline = deadline.Add(DateTime.UtcNow - pausedAt);
                }

                using (var frame = _automation.GetLatestFrame())
                {
                    if (frame != null && !frame.Empty())
                    {
                        var probe = _templates.MatchWithScore(frame, step.Roi, step.Group, Threshold);
                        last = probe;
                        if (probe.Matched) return probe;

                        // 找图过程全部输出到 DEBUG：步骤/模板/ROI/最佳分/位置/阈值
                        // 开发者模式开才会显示（日志窗口右上角虫子图标）
                        if (DateTime.UtcNow >= nextProbeLogAt)
                        {
                            _log.LogDebug($"[{step.LogText}] 找图 {step.Group} ROI({step.Roi.X},{step.Roi.Y},{step.Roi.Width},{step.Roi.Height}) " +
                                          $"最佳分={probe.Score:F3}/阈值{Threshold:F2} @({probe.BestLoc.X},{probe.BestLoc.Y}) 模板×{probe.TemplatesCompared} 未命中");
                            nextProbeLogAt = DateTime.UtcNow.AddMilliseconds(600);
                        }
                    }
                }

                // 列表下方目标：周期滚动/拖拽，边滚边匹配
                if (step.Scroll != ScrollDirection.None && DateTime.UtcNow >= nextScrollAt)
                {
                    bool isDrag = step.Scroll == ScrollDirection.DragDown;   // 拖拽列表（不吃滚轮的列表）

                    // ★ 滑动固定物理鼠标：先把游戏窗口切到前台（通用/后台驱动下闸门不保证前台），
                    // 否则真鼠标事件会打到前台的其它窗口，滑动无效。
                    EnsureForegroundForPhysicalScroll(hwnd, drive, step.LogText);

                    // 首次滚动前把物理光标移到列表区，否则 SendInput 滚轮作用于光标所在的其它窗口（如 WorkBuddy）
                    if (!cursorPrepared)
                    {
                        scrollAnchor = PrepareCursorForScroll(hwnd, step, drive);
                        cursorPrepared = true;
                    }

                    // ★ 鼠标被玩家抢走的让位处理：
                    // 光标若偏离列表锚点，说明玩家手动接管了鼠标（在玩别的/看别的窗口）。
                    // 此时不注入任何输入、也不强行把光标抢回来（会跟玩家打架），
                    // 而是静默等待配置秒数；到时再把光标移回锚点继续滚动。
                    Win32Input.GetCursorPos(out var curNow);
                    int dx = curNow.X - scrollAnchor.X;
                    int dy = curNow.Y - scrollAnchor.Y;
                    if (dx * dx + dy * dy > MouseGrabTolerancePx * MouseGrabTolerancePx)
                    {
                        int waitSec = (int)Math.Round(_config.Load().Dungeon.MouseGrabWaitSeconds);
                        if (!grabActive)
                        {
                            _log.LogInfo($"[{step.LogText}][鼠标让位] 检测到玩家接管鼠标：" +
                                         $"当前({curNow.X},{curNow.Y}) 偏离列表锚点({scrollAnchor.X},{scrollAnchor.Y}) " +
                                         $"({Math.Sqrt(dx * dx + dy * dy):F0}px)，静默等待 {waitSec}s 后继续（期间不注入任何输入）");
                            grabActive = true;
                        }

                        // 静默等待：不是死等 N 秒，而是"等玩家停手"——光标连续 800ms 不动就立刻接手；
                        // 玩家一直在动就一直让，最长到配置秒数（token 可取消，用户点停止立即退出）。
                        if (waitSec > 0)
                            await WaitPlayerIdleAsync(waitSec, step.LogText, token);

                        // 等满（或配置为 0）后把光标移回列表锚点，继续滚动。
                        // 玩家若在这期间自己把光标放回列表附近，SetCursorPos 落到同一处，无副作用。
                        Win32Input.SetCursorPos(scrollAnchor.X, scrollAnchor.Y);
                        grabActive = false;
                        _log.LogInfo($"[{step.LogText}][鼠标让位] 等待 {waitSec}s 结束，光标已移回列表锚点，继续滚动");

                        nextScrollAt = DateTime.UtcNow;   // 让位结束后立刻滚动一次，不浪费一个 ScrollInterval
                    }
                    else if (grabActive)
                    {
                        // 光标已回到锚点、没有触发让位：说明玩家已归还鼠标，清除占用标记
                        grabActive = false;
                    }

                    // 滚动全过程写入 DEBUG：光标位置 / 滚动量 / 滚动前最佳分
                    // 开发者模式开才显示（日志窗口右上角虫子图标）
                    Win32Input.GetCursorPos(out var curBefore);
                    string how = isDrag ? $"拖拽 dy={DragDy}×{DragSteps}步" : $"滚轮 delta={ScrollDelta}";
                    _log.LogDebug($"[{step.LogText}] 触发向下{(isDrag ? "拖拽" : "滚动")} #{++scrollCount}: {how} " +
                                  $"光标屏幕({curBefore.X},{curBefore.Y}) 操作前最佳分={last.Score:F3}@{last.BestLoc.X},{last.BestLoc.Y}");

                    if (isDrag)
                    {
                        // ★ 带守卫拖拽：每步检查窗口前台 + 光标突跳。
                        // 玩家在拖拽途中抢走鼠标 → 本次作废（守卫已松开左键），不算一次有效滚动。
                        bool dragOk = Win32Input.MouseDragGuarded(
                            DragDy, hwnd, DragJumpGuardPx, out var abortReason, DragSteps, DragStepDelayMs);

                        if (!dragOk)
                        {
                            dragAborts++;
                            // 光标被玩家带走了，先归位到锚点（不注入点击，只移光标）
                            Win32Input.SetCursorPos(scrollAnchor.X, scrollAnchor.Y);

                            if (dragAborts >= MaxDragAborts)
                            {
                                // 玩家持续占用：别死循环，本步放弃、交给上层重放策略
                                _log.LogWarning($"[{step.LogText}][鼠标让位] 拖拽连续 {dragAborts} 次被玩家打断（本次：{abortReason}），" +
                                                $"本步放弃，交上层重放");
                                return last;
                            }

                            int waitSec = (int)Math.Round(_config.Load().Dungeon.MouseGrabWaitSeconds);
                            _log.LogInfo($"[{step.LogText}][鼠标让位] 拖拽中途玩家接管鼠标（{abortReason}），" +
                                         $"本次作废，静默等待 {waitSec}s 后重新拖动（{dragAborts}/{MaxDragAborts}）");
                            grabActive = false;

                            // 静默等待玩家松手：光标静止 800ms 就接手，不再死等满 N 秒
                            var waitStart = DateTime.UtcNow;
                            if (waitSec > 0)
                                await WaitPlayerIdleAsync(waitSec, step.LogText, token);
                            deadline = deadline.Add(DateTime.UtcNow - waitStart);

                            // 等待期间玩家可能切走/再回来，重新确保前台 + 光标归位，然后立刻重拖
                            EnsureForegroundForPhysicalScroll(hwnd, drive, step.LogText);
                            Win32Input.SetCursorPos(scrollAnchor.X, scrollAnchor.Y);
                            nextScrollAt = DateTime.UtcNow;   // 立即重试，不等 DragIntervalMs
                            continue;                         // 本轮作废，不推进 scrollCount / 时间戳
                        }

                        // 拖拽完整完成：清零连续作废计数，把光标放回锚点让下一轮位移判断准确
                        dragAborts = 0;
                        Win32Input.SetCursorPos(scrollAnchor.X, scrollAnchor.Y);
                    }
                    else
                    {
                        Win32Input.MouseWheel(ScrollDelta);
                    }
                    nextScrollAt = DateTime.UtcNow.AddMilliseconds(isDrag ? DragIntervalMs : ScrollIntervalMs);

                    // 操作后再读一次光标位置，确认 SendInput 是否被系统接受/是否被其它窗口吞掉
                    Win32Input.GetCursorPos(out var curAfter);
                    _log.LogDebug($"[{step.LogText}] {(isDrag ? "拖拽" : "滚动")} #{scrollCount} 已发出 光标({curAfter.X},{curAfter.Y})");
                }

                await Task.Delay(PollMs, token);
            }
            return last;
        }

        // ══════════════════════ 传送后：走位 → F 交互 → 确认进本 ══════════════════════

        /// <summary>
        /// 走位步：传送落地后按坐标闭环走到副本门口。
        /// <para>
        /// 不用宏回放：宏是开环（按 W 1.3 秒），网络卡一下就走偏；这里每拍读坐标 + 朝向重新纠偏，
        /// 角色速度、走/冲刺、延迟都只影响耗时，不影响能不能到。
        /// </para>
        /// <para>
        /// 前置条件：抓包定位必须开着（没坐标不猜）；游戏必须在后台可注入的前提下在前台
        /// （PathPlayer 走的是 SendInput 真键鼠，失焦会把 W 打到别的程序）。
        /// </para>
        /// </summary>
        private async Task<bool> WalkStepAsync(DungeonRoute route, DungeonStep step, IntPtr hwnd, string drive, CancellationToken token)
        {
            var tag = $"{route.Tag}[{step.LogText}]";

            if (!step.TargetX.HasValue || !step.TargetY.HasValue)
            {
                _log.LogWarning($"[{tag}] 走位步没给目标坐标，跳过");
                return true;
            }
            if (!_position.IsRunning)
            {
                _log.LogError($"[{tag}] 走位需要抓包定位，但抓包未运行（启动页打开截图引擎/抓包后再试）");
                return false;
            }

            // 传送后有加载/转场：先等定位"新鲜 + 稳定"，否则会拿上一张图的旧坐标算方位，一起步就跑偏
            bool headingWasRunning = _heading.IsRunning;
            if (!headingWasRunning) _heading.Start();
            _position.Acquire("DungeonWalk");

            try
            {
                if (!await WaitPositionSettledAsync(tag, token)) return false;

                // 落地就绪门：定位稳了还不够，朝向得可信、画面得不再滚（黑屏/加载/过场里按键等于乱按）
                if (!await WaitLandingReadyAsync(tag, token)) return false;

                var p0 = _position.Latest;
                if (p0 == null) { _log.LogError($"[{tag}] 无定位数据，走位放弃"); return false; }

                var walkRoute = new PathRoute { Name = step.LogText };
                walkRoute.Waypoints.Add(new PathWaypoint { X = step.TargetX.Value, Y = step.TargetY.Value });

                // 参数：到达半径按步骤给（门口这么近，400cm 会一落地就判到达）；起点门限按实际距离放宽
                var cfg = _config.Load().PathPlayer.Clone();
                if (step.ToleranceCm is > 0) cfg.ArriveRadiusCm = step.ToleranceCm.Value;
                cfg.PositionStaleMs = Math.Max(cfg.PositionStaleMs, 3000);   // 实测静止时样本间隔可达 2s
                // 走位专项调参：这段只有几米，要的是"转得快、停得准"，页面全局默认值不动
                cfg.MaxCountsPerTick = Math.Max(cfg.MaxCountsPerTick, 240);  // ≈17°/拍，玩家转视角后几拍摆正
                cfg.TurnCooldownMs = Math.Min(cfg.TurnCooldownMs, 150);
                cfg.TurnFirstDeg = Math.Min(cfg.TurnFirstDeg, 20);
                cfg.TurnResumeDeg = Math.Min(cfg.TurnResumeDeg, 8);
                cfg.DeadbandDeg = Math.Min(cfg.DeadbandDeg, 4);
                var dx0 = step.TargetX.Value - p0.X;
                var dy0 = step.TargetY.Value - p0.Y;
                var d0 = Math.Sqrt(dx0 * dx0 + dy0 * dy0);
                cfg.StartGateRadiusCm = (int)Math.Min(int.MaxValue - 1, Math.Max(cfg.StartGateRadiusCm, d0 + 2000));

                _log.LogInfo($"[{tag}] 走位：({p0.X:F0},{p0.Y:F0}) → ({step.TargetX.Value:F0},{step.TargetY.Value:F0}) "
                             + $"直线 {d0:F0}cm，到达半径 {cfg.ArriveRadiusCm}cm，驱动={drive}");

                // 是否必须前台，跟界面选的驱动走（与 GameForegroundGate 同一口径）：
                // 物理点击=SendInput 真键鼠，必须前台；通用/后台走注入/窗口消息，后台也能按。
                bool needsForeground = _gate.RequiresForeground;

                if (needsForeground && !await WaitForegroundAsync(hwnd, tag, token))
                {
                    _log.LogError($"[{tag}] 当前是物理驱动且游戏一直不在前台，走位放弃");
                    return false;
                }

                // 按键走 IInputRouter（跟随驱动），只有镜头转动需要真鼠标——不能动时自动降级为保直行
                var actuator = new RoutedPathActuator(_router, hwnd,
                    () => !needsForeground || (hwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() == hwnd),
                    msg => _log.LogDebug($"[{tag}]{msg}"));

                // 最多两次：物理驱动下中途失焦会停止注入（避免按键打到别的程序），等回来再走一遍
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    if (needsForeground && !await WaitForegroundAsync(hwnd, tag, token))
                    {
                        _log.LogError($"[{tag}] 游戏一直不在前台，走位放弃");
                        return false;
                    }

                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var player = new PathPlayer(_position, _heading, actuator, msg => _log.LogInfo(msg));

                    var run = player.RunAsync(walkRoute, cfg, linked.Token);
                    bool focusLost = false;

                    while (!run.IsCompleted)
                    {
                        var done = await Task.WhenAny(run, Task.Delay(2000, CancellationToken.None));
                        if (done == run) break;

                        // 只有依赖前台的驱动才因失焦中止；通用/后台驱动后台照样走
                        if (needsForeground && hwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() != hwnd)
                        {
                            focusLost = true;
                            linked.Cancel();   // 立刻放开 W，别再往别的窗口注入
                            break;
                        }

                        _log.LogDebug($"[{tag}] 走位中：距目标 {player.DistanceToTargetCm:F0}cm");
                    }

                    await run;

                    if (player.State == PathPlayer.RunState.Finished)
                    {
                        _log.LogInfo($"[{tag}] ✅ 已到门口（距目标 {player.DistanceToTargetCm:F0}cm）");
                        return true;
                    }

                    if (!focusLost)
                    {
                        _log.LogWarning($"[{tag}] 走位未完成：{player.AbortReason}");
                        return false;
                    }

                    _log.LogWarning($"[{tag}] 走位途中游戏失焦，已停止注入并松开 W，等回到游戏后重试（{attempt}/2）");
                }

                _log.LogWarning($"[{tag}] 走位重试仍失败");
                return false;
            }
            finally
            {
                _position.Release("DungeonWalk");
                if (!headingWasRunning) _heading.Stop();
            }
        }

        /// <summary>
        /// 交互步：按 F 进副本，然后等"真的进去了"的证据。
        /// 判据用现成的副本内 HUD（剩余敌人），不依赖坐标——进本会切图，坐标那一下不可信。
        /// </summary>
        private async Task<bool> InteractStepAsync(DungeonRoute route, DungeonStep step, IntPtr hwnd, CancellationToken token)
        {
            var tag = $"{route.Tag}[{step.LogText}]";

            if (IsInDomain())
            {
                _log.LogInfo($"[{tag}] 已经在副本内，跳过交互");
                return true;
            }

            int vk = step.KeyCode ?? KeyCode.F;

            for (int i = 1; i <= 3; i++)
            {
                // 物理键同样要过闸门：失焦时按 F 会按到别的程序
                await _gate.WaitAsync(token);

                _router.KeyPress(hwnd, vk, 60);
                _log.LogInfo($"[{tag}] 按 F 交互（{i}/3）");

                // 加载观察期：按完先看画面有没有在切场景。转场里连按 F 是空按，还可能误触别的交互
                if (await WatchSceneTransitionAsync(tag, 2500, token))
                {
                    _log.LogInfo($"[{tag}] 画面在切场景（加载中），不再连按，等副本内 HUD");

                    if (await WaitInDomainAsync(tag, 20000, token))
                    {
                        _log.LogInfo($"[{tag}] ✅ 已进入副本");
                        return true;
                    }

                    _log.LogWarning($"[{tag}] 转场后 20s 仍未见副本内 HUD（{i}/3）");
                    continue;
                }

                // 画面没动：这一下大概率被输入锁/距离吞了，补按一次再判
                _router.KeyPress(hwnd, vk, 60);
                await Task.Delay(600, token);

                if (await WaitInDomainAsync(tag, 15000, token))
                {
                    _log.LogInfo($"[{tag}] ✅ 已进入副本");
                    return true;
                }

                _log.LogWarning($"[{tag}] 按 F 后仍未见副本内 HUD（{i}/3）");
                await Task.Delay(800, token);
            }

            _log.LogWarning($"[{tag}] 交互 3 次仍未进本");
            return false;
        }

        /// <summary>等"已在副本内"的证据（剩余敌人 HUD），期间不注入任何输入。</summary>
        private async Task<bool> WaitInDomainAsync(string tag, int maxMs, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < maxMs)
            {
                token.ThrowIfCancellationRequested();
                if (IsInDomain()) return true;
                await Task.Delay(400, token);
            }

            _log.LogDebug($"[{tag}] 等副本内 HUD 超时（{maxMs / 1000}s）");
            return false;
        }

        /// <summary>是否已在副本内：剩余敌人 HUD 命中即算（与 ResolveAnchor 的 InDomain 同一判据）。</summary>
        private bool IsInDomain()
        {
            using var frame = _automation.GetLatestFrame();
            if (frame == null || frame.Empty()) return false;
            return _selfRescueDetector.Observe(frame).Scene == SelfRescueScene.Combat;
        }

        /// <summary>
        /// 等定位就绪：新鲜（1.5s 内）+ 位置稳定 600ms。
        /// 实测这游戏静止时仍出包，但间隔能到 2s；所以"有坐标但不够新鲜"超过 3s 就先按最近坐标开走，别干等。
        /// </summary>
        private async Task<bool> WaitPositionSettledAsync(string tag, CancellationToken token)
        {
            const int maxMs = 20000;
            const int freshMs = 1500;
            const int stableMs = 600;
            const int staleAcceptMs = 3000;

            var sw = Stopwatch.StartNew();
            long lastLogMs = 0;
            long stableSinceMs = -1;
            double? lx = null, ly = null;

            while (sw.ElapsedMilliseconds < maxMs)
            {
                token.ThrowIfCancellationRequested();

                var p = _position.Latest;
                var age = p is null
                    ? long.MaxValue
                    : DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond - p.Timestamp.Ticks / TimeSpan.TicksPerMillisecond;

                if (p == null || age > freshMs)
                {
                    stableSinceMs = -1;
                    lx = null;
                    ly = null;

                    if (p != null && age <= 8000 && sw.ElapsedMilliseconds >= staleAcceptMs)
                    {
                        _log.LogWarning($"[{tag}] 定位 {age}ms 未更新（静止不发包？），按最近坐标先开走");
                        return true;
                    }
                }
                else if (lx.HasValue && ly.HasValue &&
                         Math.Abs(p.X - lx.Value) < 50 && Math.Abs(p.Y - ly.Value) < 50)
                {
                    if (stableSinceMs < 0) stableSinceMs = sw.ElapsedMilliseconds;
                    if (sw.ElapsedMilliseconds - stableSinceMs >= stableMs) return true;
                }
                else
                {
                    stableSinceMs = -1;
                    lx = p.X;
                    ly = p.Y;
                }

                if (sw.ElapsedMilliseconds - lastLogMs >= 5000)
                {
                    lastLogMs = sw.ElapsedMilliseconds;
                    _log.LogDebug($"[{tag}] 等定位就绪 {sw.Elapsed.TotalSeconds:F0}s（抓包是否开着/是否还在加载？）");
                }

                await Task.Delay(200, token);
            }

            _log.LogWarning($"[{tag}] 定位 {maxMs / 1000}s 未就绪，走位放弃");
            return false;
        }

        /// <summary>
        /// 落地就绪门：传送/过场结束后再起步的三条件。
        /// <para>
        /// 1) 朝向连续 2 帧新鲜且置信度 ≥0.70（加载期小地图在变，朝向会乱跳到 200°+）；
        /// 2) 相邻两帧朝向差 ≤15°（稳定，不是在旋转的过场镜头）；
        /// 3) 画面连续 2 次几乎不变（帧差 ≤3），黑屏/加载/过场都会被这条挡住。
        /// </para>
        /// 三条件全满足才返回 true；15s 不满足就返回 false，宁可不走也不乱按。
        /// </summary>
        private async Task<bool> WaitLandingReadyAsync(string tag, CancellationToken token)
        {
            const int maxMs = 15000;
            const int needSamples = 2;
            const int freshMs = 1200;

            var sw = Stopwatch.StartNew();
            int headOk = 0;
            int stillOk = 0;
            double? lastHead = null;
            long lastLogMs = 0;

            _log.LogInfo($"[{tag}] 传送落地：先确认朝向稳定 + 画面静止再起步");

            while (sw.ElapsedMilliseconds < maxMs)
            {
                token.ThrowIfCancellationRequested();

                var h = _heading.Latest;
                var hAge = h is null
                    ? long.MaxValue
                    : DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond - h.Timestamp.Ticks / TimeSpan.TicksPerMillisecond;
                var fresh = h != null && hAge <= freshMs && h.Confidence >= 0.70;

                if (fresh)
                {
                    var still = lastHead.HasValue && Math.Abs(PathPlayer.Wrap180(h!.HeadingDegrees - lastHead.Value)) <= 15;
                    lastHead = h!.HeadingDegrees;
                    headOk = still ? headOk + 1 : 1;
                }
                else
                {
                    headOk = 0;
                    lastHead = null;
                }

                var diff = SampleFrameDiff();
                stillOk = diff <= 3.0 ? stillOk + 1 : 0;

                if (headOk >= needSamples && stillOk >= needSamples)
                {
                    _log.LogInfo($"[{tag}] 落地就绪（朝向 {lastHead ?? 0:F0}°，画面差 {diff:F1}），开始走位");
                    return true;
                }

                if (sw.ElapsedMilliseconds - lastLogMs >= 3000)
                {
                    lastLogMs = sw.ElapsedMilliseconds;
                    _log.LogDebug($"[{tag}] 等落地稳定 {sw.Elapsed.TotalSeconds:F0}s（朝向 {lastHead:F0}° 帧差 {diff:F1}）");
                }

                await Task.Delay(300, token);
            }

            _log.LogWarning($"[{tag}] 15s 内没等到落地稳定（仍在加载/过场？），为免乱按先不动");
            return false;
        }

        private Mat? _prevSig;
        private readonly object _sigLock = new object();

        /// <summary>画面帧差（0~255）：64×36 灰度图的平均绝对差。用于判"画面静止/正在切场景"。</summary>
        private double SampleFrameDiff()
        {
            try
            {
                using var frame = _automation.GetLatestFrame();
                if (frame == null || frame.Empty()) return 0;

                using var small = new Mat();
                Cv2.Resize(frame, small, new OpenCvSharp.Size(64, 36), interpolation: InterpolationFlags.Area);
                using var gray = new Mat();
                if (small.Channels() == 3) Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);
                else small.CopyTo(gray);

                lock (_sigLock)
                {
                    if (_prevSig == null || _prevSig.Rows != gray.Rows || _prevSig.Cols != gray.Cols)
                    {
                        _prevSig?.Dispose();
                        _prevSig = gray.Clone();
                        return 0;
                    }

                    using var diff = new Mat();
                    Cv2.Absdiff(gray, _prevSig, diff);
                    var mean = Cv2.Mean(diff).Val0;
                    _prevSig.Dispose();
                    _prevSig = gray.Clone();
                    return mean;
                }
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// 按 F 之后的加载观察期：画面连续多次明显变化（帧差 &gt; 8）= 正在切场景。
        /// 返回 true 表示检测到转场（此时不要再按 F，等 HUD 就行）；false 表示画面没动（这一下多半没吃上）。
        /// </summary>
        private async Task<bool> WatchSceneTransitionAsync(string tag, int maxMs, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            int hits = 0;
            double peak = 0;

            while (sw.ElapsedMilliseconds < maxMs)
            {
                token.ThrowIfCancellationRequested();
                if (IsInDomain()) return true;

                var d = SampleFrameDiff();
                if (d > 8.0) { hits++; peak = Math.Max(peak, d); }
                if (hits >= 2)
                {
                    _log.LogDebug($"[{tag}] 检测到转场（帧差峰值 {peak:F0}），停止按键等加载");
                    return true;
                }

                await Task.Delay(250, token);
            }

            return false;
        }

        /// <summary>等游戏回到前台（最多 60s）。返回 false 表示一直没回来。</summary>
        private async Task<bool> WaitForegroundAsync(IntPtr hwnd, string tag, CancellationToken token)
        {
            if (hwnd == IntPtr.Zero) return true;
            if (NativeMethods.GetForegroundWindow() == hwnd) return true;

            _log.LogWarning($"[{tag}][走位] 游戏不在前台，先挂起等玩家回来（不中止任务）");

            var sw = Stopwatch.StartNew();
            long lastLogMs = 0;
            while (NativeMethods.GetForegroundWindow() != hwnd && sw.ElapsedMilliseconds < 60000)
            {
                token.ThrowIfCancellationRequested();
                await Task.Delay(300, token);

                if (sw.ElapsedMilliseconds - lastLogMs >= 5000)
                {
                    lastLogMs = sw.ElapsedMilliseconds;
                    _log.LogDebug($"[{tag}][走位] 已挂起 {sw.Elapsed.TotalSeconds:F0}s，仍在等游戏回到前台");
                }
            }

            if (NativeMethods.GetForegroundWindow() != hwnd) return false;

            _log.LogInfo($"[{tag}][走位] 游戏已回到前台（暂停 {sw.Elapsed.TotalSeconds:F1}s）");
            return true;
        }

        /// <summary>
        /// ★ 列表滑动固定走物理鼠标（滚轮/拖拽都是 SendInput 真鼠标事件），
        /// 而物理鼠标只作用于前台窗口。前台闸门 <see cref="GameForegroundGate"/> 只在
        /// "物理点击"驱动下要求前台；若界面选的是通用/后台，闸门放行，此时游戏一旦失焦，
        /// 滑动就会打到前台的其它窗口（症状：点击正常、唯独滑动无效，分数纹丝不动）。
        /// 因此每次滑动前主动把游戏窗口切回前台（已在前台则零副作用），
        /// 复用 GameSupervisorService.ForcePhysicalClick 已验证的 Alt+SetForegroundWindow+FakeForeground 套路。
        /// </summary>
        private void EnsureForegroundForPhysicalScroll(IntPtr hwnd, string drive, string stepLog)
        {
            if (hwnd == IntPtr.Zero) return;
            if (NativeMethods.GetForegroundWindow() == hwnd) return;   // 已在前台：不动、不刷日志

            NativeMethods.ShowWindow(hwnd, NativeMethods.SwRestore);
            Win32Input.KeyDown(KeyCode.Alt);
            NativeMethods.SetForegroundWindow(hwnd);
            Win32Input.KeyUp(KeyCode.Alt);
            Win32Input.FakeForeground(hwnd);
            Thread.Sleep(120);

            bool nowFront = NativeMethods.GetForegroundWindow() == hwnd;
            _log.LogDebug($"[{stepLog}][{drive}][物理滑动] 游戏失焦，已尝试切回前台 " +
                          $"hwnd=0x{hwnd.ToInt64():X} 结果={(nowFront ? "成功" : "仍失败")}");
        }

        /// <summary>
        /// 让位等待：等"玩家停手"而不是死等固定秒数。
        /// [为什么] 玩家抢走鼠标后，3s 定长等待两头不讨好——玩家 1s 就松手，白等 2s；
        ///         玩家还在用，3s 一到就强行把光标拉回锚点继续拖，等于跟他抢鼠标。
        /// [判据] 200ms 轮询光标：连续 800ms 位置不变 = 玩家停手，立刻接手；一直在动就继续让，最长 maxSec 秒。
        /// [不阻塞] 全程 await；token 取消即时退出。
        /// </summary>
        /// <returns>true=玩家已停手（可接手）；false=等满上限（按原逻辑强行接手）。</returns>
        private async Task<bool> WaitPlayerIdleAsync(int maxSec, string tag, CancellationToken token)
        {
            if (maxSec <= 0) return true;

            const int pollMs = 200;
            const long idleMs = 800;

            long start = Environment.TickCount64;
            long limit = (long)maxSec * 1000;
            long nextLog = 5000;

            Win32Input.GetCursorPos(out var last);
            long stillSince = start;

            while (Environment.TickCount64 - start < limit)
            {
                await Task.Delay(pollMs, token);

                Win32Input.GetCursorPos(out var now);
                if (now.X != last.X || now.Y != last.Y)
                {
                    last = now;
                    stillSince = Environment.TickCount64;
                }
                else if (Environment.TickCount64 - stillSince >= idleMs)
                {
                    _log.LogDebug($"[{tag}][鼠标让位] 玩家已停手 {idleMs}ms，提前接手（未等满 {maxSec}s）");
                    return true;
                }

                long elapsed = Environment.TickCount64 - start;
                if (elapsed >= nextLog)
                {
                    nextLog += 5000;
                    _log.LogDebug($"[{tag}][鼠标让位] 玩家仍在使用鼠标，继续静默让位（{elapsed / 1000}s / 上限 {maxSec}s）");
                }
            }

            return false;
        }

        /// <summary>
        /// 滚动目标步骤开始前把物理光标移到列表 ROI 的屏幕中心。
        /// 滚轮 SendInput 作用于光标所在窗口；通用点击走 UE 注入不移动物理光标，
        /// 光标若停在 WorkBuddy/其它窗口，滚轮就滚不到游戏列表（症状：分数十几秒纹丝不动）。
        /// </summary>
        private Win32Input.POINT PrepareCursorForScroll(IntPtr hwnd, DungeonStep step, string drive)
        {
            var cx = step.Roi.X + step.Roi.Width / 2;
            var cy = step.Roi.Y + step.Roi.Height / 2;
            var pt = new Win32Input.POINT { X = cx, Y = cy };
            Win32Input.ClientToScreen(hwnd, ref pt);

            Win32Input.GetCursorPos(out var before);
            Win32Input.SetCursorPos(pt.X, pt.Y);
            Win32Input.GetCursorPos(out var after);

            _log.LogDebug($"[{step.LogText}][{drive}] 准备滚动：列表ROI中心 逻辑({cx},{cy})→屏幕({pt.X},{pt.Y}) " +
                          $"光标({before.X},{before.Y})→({after.X},{after.Y}) hwnd=0x{hwnd.ToInt64():X}");
            return pt;   // 返回屏幕锚点，供后续判断鼠标是否被抢走
        }

        /// <summary>
        /// 步骤超时后全屏扫描一次：若目标在 ROI 外出现，直接告诉用户真实坐标和分数，
        /// 一眼区分「ROI 填错」还是「阈值太高/模板不对」。结果走 INFO，无需开发者模式。
        /// </summary>
        private void ScanWholeScreenForDiagnosis(DungeonStep step, string drive)
        {
            try
            {
                using var frame = _automation.GetLatestFrame();
                if (frame == null || frame.Empty())
                {
                    _log.LogInfo($"[{step.LogText}] 全屏诊断：抓不到画面帧，无法扫描");
                    return;
                }
                var probe = _templates.MatchWithScore(frame, new Rect(0, 0, frame.Width, frame.Height), step.Group, Threshold);
                if (probe.Matched)
                {
                    _log.LogInfo($"[{step.LogText}] 全屏诊断：目标在 ROI 外命中 @({probe.BestLoc.X},{probe.BestLoc.Y}) 分={probe.Score:F3} → 该步 ROI 坐标需修正");
                }
                else if (probe.Score < 0)
                {
                    _log.LogInfo($"[{step.LogText}] 全屏诊断：模板 {step.Group} 无法比较（缺失或尺寸异常），检查图集");
                }
                else
                {
                    _log.LogInfo($"[{step.LogText}] 全屏诊断：全屏最高仅 {probe.Score:F3}/阈值{Threshold:F2} @({probe.BestLoc.X},{probe.BestLoc.Y}) → 阈值偏高或模板与当前画面不符");
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[{step.LogText}] 全屏诊断异常：{ex.Message}");
            }
        }

        /// <summary>命中模板的矩形中心（1080P 逻辑坐标），供点击注入使用。</summary>
        public static (int X, int Y) ClickCenter(Rect hit)
            => (hit.X + hit.Width / 2, hit.Y + hit.Height / 2);
    }
}
