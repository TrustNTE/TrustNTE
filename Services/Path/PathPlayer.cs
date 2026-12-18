using System;
using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.Pathing;
using TrustNTE.Services.Interfaces;

namespace TrustNTE.Services.Pathing
{
    /// <summary>
    /// PathPlayer 闭环走位：按坐标走路，不按时间走路。
    ///
    /// 与 MacroPlayer（开环时间轴回放）互补：宏管战斗/UI，PathPlayer 管"从 A 走到 B"。
    /// 每拍循环：读定位 + 读朝向 → 算到当前路点的方位角偏差 → 小步注入鼠标修正 → 按住 W 推进 →
    /// 接近路点切下一个 → 末点到达收工。角色速度只影响耗时，不影响能否到达（任意角色/按不按 Shift 都收敛）。
    ///
    /// 安全网：起点门限 / 定位陈旧先保直行后硬中止 / 朝向陈旧停用转向保直行 / 卡住检测中止（统一收摊释放 W）。
    /// 线程模型：RunAsync 在后台线程跑（Task.Run 调用）；UI 层通过 StatusChanged/进度属性轮询展示。
    /// </summary>
    public sealed class PathPlayer
    {
        public const int VkW = 0x57;
        public const int VkS = 0x53;

        public enum RunState { Idle, Running, Finished, Aborted }

        private readonly IPositionService _positionService;
        private readonly IHeadingService _headingService;
        private readonly IPathActuator _actuator;
        private readonly Action<string>? _log;

        private volatile RunState _state = RunState.Idle;
        private string _abortReason = string.Empty;
        private int _waypointIndex;
        private double _distanceToTargetCm;

        public RunState State => _state;
        public string AbortReason => _abortReason;
        public int WaypointIndex => _waypointIndex;
        public double DistanceToTargetCm => _distanceToTargetCm;

        /// <summary>状态/进度文本（后台线程触发，UI 订阅需自行切线程）。</summary>
        public event Action<string>? StatusChanged;

        public PathPlayer(IPositionService positionService, IHeadingService headingService,
                          IPathActuator actuator, Action<string>? log = null)
        {
            _positionService = positionService;
            _headingService = headingService;
            _actuator = actuator;
            _log = log;
        }

        // ── 纯函数（可单测）──

        /// <summary>方位角：0°= -Y 方向（上），顺时针。与录制数据验证过的公式一致（误差 ≤3.3°）。</summary>
        public static double BearingDeg(double dx, double dy)
            => (Math.Atan2(dx, -dy) * 180.0 / Math.PI + 360.0) % 360.0;

        /// <summary>角度差规范化到 (-180, 180]。</summary>
        public static double Wrap180(double deg)
            => ((deg + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;

        /// <summary>单拍转向量：偏差角 → 鼠标计数（限幅小步转 + 死区）。返回 0 表示不注入。</summary>
        public static int SteerCounts(double errDeg, double degPerCount, int maxCounts, double deadbandDeg)
        {
            if (Math.Abs(errDeg) < deadbandDeg) return 0;
            var counts = (int)Math.Round(errDeg / degPerCount);
            if (counts > maxCounts) counts = maxCounts;
            if (counts < -maxCounts) counts = -maxCounts;
            return counts;
        }

        /// <summary>路点抽稀：相邻路点最小间距（厘米），生成路线文件用。</summary>
        public static Models.Pathing.PathRoute ThinRoute(System.Collections.Generic.IEnumerable<(double X, double Y, double? Heading)> points, int minGapCm = 200)
        {
            var route = new Models.Pathing.PathRoute();
            double? lx = null, ly = null;
            foreach (var (x, y, h) in points)
            {
                if (lx.HasValue)
                {
                    var ddx = x - lx.Value; var ddy = y - ly.Value;
                    if (Math.Sqrt(ddx * ddx + ddy * ddy) < minGapCm) continue;
                }
                route.Waypoints.Add(new PathWaypoint { X = x, Y = y, HeadingHint = h });
                lx = x; ly = y;
            }
            return route;
        }

        // ── 主循环 ──

        /// <summary>跑一条路线（阻塞直到完成/中止/取消；调用方放 Task.Run）。</summary>
        public async Task RunAsync(PathRoute route, PathPlayerConfig cfg, CancellationToken ct)
        {
            if (_state == RunState.Running) throw new InvalidOperationException("PathPlayer 已在运行");
            if (route.Waypoints.Count == 0) throw new ArgumentException("路线为空", nameof(route));
            _state = RunState.Running;
            _abortReason = string.Empty;
            _waypointIndex = 0;
            var wDown = false;
            var sDown = false;
            try
            {
                Say($"[PathPlayer] 开跑：{route.Name}，{route.Waypoints.Count} 个路点");

                // 起点门限：离首路点太远说明起点不对，硬拒绝
                var p0 = _positionService.Latest;
                if (p0 == null) { Abort("无定位数据：请先开启抓包定位"); return; }
                var d0 = DistCm(p0.X, p0.Y, route.Waypoints[0]);
                if (d0 > cfg.StartGateRadiusCm) { Abort($"起点偏离首路点 {d0:F0}cm，超过门限 {cfg.StartGateRadiusCm}cm"); return; }

                var stuckAnchor = p0;
                var stuckAnchorMs = NowMs();
                var staleSinceMs = 0L;
                var hasStaleAnchor = false;
                long lastInjectMs = long.MinValue;
                long lastPressMs = 0;

                var speed = new SpeedTracker();
                int arriveHits = 0;
                double prevDistLast = double.MaxValue;
                bool wasTurning = false;
                long turnSinceMs = 0;
                double turnStartErr = 0;
                bool noProgressWarned = false;
                long forceWalkUntilMs = 0;
                int stuckHits = 0;
                double bestDistCm = double.MaxValue;
                long bestDistMs = NowMs();
                long forceRealignUntilMs = 0;
                string lastMoveLog = string.Empty;

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var now = NowMs();
                    var pos = _positionService.Latest;

                    // ── 定位新鲜度：旧了就松 W 原地等 ──
                    // 旧做法是"保直行"，但方向可能是错的，越走越偏；松开会自然停下，样本回来立刻接着纠正。
                    if (pos == null || now - pos.Timestamp.Ticks / TimeSpan.TicksPerMillisecond > cfg.PositionStaleMs)
                    {
                        if (wDown) { _actuator.KeyUp(VkW); wDown = false; }
                        if (!hasStaleAnchor)
                        {
                            staleSinceMs = now; hasStaleAnchor = true;
                            Say("[PathPlayer] 定位陈旧，先松 W 原地等样本");
                        }
                        if (now - staleSinceMs > cfg.PositionStaleAbortMs)
                            { Abort("定位长时间无更新（切图/掉线？），中止"); return; }
                        await TickDelay(cfg, ct);
                        continue;
                    }
                    hasStaleAnchor = false;

                    speed.Push(now, pos.X, pos.Y);
                    var vCmPerSec = speed.CmPerSec;

                    // ── 路点推进 ──
                    while (_waypointIndex < route.Waypoints.Count - 1 &&
                           DistCm(pos.X, pos.Y, route.Waypoints[_waypointIndex]) < cfg.ArriveRadiusCm)
                    {
                        _waypointIndex++;
                        Say($"[PathPlayer] 到达路点 {_waypointIndex}/{route.Waypoints.Count}");
                    }
                    var last = route.Waypoints[^1];
                    var distLast = DistCm(pos.X, pos.Y, last);
                    _distanceToTargetCm = distLast;

                    // 距离新鲜度：有靠近就刷新，长时间没靠近说明走偏/被挡 → 强制重新对准（回到主线）
                    if (distLast < bestDistCm - 50)
                    {
                        bestDistCm = distLast;
                        bestDistMs = now;
                    }
                    else if (_waypointIndex == route.Waypoints.Count - 1 &&
                             distLast > cfg.ArriveRadiusCm * 1.5 &&
                             now - bestDistMs > cfg.DeviationRealignMs &&
                             now >= forceRealignUntilMs)
                    {
                        forceRealignUntilMs = now + 1200;
                        bestDistMs = now;
                        Say($"[PathPlayer] 偏离：{cfg.DeviationRealignMs / 1000}s 没靠近（距目标 {distLast:F0}cm），松 W 重新对准");
                    }

                    // ── 到达确认：连续 N 个新鲜样本都在半径内才算到（单帧抖动/延迟跳变不算）──
                    if (distLast < cfg.ArriveRadiusCm)
                    {
                        arriveHits++;
                        if (arriveHits >= Math.Max(1, cfg.ArriveConfirmSamples))
                        {
                            _state = RunState.Finished;
                            Say($"[PathPlayer] 到达终点（{distLast:F0}cm 内，连续 {arriveHits} 帧确认），收工");
                            return;
                        }
                    }
                    else
                    {
                        arriveHits = 0;
                    }

                    // 已经擦过目标点（刚在半径内、这帧开始变远且仍在两倍半径内）：门口是范围交互，别再折返来回摆
                    if (arriveHits > 0 && distLast > prevDistLast + 30 && distLast < cfg.ArriveRadiusCm * 2)
                    {
                        _state = RunState.Finished;
                        Say($"[PathPlayer] 已越过终点（最近 {prevDistLast:F0}cm，现在 {distLast:F0}cm），收工");
                        return;
                    }
                    prevDistLast = distLast;

                    var target = route.Waypoints[_waypointIndex];
                    var bearing = BearingDeg(target.X - pos.X, target.Y - pos.Y);

                    // ── 朝向 ──
                    var h = _headingService.Latest;
                    var headingFresh = h != null &&
                        now - h.Timestamp.Ticks / TimeSpan.TicksPerMillisecond <= cfg.HeadingStaleMs &&
                        h.Confidence >= cfg.MinHeadingConfidence;
                    var err = headingFresh ? Wrap180(bearing - h!.HeadingDegrees) : 0;
                    var absErr = Math.Abs(err);

                    // ── 先转后走（玩家中途转视角/大角度偏差时，先停下把镜头摆正）──
                    // 偏离重对准窗口内把阈值收紧一半，逼它先把方向摆正再推进
                    var turnThreshold = now < forceRealignUntilMs ? cfg.TurnFirstDeg * 0.5 : cfg.TurnFirstDeg;
                    bool turning;
                    if (!headingFresh) turning = false;                 // 朝向不可用：只能直行赌一把（有卡住兜底）
                    else if (now < forceWalkUntilMs) turning = false;   // 刚判定"转向无效"，先直行试探一段
                    else if (wasTurning) turning = absErr > cfg.TurnResumeDeg;   // 滞回：转到 10° 内才起步
                    else turning = absErr > turnThreshold;

                    // 转向无效（朝向卡住/注入没生效）→ 降级直行试探，别原地死转
                    if (turning)
                    {
                        if (!wasTurning) { turnSinceMs = now; turnStartErr = absErr; }
                        else if (now - turnSinceMs > cfg.TurnNoProgressMs && absErr > turnStartErr - 5)
                        {
                            if (!noProgressWarned)
                            {
                                noProgressWarned = true;
                                Say($"[PathPlayer] 转向 {cfg.TurnNoProgressMs / 1000}s 偏差没收敛（{absErr:F0}°），降级直行试探");
                            }
                            turning = false;
                            forceWalkUntilMs = now + cfg.TurnNoProgressMs;
                            turnSinceMs = 0;
                        }
                    }
                    else if (now >= forceWalkUntilMs)
                    {
                        turnSinceMs = 0;
                        noProgressWarned = false;
                    }
                    wasTurning = turning;

                    // ── 刹车：按当前速度 + 延迟补偿，估计下一拍会不会冲过终点 ──
                    bool overshoot = false;
                    if (_waypointIndex == route.Waypoints.Count - 1 && vCmPerSec > 1)
                    {
                        var coast = vCmPerSec * Math.Max(0, cfg.LatencyCompMs) / 1000.0;
                        var stopAt = cfg.ArriveRadiusCm * 0.35;
                        if (distLast < coast + stopAt) overshoot = true;
                    }

                    bool wantW = !turning && !overshoot;

                    // ── W 控制：成对按下/松开 + 心跳重按（长按丢键自愈）──
                    if (wantW)
                    {
                        if (!wDown)
                        {
                            _actuator.KeyDown(VkW);
                            wDown = true;
                            lastPressMs = now;
                            stuckAnchorMs = now;               // 重新起步，卡住窗口从头计时
                        }
                        else if (cfg.HeartbeatMs > 0 && now - lastPressMs > cfg.HeartbeatMs)
                        {
                            _actuator.KeyUp(VkW);
                            _actuator.KeyDown(VkW);
                            lastPressMs = now;
                        }
                    }
                    else if (wDown)
                    {
                        _actuator.KeyUp(VkW);
                        wDown = false;
                    }

                    // ── 转向注入（只在需要转、且不在刹车的最后一小段时做）──
                    if (headingFresh && now - lastInjectMs >= cfg.TurnCooldownMs)
                    {
                        var counts = SteerCounts(err, cfg.DegPerCount, cfg.MaxCountsPerTick, cfg.DeadbandDeg);
                        if (counts != 0)
                        {
                            _actuator.MouseMoveRelative(counts, 0);
                            lastInjectMs = now;
                        }
                    }

                    // ── 卡住检测（按住 W 期间位移过小）→ 先退让重试，别一次就中止 ──
                    if (wDown && now - stuckAnchorMs >= cfg.StuckWindowMs)
                    {
                        var mdx = pos.X - stuckAnchor.X; var mdy = pos.Y - stuckAnchor.Y;
                        var moved = Math.Sqrt(mdx * mdx + mdy * mdy);
                        if (moved < cfg.StuckMinMoveCm)
                        {
                            stuckHits++;
                            if (stuckHits > cfg.StuckRetries)
                                { Abort($"卡住：{cfg.StuckWindowMs / 1000}s 位移仅 {moved:F0}cm，退让 {cfg.StuckRetries} 次仍无进展（撞墙/被挡？）"); return; }

                            // 退让：松 W → 按 S 后退一小段 → 下一拍按新坐标重算方位，等于自己走回主线
                            _actuator.KeyUp(VkW);
                            wDown = false;
                            Say($"[PathPlayer] 疑似卡住（{cfg.StuckWindowMs / 1000}s 只走 {moved:F0}cm），后退 {cfg.BackoffMs}ms 重新对准（{stuckHits}/{cfg.StuckRetries}）");
                            _actuator.KeyDown(VkS);
                            sDown = true;
                            try { await Task.Delay(Math.Max(100, cfg.BackoffMs), ct); }
                            finally { if (sDown) { _actuator.KeyUp(VkS); sDown = false; } }

                            stuckAnchor = _positionService.Latest ?? pos;
                            stuckAnchorMs = NowMs();
                            forceRealignUntilMs = NowMs() + 1200;   // 退完先对准再走
                            await Task.Delay(150, ct);
                            continue;
                        }

                        stuckHits = 0;
                        stuckAnchor = pos;
                        stuckAnchorMs = now;
                    }

                    // 状态行：变化时才打，避免每 100ms 刷一条
                    var line = $"{(turning ? "原地转向" : overshoot ? "减速停步" : "直线推进")} | 偏差 {err:F0}° | 距目标 {distLast:F0}cm | 速度 {vCmPerSec:F0}cm/s";
                    if (line != lastMoveLog) { lastMoveLog = line; Say($"[PathPlayer] {line}"); }

                    await TickDelay(cfg, ct);
                }
            }
            catch (OperationCanceledException)
            {
                _state = RunState.Aborted;
                _abortReason = "手动停止";
                Say("[PathPlayer] 手动停止");
            }
            finally
            {
                if (wDown) _actuator.KeyUp(VkW);
                if (sDown) _actuator.KeyUp(VkS);
            }

            void Abort(string reason)
            {
                _state = RunState.Aborted;
                _abortReason = reason;
                Say($"[PathPlayer] 中止：{reason}");
            }
        }

        private static Task TickDelay(PathPlayerConfig cfg, CancellationToken ct)
            => Task.Delay(cfg.TickMs, ct);

        private static double DistCm(double x, double y, PathWaypoint wp)
        {
            var dx = wp.X - x; var dy = wp.Y - y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static long NowMs() => DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;

        /// <summary>粗略速度估计：相邻样本位移/时间做指数平滑，只用于刹车预判（不追求精度）。</summary>
        private sealed class SpeedTracker
        {
            private bool _has;
            private double _lastX, _lastY;
            private long _lastMs;
            private double _cmPerSec;

            public double CmPerSec => _cmPerSec;

            public void Push(long nowMs, double x, double y)
            {
                if (_has)
                {
                    var dt = (nowMs - _lastMs) / 1000.0;
                    if (dt >= 0.08)
                    {
                        var dx = x - _lastX; var dy = y - _lastY;
                        var v = Math.Sqrt(dx * dx + dy * dy) / dt;
                        // 抓包样本间隔不匀（偶发跳点/切层）会算出 1700cm/s 这种假速度，按角色上限封顶
                        if (v > 600) v = 600;
                        _cmPerSec = _cmPerSec <= 0 ? v : _cmPerSec * 0.6 + v * 0.4;
                    }
                }
                _lastX = x; _lastY = y; _lastMs = nowMs; _has = true;
            }
        }

        private void Say(string msg)
        {
            _log?.Invoke(msg);
            StatusChanged?.Invoke(msg);
        }
    }
}
