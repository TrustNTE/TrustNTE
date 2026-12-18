namespace TrustNTE.Services.Dps.LocalV2
{
    /// <summary>
    /// 一套 wire 布局（协议事实，不是代码）：字段上限、请求/结算字段号、netfight tag、结算样式。
    /// v6：字段上限 219/213、请求 100、结算 142/139，伤害二元组；
    /// v7：字段上限 219、请求 101、结算 146，伤害三元组；
    /// v8：字段上限 230、请求 101、结算 150，伤害三元组（收尾多 1 bit）。
    /// 布局可以并存（DpsWireLayout.KnownProfiles），由 DpsLocalEngineV2 对每条连接并行探测。
    /// </summary>
    internal sealed record DpsWireLayout(
        byte ComponentPrefix,
        uint Channel,
        uint FieldUpperExclusive,
        uint RequestIndex,
        uint SettlementIndex,
        byte NetfightTag,
        DpsSettlementFormat SettlementFormat)
    {
        public static readonly DpsWireLayout Current = new(
            ComponentPrefix: 13, Channel: 3, FieldUpperExclusive: 230,
            RequestIndex: 101, SettlementIndex: 150, NetfightTag: 7,
            SettlementFormat: DpsSettlementFormat.V8);

        /// <summary>优先从 Assets/Nte_Dps/protocol_schema.json 加载；缺失/损坏时回退到内置配置。</summary>
        public static readonly IReadOnlyList<DpsWireLayout> KnownProfiles = DpsProtocolSchema.LoadProfiles();

        public bool IsValid =>
            ComponentPrefix < 64 &&
            FieldUpperExclusive >= 2 && FieldUpperExclusive <= 65536 &&
            RequestIndex < FieldUpperExclusive &&
            SettlementIndex < FieldUpperExclusive &&
            RequestIndex != SettlementIndex;

        public string Name => $"u{FieldUpperExclusive}/r{RequestIndex}/s{SettlementIndex}/{SettlementFormat}";
    }

    /// <summary>结算伤害语法：v6 二元组，v7/v8 带标记的三元组。</summary>
    internal enum DpsSettlementFormat { V6, V7, V8 }

    /// <summary>一条已确认的连接（本地/服务器地址端口 + prefix）。</summary>
    internal sealed record DpsFlowKey(
        string Local, string Remote, ushort LocalPort, ushort RemotePort, byte Prefix);
}