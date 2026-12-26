using Moq;
using OpenCvSharp;
using TrustNTE.Models.Heading;
using TrustNTE.Models.Macro;
using TrustNTE.Models.Position;
using TrustNTE.Services;
using TrustNTE.Services.Interfaces;
using TrustNTE.Services.Macro;
using Xunit;

namespace TrustNTE.FunctionalTests.Services;

/// <summary>宏回放位置门控、定位轨迹录制器、任务运行时账本/车道协调、热键录入闸门。</summary>
public class MacroAndRuntimeTests
{
    private static PositionSample Sample(double x, double y, int w = 1920)
        => new(x, y, 0, 0, 0, w, "main", DateTime.UtcNow);

    private static MacroFile MacroWithAnchor(double x, double y, PositionGateMode mode = PositionGateMode.StartOnly, double radius = 300)
        => new()
        {
            Info = new MacroInfo { PositionGate = mode, PositionGateRadiusCm = radius },
            MacroEvents = new List<MacroEvent>
            {
                new() { Type = MacroEventType.KeyDown, Time = 0 },
                new() { Type = MacroEventType.MouseDown, Time = 10, Position = new PositionSnapshot { X = x, Y = y } },
            },
        };

    // ───────────────────────── PositionGate ─────────────────────────

    [Fact]
    public void GateResult_Allowed_OnlyRejectedBlocks()
    {
        Assert.True(new GateResult(GateVerdict.Allowed, "").Allowed);
        Assert.True(new GateResult(GateVerdict.Skipped, "").Allowed);
        Assert.False(new GateResult(GateVerdict.Rejected, "").Allowed);
    }

    [Fact]
    public void PositionGate_Off_Skips()
    {
        var r = PositionGate.CheckStart(MacroWithAnchor(0, 0, PositionGateMode.Off), null);
        Assert.Equal(GateVerdict.Skipped, r.Verdict);
        Assert.Equal("位置门控已关闭", r.Message);
    }

    [Fact]
    public void PositionGate_NoRecordedCoordinate_Skips()
    {
        var macro = new MacroFile { Info = new MacroInfo { PositionGate = PositionGateMode.StartOnly }, MacroEvents = new List<MacroEvent> { new() } };
        var r = PositionGate.CheckStart(macro, null);

        Assert.Equal(GateVerdict.Skipped, r.Verdict);
        Assert.Equal("该宏未录制坐标，跳过位置校验", r.Message);
    }

    [Fact]
    public void PositionGate_NoPositionServiceOrNotRunning_SkipsWithReason()
    {
        var macro = MacroWithAnchor(10, 20);

        var r1 = PositionGate.CheckStart(macro, null);
        Assert.Equal(GateVerdict.Skipped, r1.Verdict);
        Assert.Equal("抓包未运行，取不到当前位置，已放行（开启抓包可启用位置校验）", r1.Message);

        var stopped = new Mock<IPositionService>();
        stopped.SetupGet(p => p.IsRunning).Returns(false);
        Assert.Equal(GateVerdict.Skipped, PositionGate.CheckStart(macro, stopped.Object).Verdict);
    }

    [Fact]
    public void PositionGate_RunningWithoutFix_Skips()
    {
        var pos = new Mock<IPositionService>();
        pos.SetupGet(p => p.IsRunning).Returns(true);
        pos.SetupGet(p => p.Latest).Returns((PositionSample?)null);

        var r = PositionGate.CheckStart(MacroWithAnchor(0, 0), pos.Object);

        Assert.Equal(GateVerdict.Skipped, r.Verdict);
        Assert.Equal("尚未取得定位，已放行", r.Message);
    }

    [Fact]
    public void PositionGate_WithinRadius_Allowed()
    {
        var pos = new Mock<IPositionService>();
        pos.SetupGet(p => p.IsRunning).Returns(true);
        pos.SetupGet(p => p.Latest).Returns(Sample(100, 0));

        var r = PositionGate.CheckStart(MacroWithAnchor(0, 0), pos.Object);

        Assert.Equal(GateVerdict.Allowed, r.Verdict);
        Assert.True(r.Allowed);
        Assert.Equal("起点校验通过（偏差 100cm / 容差 300cm）", r.Message);
    }

    [Theory]
    [InlineData(300.0, GateVerdict.Allowed)]     // 恰好等于容差不算超过
    [InlineData(300.1, GateVerdict.Rejected)]
    [InlineData(1000.0, GateVerdict.Rejected)]
    public void PositionGate_RadiusBoundary(double distance, GateVerdict expected)
    {
        var pos = new Mock<IPositionService>();
        pos.SetupGet(p => p.IsRunning).Returns(true);
        pos.SetupGet(p => p.Latest).Returns(Sample(distance, 0));

        var r = PositionGate.CheckStart(MacroWithAnchor(0, 0), pos.Object);

        Assert.Equal(expected, r.Verdict);
        if (expected == GateVerdict.Rejected)
        {
            Assert.False(r.Allowed);
            Assert.Contains("已拒绝回放", r.Message);
            Assert.Contains("超过容差 300cm", r.Message);
        }
    }

    [Fact]
    public void PositionGate_UsesFirstPositionEventAsAnchor_And2DDistanceIgnoresZ()
    {
        var macro = new MacroFile
        {
            Info = new MacroInfo { PositionGate = PositionGateMode.Continuous, PositionGateRadiusCm = 100 },
            MacroEvents = new List<MacroEvent>
            {
                new() { Position = null },
                new() { Position = new PositionSnapshot { X = 100, Y = 200, Z = 9999 } },
                new() { Position = new PositionSnapshot { X = 0, Y = 0 } },
            },
        };
        var pos = new Mock<IPositionService>();
        pos.SetupGet(p => p.IsRunning).Returns(true);
        pos.SetupGet(p => p.Latest).Returns(new PositionSample(160, 280, -500, 0, 0, 1920, "main", DateTime.UtcNow));

        var r = PositionGate.CheckStart(macro, pos.Object);

        Assert.Equal(GateVerdict.Allowed, r.Verdict); // 距离恰好 100，使用第二个事件的锚点 (100,200)
        Assert.Contains("偏差 100cm", r.Message);
    }

    [Fact]
    public void PositionGate_CustomRadius_IsRespected()
    {
        var pos = new Mock<IPositionService>();
        pos.SetupGet(p => p.IsRunning).Returns(true);
        pos.SetupGet(p => p.Latest).Returns(Sample(500, 0));

        Assert.Equal(GateVerdict.Allowed, PositionGate.CheckStart(MacroWithAnchor(0, 0, PositionGateMode.StartOnly, 1000), pos.Object).Verdict);
        Assert.Equal(GateVerdict.Rejected, PositionGate.CheckStart(MacroWithAnchor(0, 0, PositionGateMode.StartOnly, 499), pos.Object).Verdict);
    }

    [Fact]
    public void PositionGate_DistanceCm_Helper()
    {
        Assert.Equal(5, PositionGate.DistanceCm(Sample(0, 0), new PositionSnapshot { X = 3, Y = 4 }), 6);
    }

    // ───────────────────────── PositionTrackRecorder ─────────────────────────

    [Fact]
    public void Recorder_SeedsFromLatestAtConstruction_AndAppendsEvents()
    {
        var svc = new Mock<IPositionService>();
        svc.SetupGet(p => p.Latest).Returns(Sample(11, 22));

        using var rec = new PositionTrackRecorder(svc.Object);

        Assert.Equal(1, rec.Count);
        var first = rec.Snapshot()[0];
        Assert.Equal(11, first.Position.X);
        Assert.Equal(22, first.Position.Y);
        Assert.True(first.TimeMs >= 0);
        Assert.Null(first.HeadingDeg);

        svc.Raise(s => s.PositionChanged += null, Sample(33, 44));

        Assert.Equal(2, rec.Count);
        Assert.Equal(33, rec.Snapshot()[1].Position.X);
    }

    [Fact]
    public void Recorder_NoLatest_StartsEmpty()
    {
        var svc = new Mock<IPositionService>();
        svc.SetupGet(p => p.Latest).Returns((PositionSample?)null);

        using var rec = new PositionTrackRecorder(svc.Object);
        Assert.Equal(0, rec.Count);

        svc.Raise(s => s.PositionChanged += null, Sample(1, 2));
        Assert.Equal(1, rec.Count);
    }

    [Fact]
    public void Recorder_NullService_IsSafe()
    {
        using var rec = new PositionTrackRecorder(null);
        Assert.Equal(0, rec.Count);
        Assert.Empty(rec.Snapshot());
        rec.Dispose(); // 二次释放安全
        rec.Dispose();
    }

    [Fact]
    public void Recorder_RecordsHeadingDiagnostics_WithAgeComputedAtWriteTime()
    {
        var pos = new Mock<IPositionService>();
        var heading = new Mock<IHeadingService>();
        heading.SetupGet(h => h.Latest).Returns(new HeadingResult(90.5, 0.92, new Rect(1, 2, 3, 4), new Point2f(5, 6), DateTime.Now.AddMilliseconds(-250)));

        using var rec = new PositionTrackRecorder(pos.Object, heading.Object);
        pos.Raise(s => s.PositionChanged += null, Sample(0, 0));

        var pt = rec.Snapshot()[0];
        Assert.Equal(90.5, pt.HeadingDeg);
        Assert.Equal(0.92, pt.HeadingConf);
        Assert.NotNull(pt.HeadingAgeMs);
        Assert.InRange(pt.HeadingAgeMs!.Value, 240, 5000);
    }

    [Fact]
    public void Recorder_FutureHeadingTimestamp_ClampsAgeToZero()
    {
        var pos = new Mock<IPositionService>();
        var heading = new Mock<IHeadingService>();
        heading.SetupGet(h => h.Latest).Returns(new HeadingResult(10, 0.8, new Rect(), new Point2f(), DateTime.Now.AddSeconds(5)));

        using var rec = new PositionTrackRecorder(pos.Object, heading.Object);
        pos.Raise(s => s.PositionChanged += null, Sample(0, 0));

        Assert.Equal(0, rec.Snapshot()[0].HeadingAgeMs);
    }

    [Fact]
    public void Recorder_SnapshotIsDefensiveCopy_AndDisposeUnsubscribes()
    {
        var svc = new Mock<IPositionService>();
        svc.SetupGet(p => p.Latest).Returns(Sample(1, 1));

        var rec = new PositionTrackRecorder(svc.Object);
        var snap = rec.Snapshot();
        snap.Clear();
        Assert.Equal(1, rec.Count);

        rec.Dispose();
        svc.Raise(s => s.PositionChanged += null, Sample(2, 2));
        Assert.Equal(1, rec.Count); // 已退订
    }

    // ───────────────────────── TaskRuntimeRegistry / TaskLaneCoordinator ─────────────────────────

    private sealed class FakeRuntime : TaskRuntimeRegistry.ITaskRuntime
    {
        private readonly Action? _onStop;
        public FakeRuntime(string name, Action? onStop = null) { TaskName = name; _onStop = onStop; }
        public string TaskName { get; }
        public TimeSpan LastTimeout { get; private set; }
        public int StopCalls { get; private set; }
        public bool ThrowOnStop { get; set; }

        public Task StopAsync(TimeSpan timeout)
        {
            StopCalls++;
            LastTimeout = timeout;
            _onStop?.Invoke();
            if (ThrowOnStop) throw new InvalidOperationException("stop failed");
            return Task.CompletedTask;
        }

        public bool TryStart() => true;
    }

    private static void CleanRegistry()
    {
        foreach (var t in TaskRuntimeRegistry.Snapshot()) TaskRuntimeRegistry.Unregister(t);
    }

    [Fact]
    public void Registry_RegisterUnregister_DedupsAndNotifiesChanged()
    {
        CleanRegistry();
        int changed = 0;
        void OnChanged() => changed++;
        TaskRuntimeRegistry.Changed += OnChanged;
        try
        {
            var a = new FakeRuntime("A");
            var b = new FakeRuntime("B");

            TaskRuntimeRegistry.Register(a);
            TaskRuntimeRegistry.Register(a); // 重复注册忽略
            TaskRuntimeRegistry.Register(b);

            Assert.Equal(2, TaskRuntimeRegistry.Count);
            Assert.Equal(new[] { a, b }, TaskRuntimeRegistry.Snapshot());
            Assert.Equal(3, changed); // 每次 Register 都触发 Changed（含重复）

            TaskRuntimeRegistry.Unregister(a);
            TaskRuntimeRegistry.Unregister(new FakeRuntime("不在账本"));
            Assert.Equal(1, TaskRuntimeRegistry.Count);
            Assert.Same(b, TaskRuntimeRegistry.Snapshot()[0]);
            Assert.Equal(5, changed);
        }
        finally
        {
            TaskRuntimeRegistry.Changed -= OnChanged;
            CleanRegistry();
        }
    }

    [Fact]
    public async Task Registry_StopAllAsync_StopsEachWithTimeout_AndIsolatesExceptions()
    {
        CleanRegistry();
        try
        {
            var first = new FakeRuntime("1");
            var broken = new FakeRuntime("2") { ThrowOnStop = true };
            var third = new FakeRuntime("3");
            TaskRuntimeRegistry.Register(first);
            TaskRuntimeRegistry.Register(broken);
            TaskRuntimeRegistry.Register(third);

            await TaskRuntimeRegistry.StopAllAsync(TimeSpan.FromMilliseconds(1234));

            Assert.Equal(1, first.StopCalls);
            Assert.Equal(1, broken.StopCalls);
            Assert.Equal(1, third.StopCalls);
            Assert.Equal(TimeSpan.FromMilliseconds(1234), third.LastTimeout);
        }
        finally
        {
            CleanRegistry();
        }
    }

    [Fact]
    public async Task Registry_WaitAllStoppedAsync_EmptyIsImmediateTrue()
    {
        CleanRegistry();
        Assert.True(await TaskRuntimeRegistry.WaitAllStoppedAsync(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task Registry_WaitAllStoppedAsync_WaitsUntilUnregistered()
    {
        CleanRegistry();
        FakeRuntime? runtime = null;
        runtime = new FakeRuntime("slow", onStop: () => TaskRuntimeRegistry.Unregister(runtime!));
        TaskRuntimeRegistry.Register(runtime);
        try
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(60);
                TaskRuntimeRegistry.Unregister(runtime);
            });

            bool stopped = await TaskRuntimeRegistry.WaitAllStoppedAsync(TimeSpan.FromSeconds(3));
            Assert.True(stopped);
        }
        finally
        {
            CleanRegistry();
        }
    }

    [Fact]
    public async Task Registry_WaitAllStoppedAsync_TimesOutWhenStillRunning()
    {
        CleanRegistry();
        var runtime = new FakeRuntime("stuck");
        TaskRuntimeRegistry.Register(runtime);
        try
        {
            bool stopped = await TaskRuntimeRegistry.WaitAllStoppedAsync(TimeSpan.FromMilliseconds(150));
            Assert.False(stopped);
        }
        finally
        {
            CleanRegistry();
        }
    }

    [Fact]
    public async Task TaskLaneCoordinator_PreemptStopsAllRegisteredTasks_WithTwoSecondTimeout()
    {
        CleanRegistry();
        try
        {
            FakeRuntime? r1 = null;
            r1 = new FakeRuntime("r1", () => TaskRuntimeRegistry.Unregister(r1!));
            var r2 = new FakeRuntime("r2");
            TaskRuntimeRegistry.Register(r1);
            TaskRuntimeRegistry.Register(r2);

            await new TaskLaneCoordinator().PreemptForUserTaskAsync();

            Assert.Equal(1, r1.StopCalls);
            Assert.Equal(1, r2.StopCalls);
            Assert.Equal(TimeSpan.FromSeconds(2), r1.LastTimeout);
            Assert.Equal(1, TaskRuntimeRegistry.Count); // r1 自行注销，r2 仍留在账本等待其自己退出
        }
        finally
        {
            CleanRegistry();
        }
    }

    // ───────────────────────── HotKeyCaptureGate ─────────────────────────

    [Fact]
    public void HotKeyCaptureGate_BeginEnd_AreIdempotentAndRaiseEvents()
    {
        HotKeyCaptureGate.End();
        int started = 0, ended = 0;
        void OnStarted() => started++;
        void OnEnded() => ended++;
        HotKeyCaptureGate.Started += OnStarted;
        HotKeyCaptureGate.Ended += OnEnded;
        try
        {
            Assert.False(HotKeyCaptureGate.IsCapturing);

            HotKeyCaptureGate.End(); // 未在录入时 End 无效
            Assert.Equal(0, ended);

            HotKeyCaptureGate.Begin();
            HotKeyCaptureGate.Begin(); // 重复 Begin 不重复触发
            Assert.True(HotKeyCaptureGate.IsCapturing);
            Assert.Equal(1, started);

            HotKeyCaptureGate.End();
            HotKeyCaptureGate.End();
            Assert.False(HotKeyCaptureGate.IsCapturing);
            Assert.Equal(1, ended);

            HotKeyCaptureGate.Begin();
            Assert.Equal(2, started);
        }
        finally
        {
            HotKeyCaptureGate.Started -= OnStarted;
            HotKeyCaptureGate.Ended -= OnEnded;
            HotKeyCaptureGate.End();
        }
    }
}