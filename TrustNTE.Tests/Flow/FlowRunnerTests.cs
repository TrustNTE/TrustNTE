using System;
using System.Collections.Generic;
using TrustNTE.Services.Flow;
using TrustNTE.Tests.Fakes;
using Xunit;

namespace TrustNTE.Tests.Flow
{
    /// <summary>
    /// FlowRunner 的切换规则测试：这些规则原先分散在各流程自己的 SwitchState 里，没法单独验证；
    /// 现在集中在运行器里，可以用两个最小步骤把“切换时发生了什么”逐条钉住。
    /// </summary>
    public class FlowRunnerTests
    {
        private enum State { A, B, C }

        private sealed record Frame(string Payload);

        private sealed class ProbeStep : IFlowStep<State, Frame>
        {
            private readonly Action<IFlowContext<State>>? _onExecute;
            public State State { get; }
            public int EnterCount { get; private set; }
            public List<Frame?> FramesSeen { get; } = new();
            public IFlowContext<State>? LastContext { get; private set; }

            public ProbeStep(State state, Action<IFlowContext<State>>? onExecute = null)
            {
                State = state;
                _onExecute = onExecute;
            }

            public void OnEnter(IFlowContext<State> context) => EnterCount++;

            public Task ExecuteAsync(IFlowStepContext<State, Frame> context)
            {
                LastContext = context;
                FramesSeen.Add(context.Frame);
                _onExecute?.Invoke(context);
                return Task.CompletedTask;
            }
        }

        [Fact]
        public async Task GoTo_LeavesOldStepEntersNewStepAndLogs()
        {
            var log = new RecordingLogService();
            var left = new List<State>();
            var a = new ProbeStep(State.A, ctx => ctx.GoTo(State.B));
            var b = new ProbeStep(State.B);
            var runner = new FlowRunner<State, Frame>(new IFlowStep<State, Frame>[] { a, b, new ProbeStep(State.C) }, log, () => "[测试]", onLeave: left.Add);

            await runner.ExecuteAsync(new Frame("f1"));

            Assert.Equal(State.B, runner.Current);
            Assert.Equal(new[] { State.A }, left);
            Assert.Equal(1, b.EnterCount);
            Assert.Contains("[测试] 状态切换: A -> B", log.Lines);
        }

        [Fact]
        public async Task GoTo_SameState_DoesNotLogOrReEnter()
        {
            var log = new RecordingLogService();
            var a = new ProbeStep(State.A, ctx => ctx.GoTo(State.A));
            var runner = new FlowRunner<State, Frame>(new IFlowStep<State, Frame>[] { a, new ProbeStep(State.B), new ProbeStep(State.C) }, log, () => "[测试]");

            await runner.ExecuteAsync(new Frame("f1"));

            Assert.Equal(0, a.EnterCount);
            Assert.Empty(log.Lines);
        }

        [Fact]
        public async Task Execute_PassesFrameToCurrentStepOnly()
        {
            var log = new RecordingLogService();
            var a = new ProbeStep(State.A);
            var b = new ProbeStep(State.B);
            var runner = new FlowRunner<State, Frame>(new IFlowStep<State, Frame>[] { a, b, new ProbeStep(State.C) }, log, () => "[测试]");
            var frame = new Frame("payload");

            await runner.ExecuteAsync(frame);

            Assert.Same(frame, a.FramesSeen[0]);
            Assert.Empty(b.FramesSeen);
            Assert.Same(runner, a.LastContext);
        }

        [Fact]
        public async Task SwitchMidFrame_ResetsEntryTimeAndRunsNewStepNextFrame()
        {
            var log = new RecordingLogService();
            var b = new ProbeStep(State.B);
            var a = new ProbeStep(State.A, ctx => ctx.GoTo(State.B));
            var runner = new FlowRunner<State, Frame>(new IFlowStep<State, Frame>[] { a, b, new ProbeStep(State.C) }, log, () => "[测试]");

            runner.Reset(State.A);
            await Task.Delay(30);
            var beforeSwitch = DateTime.Now;      // A 进入在 30ms 之前，一定早于这个时刻

            await runner.ExecuteAsync(new Frame("f1"));

            // 步骤 A 在本帧内切到 B：进入时间必须从切换那一刻重新算起，不能沿用 A 的进入时间，
            // 否则 B 里的超时判断会把在 A 里等待的时间也算进去。
            Assert.Equal(State.B, runner.Current);
            Assert.Equal(1, b.EnterCount);
            Assert.True(runner.EnteredAt >= beforeSwitch);
            // 每帧只分发一次：本帧已经在执行 A，B 要到下一帧才执行（与迁移前 switch 只分发一次的行为一致）
            Assert.Empty(b.FramesSeen);

            await runner.ExecuteAsync(new Frame("f2"));

            Assert.Single(b.FramesSeen);
        }

        [Fact]
        public void Reset_SetsStateWithoutLoggingAndRaisesEnter()
        {
            var log = new RecordingLogService();
            var b = new ProbeStep(State.B);
            var runner = new FlowRunner<State, Frame>(new IFlowStep<State, Frame>[] { new ProbeStep(State.A), b, new ProbeStep(State.C) }, log, () => "[测试]");

            runner.Reset(State.B);

            Assert.Equal(State.B, runner.Current);
            Assert.Equal(1, b.EnterCount);
            Assert.Empty(log.Lines);
        }

        [Fact]
        public void Constructor_MissingStepForEnumValue_Throws()
        {
            var log = new RecordingLogService();

            var error = Assert.Throws<ArgumentException>(() =>
                new FlowRunner<State, Frame>(new IFlowStep<State, Frame>[] { new ProbeStep(State.A), new ProbeStep(State.B) }, log, () => "[测试]"));

            Assert.Contains("C", error.Message);
        }

        [Fact]
        public void Constructor_DuplicateStepForSameState_Throws()
        {
            var log = new RecordingLogService();

            Assert.Throws<ArgumentException>(() =>
                new FlowRunner<State, Frame>(new IFlowStep<State, Frame>[] { new ProbeStep(State.A), new ProbeStep(State.A), new ProbeStep(State.B), new ProbeStep(State.C) }, log, () => "[测试]"));
        }

        [Fact]
        public void Tag_IsEvaluatedAtSwitchTime()
        {
            var log = new RecordingLogService();
            var prefix = "前缀1";
            var a = new ProbeStep(State.A, ctx => ctx.GoTo(State.B));
            var runner = new FlowRunner<State, Frame>(new IFlowStep<State, Frame>[] { a, new ProbeStep(State.B), new ProbeStep(State.C) }, log, () => prefix);
            prefix = "前缀2";

            runner.GoTo(State.B);

            // 前缀依赖运行中会变化的信息（如输入通道），必须在切换时取当前值，不能在构造时固定
            Assert.Contains("前缀2 状态切换: A -> B", log.Lines);
        }
    }
}
