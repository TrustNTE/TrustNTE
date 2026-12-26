using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TrustNTE.Services.Interfaces;

namespace TrustNTE.Services.Flow
{
    /// <summary>
    /// 流程中的单个步骤：一个状态对应一个步骤对象。
    /// 原先各流程把“每帧做什么”和“进入时要复位什么”分别写在同一个 switch / if 链里，新增一个状态要同时改
    /// 枚举、分发分支、进入分支三处；漏掉分发分支时该状态会静默地什么都不做，编译器不会提示。
    /// 改成步骤对象后，新增状态只需新增一个实现并登记到 FlowRunner；FlowRunner 构造时会校验每个枚举值都有
    /// 且只有一个步骤，漏登记在创建流程时就会直接报错，而不是在游戏里表现为流程卡住。
    /// </summary>
    /// <typeparam name="TState">状态枚举。</typeparam>
    /// <typeparam name="TFrame">每帧输入的数据（截图、识别结果、取消令牌等）。</typeparam>
    public interface IFlowStep<TState, TFrame>
        where TState : struct, Enum
    {
        /// <summary>本步骤对应的状态。</summary>
        TState State { get; }

        /// <summary>
        /// 进入本步骤时调用一次（同一帧内连续切换会各调用一次）。只用来复位“进入时归零”的计时与计数，
        /// 不要在这里发送输入，否则同一帧内先切入再切出的步骤也会产生一次多余输入。
        /// </summary>
        void OnEnter(IFlowContext<TState> context);

        /// <summary>每帧调用一次：识别 → 动作 → 需要切换时调用 context.GoTo。</summary>
        Task ExecuteAsync(IFlowStepContext<TState, TFrame> context);
    }

    /// <summary>步骤可见的流程状态：当前步骤、进入时间，以及切换请求。</summary>
    public interface IFlowContext<TState> where TState : struct, Enum
    {
        TState Current { get; }

        /// <summary>当前步骤的进入时间；步骤内的超时判断统一用它计算，避免各步骤自己维护一份进入时间。</summary>
        DateTime EnteredAt { get; }

        /// <summary>当前步骤已持续的时间。</summary>
        TimeSpan Elapsed { get; }

        /// <summary>切换到下一步骤：立即生效（输出切换日志、执行离开收尾、复位进入时间、调用下一步骤的 OnEnter）。</summary>
        void GoTo(TState next);
    }

    /// <summary>执行步骤时的上下文：在流程状态的基础上附带本帧输入。</summary>
    public interface IFlowStepContext<TState, TFrame> : IFlowContext<TState>
        where TState : struct, Enum
    {
        TFrame Frame { get; }
    }

    /// <summary>
    /// 状态机运行器：统一负责状态切换日志、进入时间、离开收尾和步骤分发，流程本身只提供步骤表。
    /// 这样“切换”这件事只有一处实现，各流程不再各写一份 SwitchState；也便于对切换规则单独写单元测试。
    /// </summary>
    public sealed class FlowRunner<TState, TFrame> : IFlowStepContext<TState, TFrame>
        where TState : struct, Enum
    {
        private readonly IReadOnlyDictionary<TState, IFlowStep<TState, TFrame>> _steps;
        private readonly ILogService _log;
        private readonly Func<string> _tagProvider;
        private readonly Action<TState> _onLeave;

        public TState Current { get; private set; }
        public DateTime EnteredAt { get; private set; }
        public TimeSpan Elapsed => DateTime.Now - EnteredAt;
        public TFrame Frame { get; private set; } = default!;

        /// <param name="steps">全部步骤实现；必须覆盖枚举里的每个值且不重复。</param>
        /// <param name="log">日志服务，用于输出状态切换记录。</param>
        /// <param name="tagProvider">日志前缀，每次切换时取当前值（前缀可能依赖运行中会变的输入通道等信息）。</param>
        /// <param name="onLeave">离开某个状态时的收尾（参数为被离开的状态），例如松开仍按住的键。</param>
        public FlowRunner(IEnumerable<IFlowStep<TState, TFrame>> steps, ILogService log, Func<string> tagProvider, Action<TState>? onLeave = null)
        {
            var table = new Dictionary<TState, IFlowStep<TState, TFrame>>();
            foreach (var step in steps)
            {
                if (!table.TryAdd(step.State, step))
                    throw new ArgumentException(
                        $"状态 {step.State} 登记了多个步骤：{table[step.State].GetType().Name} 与 {step.GetType().Name}", nameof(steps));
            }

            foreach (var state in Enum.GetValues<TState>())
            {
                if (!table.ContainsKey(state))
                    throw new ArgumentException($"状态 {state} 没有对应的步骤实现", nameof(steps));
            }

            _steps = table;
            _log = log;
            _tagProvider = tagProvider;
            _onLeave = onLeave ?? (_ => { });
            Current = Enum.GetValues<TState>()[0];
            EnteredAt = DateTime.Now;
        }

        public void GoTo(TState next)
        {
            if (EqualityComparer<TState>.Default.Equals(Current, next)) return;

            var previous = Current;
            _log.LogInfo($"{_tagProvider()} 状态切换: {previous} -> {next}");
            _onLeave(previous);
            Current = next;
            EnteredAt = DateTime.Now;
            _steps[next].OnEnter(this);
        }

        /// <summary>回到指定步骤（用于流程重置）：不输出切换日志，直接复位进入时间并执行该步骤的 OnEnter。</summary>
        public void Reset(TState state)
        {
            Current = state;
            EnteredAt = DateTime.Now;
            _steps[state].OnEnter(this);
        }

        public async Task ExecuteAsync(TFrame frame)
        {
            Frame = frame;
            await _steps[Current].ExecuteAsync(this);
        }
    }
}
