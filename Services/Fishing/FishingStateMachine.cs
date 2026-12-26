using OpenCvSharp;
using System;
using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Helpers;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Flow;
using TrustNTE.Services.Interfaces;

namespace TrustNTE.Services.Fishing
{
    public enum FishingState
    {
        Interact, Start, Cast, Control, Result, Observing,
        SellFish, SellCabin, SellConfirm, SellSuccessWait, RecoverFishing,
        BuySelectBait, BuySelectMax, BuyExecute, BuyPromptWait, BuyItemWait, BuyExitShop, EquipPanel
    }

    /// <summary>每帧交给当前步骤的输入：截图、两个控条检测结果、取消令牌和动作间隔。</summary>
    public sealed record FishingFrame(
        Mat Frame,
        FishingRoiAnalyzer.ColorRectResult BarA,
        FishingRoiAnalyzer.ColorRectResult BarB,
        CancellationToken Token,
        int ActionDelay);

    /// <summary>
    /// 钓鱼状态机。
    /// 流程骨架（状态切换、进入时间、切换日志、离开收尾、分发）统一由 FlowRunner 负责，
    /// 本类只保留“每帧先感知再决定状态”的前置逻辑和各步骤的实现；每个状态是一个独立的步骤类，
    /// 新增/修改某个状态时只改对应的类，不必再在多个 switch 之间来回对照。
    /// </summary>
    public class FishingStateMachine
    {
        private readonly AutoFishingConfig _config;
        private readonly IInputRouter _router;
        private readonly ILogService _logService;
        private readonly FishingTemplateService _templateService;
        private readonly FishingBarController _barController;
        private readonly AutomationService _automationService;
        private readonly FishingSceneRecognizer _recognizer;
        private readonly FlowRunner<FishingState, FishingFrame> _flow;

        private Action? _requestStop;
        public void BindStop(Action stop) => _requestStop = stop;

        private DateTime _lastBarSeenTime = DateTime.Now;

        private const int BarMissTolerance = 5;
        private int _barMissCount = 0;

        private bool _soldFishOk = true;
        private bool _baitOk = true;
        private bool _needEquip = false;
        private int _sellAttempts, _buyAttempts, _equipAttempts;
        private bool _cabinTabLogged = false;
        private bool _sellSuccessEscPressed = false;
        private bool _recoverFlowLogged = false;
        private int _recoverEscCount = 0;
        private DateTime _recoverLastEsc = DateTime.MinValue;
        private bool _hasCountedCurrentResult = false;
        private DateTime _lastFishCaughtTime = DateTime.MinValue;

        private string Tag => FishingLogTag.Of(_router);
        private IntPtr Hwnd => _automationService.CurrentHwnd;

        public FishingStateMachine(
            AutoFishingConfig config,
            IInputRouter router,
            ILogService logService,
            FishingTemplateService templateService,
            FishingBarController barController,
            AutomationService automationService,
            FishingSceneRecognizer recognizer)
        {
            _config = config;
            _router = router;
            _logService = logService;
            _templateService = templateService;
            _barController = barController;
            _automationService = automationService;
            _recognizer = recognizer;

            // 每个枚举值必须且只能登记一个步骤；漏登记会在构造时直接抛错，而不是在游戏中表现为该状态无动作。
            // 离开任意状态时清零控条漏检计数，离开控条状态时还要松开仍按住的键——
            // 这两条原先写在 SwitchState 里，现在只在 runner 的离开回调里出现一次。
            _flow = new FlowRunner<FishingState, FishingFrame>(new IFlowStep<FishingState, FishingFrame>[]
            {
                new InteractStep(this),
                new StartStep(this),
                new CastStep(this),
                new ControlStep(this),
                new ResultStep(this),
                new ObservingStep(this),
                new SellFishStep(this),
                new SellCabinStep(this),
                new SellConfirmStep(this),
                new SellSuccessWaitStep(this),
                new RecoverFishingStep(this),
                new BuySelectBaitStep(this),
                new BuySelectMaxStep(this),
                new BuyExecuteStep(this),
                new BuyPromptWaitStep(this),
                new BuyItemWaitStep(this),
                new BuyExitShopStep(this),
                new EquipPanelStep(this),
            }, logService, () => Tag, onLeave: from =>
            {
                _barMissCount = 0;
                if (from == FishingState.Control) _barController.Release();
            });
        }

        public void HardReset()
        {
            _soldFishOk = true;
            _baitOk = true;
            _needEquip = false;
            _sellAttempts = _buyAttempts = _equipAttempts = 0;
            _cabinTabLogged = false;
            _sellSuccessEscPressed = false;
            _recoverFlowLogged = false;
            _recoverEscCount = 0;
            _recoverLastEsc = DateTime.MinValue;
            _hasCountedCurrentResult = false;
            _lastFishCaughtTime = DateTime.MinValue;
            _lastBarSeenTime = DateTime.Now;
            _barMissCount = 0;
            // 先回到初始状态再切入恢复状态：保证日志里能看到一次 "Interact -> RecoverFishing" 的切换记录
            _flow.Reset(FishingState.Interact);
            _flow.GoTo(FishingState.RecoverFishing);
        }

        public void Teardown() => _barController.Release();

        public async Task<int> ProcessFrameAsync(Mat frame, FishingRoiAnalyzer.ColorRectResult barA, FishingRoiAnalyzer.ColorRectResult barB, CancellationToken token)
        {
            FishingState realTimeState = _flow.Current;
            FishingSceneSnapshot snap = default;

            if (IsChainState(_flow.Current))
            {
            }
            else if (barA.Rect.HasValue && barB.Rect.HasValue)
            {
                realTimeState = FishingState.Control;
                _barMissCount = 0;
                _lastBarSeenTime = DateTime.Now;
            }
            else
            {
                _barMissCount++;
                bool isControlGracePeriod = _flow.Current == FishingState.Control
                    && _flow.Elapsed.TotalMilliseconds < 2500;

                if ((_barMissCount > BarMissTolerance || _flow.Current != FishingState.Control) && !isControlGracePeriod)
                {
                    snap = _recognizer.AnalyzeScene(frame, barA, barB);

                    if (snap.OverflowToast && _soldFishOk)
                    {
                        _soldFishOk = false;
                        _logService.LogWarning($"{Tag} 鱼舱爆仓");
                    }

                    if (snap.BaitEmptyToast)
                    {
                        if (_baitOk || _soldFishOk) _logService.LogWarning($"{Tag} 检测到鱼饵不足，流程重置：卖鱼 → 买饵");
                        _soldFishOk = false;
                        _baitOk = false;
                        realTimeState = FishingState.SellFish;
                    }
                    else
                    {
                        if (snap.HitFish) realTimeState = FishingState.Result;
                        else if (snap.HitCastRod) realTimeState = FishingState.Cast;
                        else if (snap.HitStart) realTimeState = FishingState.Start;
                        else if (snap.HitInteract) realTimeState = FishingState.Interact;

                        if (realTimeState == _flow.Current && _flow.Current == FishingState.Control &&
                            (DateTime.Now - _lastBarSeenTime).TotalSeconds > 5)
                        {
                            _logService.LogWarning($"{Tag} 控条超过 5 秒未恢复，回退到 Interact");
                            realTimeState = FishingState.Interact;
                        }
                    }
                }
            }

            if (realTimeState != _flow.Current) _flow.GoTo(realTimeState);
            int delay = Math.Max(_config.ActionDelayMs, 100);
            await _flow.ExecuteAsync(new FishingFrame(frame, barA, barB, token, delay));
            return _flow.Current == FishingState.Control ? FishingSceneMap.ControlFrameDelayMs : FishingSceneMap.IdleFrameDelayMs;
        }

        /// <summary>卖鱼 / 买饵 / 换饵 / 返回钓鱼这一串连锁步骤不受控条检测打断，按界面识别顺序推进。</summary>
        private static bool IsChainState(FishingState s) =>
            s is FishingState.SellFish or FishingState.SellCabin or FishingState.SellConfirm or FishingState.SellSuccessWait or FishingState.RecoverFishing
            or FishingState.BuySelectBait or FishingState.BuySelectMax or FishingState.BuyExecute or FishingState.BuyPromptWait or FishingState.BuyItemWait or FishingState.BuyExitShop or FishingState.EquipPanel;

        /// <summary>钓鱼步骤的公共基类：只负责持有所属状态机，各步骤通过 Host 访问共享的配置、输入与识别对象。</summary>
        private abstract class FishingStep : IFlowStep<FishingState, FishingFrame>
        {
            protected FishingStep(FishingStateMachine host) => Host = host;
            protected FishingStateMachine Host { get; }
            public abstract FishingState State { get; }
            public virtual void OnEnter(IFlowContext<FishingState> context) { }
            public abstract Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> context);
        }

        private sealed class InteractStep : FishingStep
        {
            public InteractStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.Interact;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                h._logService.LogInfo($"{h.Tag} 发现钓鱼交互，按 F 键");
                h._router.KeyPress(h.Hwnd, h._config.CastKey, 50);
                h._recognizer.MarkInteractPressed();
                ctx.GoTo(FishingState.Start);
                await Task.Delay(ctx.Frame.ActionDelay, ctx.Frame.Token);
            }
        }

        private sealed class StartStep : FishingStep
        {
            public StartStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.Start;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                h._logService.LogInfo($"{h.Tag} 识别到开始钓鱼，点击左键");
                h._router.ClickLogical(h.Hwnd, FishingSceneMap.StartRect.X + FishingSceneMap.StartRect.Width / 2, FishingSceneMap.StartRect.Y + FishingSceneMap.StartRect.Height / 2);
                ctx.GoTo(FishingState.Cast);
                await Task.Delay(1200, ctx.Frame.Token);
            }
        }

        private sealed class CastStep : FishingStep
        {
            public CastStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.Cast;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var token = ctx.Frame.Token;

                if (!h._soldFishOk)
                {
                    if (++h._sellAttempts > 5) { h._logService.LogError($"{h.Tag} 卖鱼流程连续多次未完成，请手动检查游戏界面后重启任务"); h._requestStop?.Invoke(); return; }
                    ctx.GoTo(FishingState.SellFish);
                    return;
                }

                if (!h._baitOk)
                {
                    if (++h._buyAttempts > 5) { h._logService.LogError($"{h.Tag} 购买鱼饵流程连续多次未完成，请手动检查游戏界面后重启任务"); h._requestStop?.Invoke(); return; }
                    h._logService.LogInfo($"{h.Tag} 打开鱼饵面板购买");
                    h._router.KeyPress(h.Hwnd, KeyCode.R, 50);
                    ctx.GoTo(FishingState.BuySelectBait);
                    await Task.Delay(800, token);
                    return;
                }

                if (h._needEquip)
                {
                    if (++h._equipAttempts > 5) { h._logService.LogError($"{h.Tag} 更换鱼饵流程连续多次未完成，请手动检查游戏界面后重启任务"); h._requestStop?.Invoke(); return; }
                    h._logService.LogInfo($"{h.Tag} 打开鱼饵面板更换");
                    h._router.KeyPress(h.Hwnd, KeyCode.E, 50);
                    ctx.GoTo(FishingState.EquipPanel);
                    await Task.Delay(800, token);
                    return;
                }

                h._logService.LogInfo($"{h.Tag} 抛竿");
                h._router.KeyPress(h.Hwnd, h._config.CastKey, 50);
                h._recognizer.MarkCastPressed();
                ctx.GoTo(FishingState.Control);
                await Task.Delay(ctx.Frame.ActionDelay, token);
            }
        }

        private sealed class ControlStep : FishingStep
        {
            public ControlStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.Control;

            // 进入控条：记下首次看到控条的时间，并允许本条鱼的结果被计数一次
            public override void OnEnter(IFlowContext<FishingState> context)
            {
                Host._lastBarSeenTime = DateTime.Now;
                Host._hasCountedCurrentResult = false;
            }

            public override Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                Host._barController.Tick(ctx.Frame.BarA, ctx.Frame.BarB, Host._config, Host._barMissCount);
                return Task.CompletedTask;
            }
        }

        private sealed class ResultStep : FishingStep
        {
            public ResultStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.Result;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                bool foundFish = false;
                bool isTooSoon = (DateTime.Now - h._lastFishCaughtTime).TotalSeconds < 3.0;

                if (h._templateService.MatchAny(frame, FishingSceneMap.FishResultRect, FishingSceneMap.TplFishS) != null)
                {
                    if (!h._hasCountedCurrentResult && !isTooSoon) { h._logService.LogInfo($"{h.Tag} 成功钓到 S级 鱼！"); h._config.SCount++; h._hasCountedCurrentResult = true; h._lastFishCaughtTime = DateTime.Now; }
                    foundFish = true;
                }
                else if (h._templateService.MatchAny(frame, FishingSceneMap.FishResultRect, FishingSceneMap.TplFishA) != null)
                {
                    if (!h._hasCountedCurrentResult && !isTooSoon) { h._logService.LogInfo($"{h.Tag} 成功钓到 A级 鱼！"); h._config.ACount++; h._hasCountedCurrentResult = true; h._lastFishCaughtTime = DateTime.Now; }
                    foundFish = true;
                }
                else if (h._templateService.MatchAny(frame, FishingSceneMap.FishResultRect, FishingSceneMap.TplFishB) != null)
                {
                    if (!h._hasCountedCurrentResult && !isTooSoon) { h._logService.LogInfo($"{h.Tag} 成功钓到 B级 鱼！"); h._config.BCount++; h._hasCountedCurrentResult = true; h._lastFishCaughtTime = DateTime.Now; }
                    foundFish = true;
                }

                if (foundFish || ctx.Elapsed.TotalSeconds > 4)
                {
                    if (!foundFish) h._logService.LogWarning($"{h.Tag} 结算界面未识别到鱼类，强制按 F 退出");
                    h._router.KeyPress(h.Hwnd, h._config.CastKey, 50);
                    h._recognizer.MarkCastPressed();
                    ctx.GoTo(FishingState.Cast);
                    await Task.Delay(ctx.Frame.ActionDelay, ctx.Frame.Token);
                }
            }
        }

        private sealed class ObservingStep : FishingStep
        {
            public ObservingStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.Observing;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                await Task.Delay(30, ctx.Frame.Token);
            }
        }

        private sealed class SellFishStep : FishingStep
        {
            public SellFishStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.SellFish;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                h._logService.LogInfo($"{h.Tag} 按Q→前往卖鱼");
                h._router.KeyPress(h.Hwnd, KeyCode.Q, 50);
                ctx.GoTo(FishingState.SellCabin);
                await Task.Delay(1000, ctx.Frame.Token);
            }
        }

        private sealed class SellCabinStep : FishingStep
        {
            public SellCabinStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.SellCabin;

            // “钓鱼仓库”这一句日志每次进入本步骤只打印一次
            public override void OnEnter(IFlowContext<FishingState> context) => Host._cabinTabLogged = false;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                if (h._templateService.MatchAny(frame, FishingSceneMap.NoFishRect, FishingSceneMap.TplNoFish) != null) { h._logService.LogInfo($"{h.Tag} 没有鱼类回到钓鱼界面"); h._soldFishOk = true; h._sellAttempts = 0; h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(1000, token); return; }
                if (h._templateService.MatchAny(frame, FishingSceneMap.OneClickSellRect, FishingSceneMap.TplOneClickSell) != null) { h._logService.LogInfo($"{h.Tag} 一键卖鱼"); h._router.ClickLogical(h.Hwnd, FishingSceneMap.OneClickSellRect.X + FishingSceneMap.OneClickSellRect.Width / 2, FishingSceneMap.OneClickSellRect.Y + FishingSceneMap.OneClickSellRect.Height / 2); h._soldFishOk = true; h._sellAttempts = 0; ctx.GoTo(FishingState.SellConfirm); await Task.Delay(400, token); return; }
                if (h._templateService.MatchAny(frame, FishingSceneMap.FishCabinRect, FishingSceneMap.TplFishCabin) != null) { if (!h._cabinTabLogged) { h._cabinTabLogged = true; h._logService.LogInfo($"{h.Tag} 钓鱼仓库"); } h._router.ClickLogical(h.Hwnd, FishingSceneMap.FishCabinRect.X + FishingSceneMap.FishCabinRect.Width / 2, FishingSceneMap.FishCabinRect.Y + FishingSceneMap.FishCabinRect.Height / 2); await Task.Delay(800, token); return; }
                if (ctx.Elapsed.TotalSeconds > 12) { h._logService.LogWarning($"{h.Tag} 鱼舱界面未就绪，ESC自救"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(1000, token); }
            }
        }

        private sealed class SellConfirmStep : FishingStep
        {
            public SellConfirmStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.SellConfirm;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                if (ctx.Elapsed.TotalMilliseconds > FishingSceneMap.SellConfirmDelayMs) { h._logService.LogInfo($"{h.Tag} 一键出售"); h._router.ClickLogical(h.Hwnd, FishingSceneMap.SellConfirmX, FishingSceneMap.SellConfirmY); ctx.GoTo(FishingState.SellSuccessWait); await Task.Delay(600, ctx.Frame.Token); }
            }
        }

        private sealed class SellSuccessWaitStep : FishingStep
        {
            public SellSuccessWaitStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.SellSuccessWait;

            public override void OnEnter(IFlowContext<FishingState> context) => Host._sellSuccessEscPressed = false;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                if (h._templateService.MatchAny(frame, FishingSceneMap.SellSuccessRect, FishingSceneMap.TplSellSuccess) != null) { if (!h._sellSuccessEscPressed) { h._sellSuccessEscPressed = true; h._logService.LogInfo($"{h.Tag} 出售成功"); h._soldFishOk = true; h._sellAttempts = 0; h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); await Task.Delay(3000, token); ctx.GoTo(FishingState.RecoverFishing); } return; }
                if (!h._sellSuccessEscPressed && ctx.Elapsed.TotalSeconds > 8) { h._logService.LogWarning($"{h.Tag} 未检测到出售成功弹窗，ESC自救"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); }
            }
        }

        private sealed class RecoverFishingStep : FishingStep
        {
            public RecoverFishingStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.RecoverFishing;

            // 每次进入都重新给 6 次 ESC 的机会，并以进入时刻作为第一次 ESC 的计时起点
            public override void OnEnter(IFlowContext<FishingState> context)
            {
                Host._recoverEscCount = 0;
                Host._recoverFlowLogged = false;
                Host._recoverLastEsc = DateTime.Now;
            }

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                //    多尺度匹配气泡 + 粉色检测兜底
                bool hudVisible = h._templateService.MatchAny(frame, FishingSceneMap.CastRodRect1, FishingSceneMap.TplCastRod) != null ||
                                  h._templateService.MatchAny(frame, FishingSceneMap.CastRodRect2, FishingSceneMap.TplCastRod) != null ||
                                  h._templateService.MatchAny(frame, FishingSceneMap.StartRect, FishingSceneMap.TplStartFishing) != null ||
                                  h._templateService.MatchAny(frame, FishingSceneMap.FishResultRect, FishingSceneMap.TplFishS) != null ||
                                  h._templateService.MatchAny(frame, FishingSceneMap.FishResultRect, FishingSceneMap.TplFishA) != null ||
                                  h._templateService.MatchAny(frame, FishingSceneMap.FishResultRect, FishingSceneMap.TplFishB) != null ||
                                  h._templateService.MatchAnyMultiScale(frame, FishingSceneMap.InteractRect, FishingSceneMap.TplFishingInteract) != null ||
                                  h._recognizer.CheckPinkBubble(frame, FishingSceneMap.InteractRect);

                if (hudVisible) { h._logService.LogInfo($"{h.Tag} 已回到钓鱼界面"); ctx.GoTo(FishingState.Observing); return; }
                if (!h._recoverFlowLogged && h._templateService.MatchAny(frame, FishingSceneMap.ReturnFlowRect, FishingSceneMap.TplReturnFlow) != null) { h._recoverFlowLogged = true; h._logService.LogInfo($"{h.Tag} 还在仓库前往钓鱼"); }
                if (h._recoverEscCount < 6 && (DateTime.Now - h._recoverLastEsc).TotalMilliseconds > 1500) { h._recoverEscCount++; h._recoverLastEsc = DateTime.Now; h._logService.LogInfo($"{h.Tag} 第{h._recoverEscCount}/6次ESC尝试返回钓鱼界面"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); await Task.Delay(500, token); return; }
                if (h._recoverEscCount >= 6) { h._logService.LogError($"{h.Tag} 多次ESC仍未能回到钓鱼界面，请手动返回钓鱼界面后重新启动任务"); h._requestStop?.Invoke(); }
            }
        }

        private sealed class BuySelectBaitStep : FishingStep
        {
            public BuySelectBaitStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.BuySelectBait;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                var hit = h._templateService.MatchAny(frame, FishingSceneMap.UniversalBaitRectA, FishingSceneMap.TplUniversalBait);
                if (hit == null) hit = h._templateService.MatchAny(frame, FishingSceneMap.UniversalBaitRectB, FishingSceneMap.TplUniversalBait);
                if (hit != null) { h._logService.LogInfo($"{h.Tag} 选择万能鱼饵"); h._router.ClickLogical(h.Hwnd, hit.Value.X + hit.Value.Width / 2, hit.Value.Y + hit.Value.Height / 2); ctx.GoTo(FishingState.BuySelectMax); await Task.Delay(600, token); return; }
                if (ctx.Elapsed.TotalSeconds > 8) { h._logService.LogWarning($"{h.Tag} 未找到万能鱼饵，ESC自救重试"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(800, token); }
            }
        }

        private sealed class BuySelectMaxStep : FishingStep
        {
            public BuySelectMaxStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.BuySelectMax;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                if (h._templateService.MatchAny(frame, FishingSceneMap.MaxBaitRect, FishingSceneMap.TplMaxBait) != null) { h._logService.LogInfo($"{h.Tag} 选择最大值鱼饵"); h._router.ClickLogical(h.Hwnd, FishingSceneMap.MaxBaitRect.X + FishingSceneMap.MaxBaitRect.Width / 2, FishingSceneMap.MaxBaitRect.Y + FishingSceneMap.MaxBaitRect.Height / 2); ctx.GoTo(FishingState.BuyExecute); await Task.Delay(600, token); return; }
                if (ctx.Elapsed.TotalSeconds > 8) { h._logService.LogWarning($"{h.Tag} 未找到最大值按钮，ESC自救重试"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(800, token); }
            }
        }

        private sealed class BuyExecuteStep : FishingStep
        {
            public BuyExecuteStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.BuyExecute;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                if (h._templateService.MatchAny(frame, FishingSceneMap.PurchaseRect, FishingSceneMap.TplPurchase) != null) { h._logService.LogInfo($"{h.Tag} 执行购买"); h._router.ClickLogical(h.Hwnd, FishingSceneMap.PurchaseRect.X + FishingSceneMap.PurchaseRect.Width / 2, FishingSceneMap.PurchaseRect.Y + FishingSceneMap.PurchaseRect.Height / 2); ctx.GoTo(FishingState.BuyPromptWait); await Task.Delay(800, token); return; }
                if (ctx.Elapsed.TotalSeconds > 8) { h._logService.LogWarning($"{h.Tag} 未找到购买按钮，ESC自救重试"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(800, token); }
            }
        }

        private sealed class BuyPromptWaitStep : FishingStep
        {
            public BuyPromptWaitStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.BuyPromptWait;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                if (h._templateService.MatchAny(frame, FishingSceneMap.PromptRect, FishingSceneMap.TplPurchasePrompt) != null) { h._logService.LogInfo($"{h.Tag} 确认花费大价购买最大值鱼饵"); h._router.ClickLogical(h.Hwnd, FishingSceneMap.PromptRect.X + FishingSceneMap.PromptRect.Width / 2, FishingSceneMap.PromptRect.Y + FishingSceneMap.PromptRect.Height / 2); ctx.GoTo(FishingState.BuyItemWait); await Task.Delay(600, token); return; }
                if (ctx.Elapsed.TotalSeconds > 8) { h._logService.LogWarning($"{h.Tag} 未出现购买提示，ESC自救重试"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(800, token); }
            }
        }

        private sealed class BuyItemWaitStep : FishingStep
        {
            public BuyItemWaitStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.BuyItemWait;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                if (h._templateService.MatchAny(frame, FishingSceneMap.ItemObtainedRect, FishingSceneMap.TplItemObtained) != null) { h._logService.LogInfo($"{h.Tag} 购买成功"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); h._baitOk = true; h._needEquip = true; h._logService.LogInfo($"{h.Tag} 购买大量鱼饵"); ctx.GoTo(FishingState.BuyExitShop); await Task.Delay(2000, token); return; }
                if (ctx.Elapsed.TotalSeconds > 6) { h._logService.LogInfo($"{h.Tag} 购买数量不足50"); h._baitOk = true; h._needEquip = true; ctx.GoTo(FishingState.BuyExitShop); await Task.Delay(500, token); }
            }
        }

        private sealed class BuyExitShopStep : FishingStep
        {
            public BuyExitShopStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.BuyExitShop;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                if (h._templateService.MatchAny(frame, FishingSceneMap.TackleShopRect, FishingSceneMap.TplTackleShop) != null) { h._logService.LogInfo($"{h.Tag} 退出渔具商店"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(2000, token); return; }
                if (ctx.Elapsed.TotalSeconds > 6) { h._logService.LogInfo($"{h.Tag} 未检测到渔具商店标题，直接返回"); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(500, token); }
            }
        }

        private sealed class EquipPanelStep : FishingStep
        {
            public EquipPanelStep(FishingStateMachine host) : base(host) { }
            public override FishingState State => FishingState.EquipPanel;

            public override async Task ExecuteAsync(IFlowStepContext<FishingState, FishingFrame> ctx)
            {
                var h = Host;
                var frame = ctx.Frame.Frame;
                var token = ctx.Frame.Token;

                if (h._templateService.MatchAny(frame, FishingSceneMap.ConfirmChangeRect, FishingSceneMap.TplConfirmChange) != null) { h._logService.LogInfo($"{h.Tag} 更换鱼饵"); h._router.ClickLogical(h.Hwnd, FishingSceneMap.ConfirmChangeRect.X + FishingSceneMap.ConfirmChangeRect.Width / 2, FishingSceneMap.ConfirmChangeRect.Y + FishingSceneMap.ConfirmChangeRect.Height / 2); h._needEquip = false; h._equipAttempts = 0; h._buyAttempts = 0; ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(1000, token); return; }
                if (h._templateService.MatchAny(frame, FishingSceneMap.ChangeBaitBuyRect, FishingSceneMap.TplChangeBaitBuy) != null) { h._logService.LogInfo($"{h.Tag} 没有鱼饵"); if (h._buyAttempts >= 2) h._logService.LogWarning($"{h.Tag} 疑似余额不足，无法购买鱼饵（继续重试中）"); h._router.ClickLogical(h.Hwnd, FishingSceneMap.ChangeBaitBuyClickX, FishingSceneMap.ChangeBaitBuyClickY); h._baitOk = false; h._needEquip = false; h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(1000, token); return; }
                if (ctx.Elapsed.TotalSeconds > 8) { h._logService.LogWarning($"{h.Tag} 鱼饵面板未出现，ESC自救重试"); h._router.KeyPress(h.Hwnd, KeyCode.Esc, 50); ctx.GoTo(FishingState.RecoverFishing); await Task.Delay(800, token); }
            }
        }
    }
}
