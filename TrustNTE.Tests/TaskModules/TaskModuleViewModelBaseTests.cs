using System;
using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models;
using TrustNTE.Services;
using TrustNTE.Services.Interfaces;
using TrustNTE.Tests.Fakes;
using TrustNTE.ViewModels.Pages.TaskModules;
using Xunit;

namespace TrustNTE.Tests.TaskModules
{
    /// <summary>
    /// 任务模块基类的启停流程测试。基类原先在 UI 线程切换和互斥协调上都依赖全局容器/WPF Application，
    /// 没法脱离游戏环境验证；现在依赖都由构造函数传入，可以用“立即执行的调度器 + 记录型日志”
    /// 把启动、双击防重、停止、出错、优先启动清场这几条规则逐条跑一遍。
    /// </summary>
    public class TaskModuleViewModelBaseTests
    {
        /// <summary>同步执行的调度器：Invoke 直接运行，BeginInvoke 丢到线程池（模拟 UI 线程投递）。</summary>
        private sealed class ImmediateDispatcher : IDispatcherService
        {
            public void Invoke(Action action) => action();
            public void BeginInvoke(Action action) => Task.Run(action);
        }

        /// <summary>不读盘的配置服务：Load 始终返回同一个内存配置，并记录 Save 次数。</summary>
        private sealed class InMemoryConfigService : IConfigService
        {
            public AppConfig Config { get; } = new();
            public int SaveCount { get; private set; }
            public AppConfig Load() => Config;
            public void Save(AppConfig config) => SaveCount++;
            public void Update(Action<AppConfig> mutateAction) { mutateAction(Config); SaveCount++; }
            public void Flush() { }
        }

        /// <summary>最小任务模块：收到启动信号后一直等到被取消；可配置为启动即抛错。</summary>
        private sealed class ProbeModule : TaskModuleViewModelBase
        {
            public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly Exception? _throwOnStart;

            public ProbeModule(ILogService log, IConfigService config, TaskLaneCoordinator? coordinator,
                string name = "测试任务", Exception? throwOnStart = null)
                : base(log, config, name, new ImmediateDispatcher(), coordinator)
            {
                _throwOnStart = throwOnStart;
            }

            protected override Task ExecuteTaskAsync(CancellationToken token)
            {
                Started.TrySetResult();
                if (_throwOnStart != null) throw _throwOnStart;
                return Task.Delay(Timeout.Infinite, token);
            }
        }

        private static async Task Until(Func<bool> condition, int timeoutMs = 3000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.True(condition(), "等待条件超时");
        }

        [Fact]
        public async Task Start_RunsTaskAndStop_CancelsItAndResetsIsRunning()
        {
            var log = new RecordingLogService();
            var module = new ProbeModule(log, new InMemoryConfigService(), coordinator: null);

            await module.StartCommand.ExecuteAsync(null);
            await module.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(module.IsRunning);
            Assert.Equal(1, TaskRuntimeRegistry.Count);

            await module.StopCommand.ExecuteAsync(null);

            Assert.False(module.IsRunning);
            Assert.Equal(0, TaskRuntimeRegistry.Count);
            Assert.Equal(1, log.Count("▶ 开始执行任务：测试任务"));
            Assert.Equal(1, log.Count("■ 任务已取消：测试任务"));
        }

        [Fact]
        public async Task Start_WhileAlreadyRunning_IsIgnored()
        {
            var log = new RecordingLogService();
            var module = new ProbeModule(log, new InMemoryConfigService(), coordinator: null);

            await module.StartCommand.ExecuteAsync(null);
            await module.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await module.StartCommand.ExecuteAsync(null);   // 运行中再次点“开始”

            Assert.Equal(1, log.Count("▶ 开始执行任务：测试任务"));

            await module.StopCommand.ExecuteAsync(null);
        }

        [Fact]
        public async Task Stop_WhenNotRunning_DoesNothing()
        {
            var log = new RecordingLogService();
            var module = new ProbeModule(log, new InMemoryConfigService(), coordinator: null);

            await module.StopCommand.ExecuteAsync(null);

            Assert.False(module.IsRunning);
            Assert.Empty(log.Lines);
        }

        [Fact]
        public async Task TaskFault_LogsError_AndResetsIsRunning()
        {
            var log = new RecordingLogService();
            var module = new ProbeModule(log, new InMemoryConfigService(), coordinator: null,
                throwOnStart: new InvalidOperationException("boom"));

            await module.StartCommand.ExecuteAsync(null);

            await Until(() => !module.IsRunning);

            Assert.Equal(1, log.Count("❌ 任务出错：测试任务 - boom"));
            Assert.Equal(0, TaskRuntimeRegistry.Count);
        }

        [Fact]
        public async Task UserStart_PreemptsOtherRunningTasks()
        {
            var log = new RecordingLogService();
            var coordinator = new TaskLaneCoordinator();
            var first = new ProbeModule(log, new InMemoryConfigService(), coordinator, name: "先启动的任务");
            await first.StartCommand.ExecuteAsync(null);
            await first.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            var second = new ProbeModule(log, new InMemoryConfigService(), coordinator, name: "后启动的任务");
            await second.StartCommand.ExecuteAsync(null);
            await second.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            // “优先启动为准”：后启动的用户任务会先停掉正在跑的其它任务
            Assert.False(first.IsRunning);
            Assert.True(second.IsRunning);
            Assert.Equal(1, log.Count("■ 任务已取消：先启动的任务"));

            await second.StopCommand.ExecuteAsync(null);
            Assert.False(second.IsRunning);
        }

        [Fact]
        public async Task TryStart_DoesNotPreemptOtherTasks()
        {
            var log = new RecordingLogService();
            var coordinator = new TaskLaneCoordinator();
            var first = new ProbeModule(log, new InMemoryConfigService(), coordinator, name: "正在运行的任务");
            await first.StartCommand.ExecuteAsync(null);
            await first.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            var second = new ProbeModule(log, new InMemoryConfigService(), coordinator, name: "守护恢复的任务");
            Assert.True(second.TryStart());   // 调度器同步执行时能拿到启动结果
            await second.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            // 守护恢复不清场：原任务继续运行，两个任务按账本并行
            Assert.True(first.IsRunning);
            Assert.True(second.IsRunning);
            Assert.Equal(2, TaskRuntimeRegistry.Count);

            await first.StopCommand.ExecuteAsync(null);
            await second.StopCommand.ExecuteAsync(null);
            Assert.Equal(0, TaskRuntimeRegistry.Count);
        }

        [Fact]
        public async Task TryStart_WhenDispatcherCannotRun_ReturnsFalse()
        {
            var log = new RecordingLogService();
            var config = new InMemoryConfigService();

            // 调度器不执行动作（模拟应用关闭阶段没有 UI 线程）：TryStart 必须返回 false 而不是假装已启动
            var module = new BlockedDispatcherModule(log, config);

            Assert.False(module.TryStart());
            Assert.False(module.IsRunning);
        }

        private sealed class BlockedDispatcherModule : TaskModuleViewModelBase
        {
            public BlockedDispatcherModule(ILogService log, IConfigService config)
                : base(log, config, "无法调度", new BlockedDispatcher(), null) { }

            protected override Task ExecuteTaskAsync(CancellationToken token) => Task.CompletedTask;

            private sealed class BlockedDispatcher : IDispatcherService
            {
                public void Invoke(Action action) { }
                public void BeginInvoke(Action action) { }
            }
        }
    }
}
