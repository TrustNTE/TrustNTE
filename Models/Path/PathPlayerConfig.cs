namespace TrustNTE.Models.Pathing
{
    /// <summary>PathPlayer 闭环走位参数。初值来自 2026-12-11 实测标定，闭环本身吸收小误差，可微调。</summary>
    public sealed class PathPlayerConfig
    {
        /// <summary>鼠标移动 1 个计数镜头转多少度（2026-12-11 标定 0.07；正=鼠标右移朝向增大）。</summary>
        public double DegPerCount { get; set; } = 0.07;

        /// <summary>判定到达路点的半径（厘米）。</summary>
        public int ArriveRadiusCm { get; set; } = 300;

        /// <summary>起点门限：开跑时若离首路点超过此距离则拒绝（厘米）。</summary>
        public int StartGateRadiusCm { get; set; } = 5000;

        /// <summary>定位数据超过此毫秒视为陈旧（切图/掉线）。</summary>
        public int PositionStaleMs { get; set; } = 2000;

        /// <summary>朝向数据超过此毫秒视为陈旧（停用转向修正，保直行）。</summary>
        public int HeadingStaleMs { get; set; } = 2000;

        /// <summary>朝向置信度低于此值不使用。</summary>
        public double MinHeadingConfidence { get; set; } = 0.60;

        /// <summary>控制节拍（毫秒）。</summary>
        public int TickMs { get; set; } = 100;

        /// <summary>单次转向注入的鼠标计数上限（小步转：箭头更新有滞后，忌一口气大角度）。</summary>
        public int MaxCountsPerTick { get; set; } = 70;

        /// <summary>注入一次后冷却毫秒：等箭头跟上来再评估，防过冲。</summary>
        public int TurnCooldownMs { get; set; } = 300;

        /// <summary>角度偏差小于此值不注入（死区，粗匹配噪声 ±2°）。</summary>
        public double DeadbandDeg { get; set; } = 6;

        /// <summary>卡住检测窗口（毫秒）：按住 W 期间位移过小则中止。</summary>
        public int StuckWindowMs { get; set; } = 6000;

        /// <summary>卡住检测：窗口内位移小于此值（厘米）判定卡住。</summary>
        public int StuckMinMoveCm { get; set; } = 100;

        /// <summary>定位陈旧超过此毫秒硬中止（一直保直行没意义）。</summary>
        public int PositionStaleAbortMs { get; set; } = 8000;

        /// <summary>浅拷贝：调用方临时改一两项（到达半径/起点门限/陈旧阈值）不污染全局配置。</summary>
        public PathPlayerConfig Clone() => (PathPlayerConfig)MemberwiseClone();

        // ── 抗干扰（2026-12-13 实测：玩家中途转视角/网络抽帧会让边冲边拐跑偏，改为先转后走）──

        /// <summary>偏差超过此角度就先松 W 原地转，转到位再走（防止一边朝错方向冲一边慢慢拐）。</summary>
        public double TurnFirstDeg { get; set; } = 25;

        /// <summary>转向阶段偏差回落到此角度以内才重新按 W（滞回，避免在阈值上抖）。</summary>
        public double TurnResumeDeg { get; set; } = 10;

        /// <summary>连续转向超过此毫秒且偏差没收敛（朝向不可信/注入无效）就降级为直行试探。</summary>
        public int TurnNoProgressMs { get; set; } = 2500;

        /// <summary>到达确认：连续多少个新鲜定位样本都落在到达半径内才算真到（防单帧抖动提前收工）。</summary>
        public int ArriveConfirmSamples { get; set; } = 3;

        /// <summary>W 键心跳重按间隔（毫秒）：长时间按住时游戏偶尔会丢键，松一下再按。</summary>
        public int HeartbeatMs { get; set; } = 900;

        /// <summary>网络/渲染延迟补偿（毫秒）：用速度估算这一段时间会冲出多远，提前松 W。</summary>
        public int LatencyCompMs { get; set; } = 250;

        /// <summary>卡住（撞墙/被挡）时先退让重试几次，别一次就中止。</summary>
        public int StuckRetries { get; set; } = 3;

        /// <summary>退让时按 S 后退的时长（毫秒）。</summary>
        public int BackoffMs { get; set; } = 350;

        /// <summary>多久没靠近目标就强制重新对准（毫秒）。玩家转视角/被怪挡会触发。</summary>
        public int DeviationRealignMs { get; set; } = 3000;
    }
}
