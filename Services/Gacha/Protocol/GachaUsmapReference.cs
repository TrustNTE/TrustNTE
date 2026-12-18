namespace TrustNTE.Services.Gacha.Protocol
{
    /// <summary>
    /// 从 <c>E:\异环解包\NTE_v1.3.usmap</c>（UE 反射类型映射，23042 个类型 / 4025 个枚举）提取的抽卡 RPC 线索。
    /// 仅作协议对照与后续解析参考，不参与当前 <see cref="GachaBlockParser"/> 的块解析逻辑。
    /// 详细取证、字段表与维护流程见 <c>Services\Gacha\Protocol\README.md</c>。
    /// </summary>
    public static class GachaUsmapReference
    {
        /// <summary>Common RPC：Character/Monopoly 抽卡记录与抽卡请求。</summary>
        public static class CommonRpc
        {
            public const string CToSEnum = "ECommonRPCMsgCToS";
            public const string SToCEnum = "ECommonRPCMsgSToC";

            public const int LotteryExtractRequest = 0;      // Lottery_Extract_Request
            public const int LotteryRecordRequest = 1;       // Lottery_Record_Request
            public const int LotteryExtractResult = 0;       // Lottery_Extract_Result_Responed
            public const int LotteryRecordResult = 1;        // Lottery_Record_Responed
        }

        /// <summary>Fork Lottery（SP 烙痕池）分页请求与响应消息枚举值。</summary>
        public static class ForkLotteryMsg
        {
            public const string CToSEnum = "EForkLotteryMsgCToS";
            public const string SToCEnum = "EForkLotteryMsgSToC";

            public const int LotteryReq = 0;
            public const int LotteryGuaranteeInfoReq = 1;
            public const int LotteryRecordBaseInfoReq = 2;
            public const int LotteryRecordPageInfoReq = 3;

            public const int LotteryRsp = 0;
            public const int LotteryGuaranteeInfoRsp = 1;
            public const int LotteryRecordBaseInfoRsp = 2;
            public const int LotteryRecordPageInfoRsp = 3;
        }

        /// <summary>Gashapon Lottery（骰子/扭蛋类活动）分页请求与响应消息枚举值。</summary>
        public static class GashaponLotteryMsg
        {
            public const string CtsEnum = "EGashaponLotteryMsgCTS";
            public const string StcEnum = "EGashaponLotteryMsgSTC";

            public const int LotteryReq = 0;
            public const int LotteryRecordPageInfoReq = 1;
            public const int LotteryRecordReq = 2;
            public const int LotteryRecordSkipAnim = 3;

            public const int LotteryRec = 0;
            public const int LotteryRecordPageInfoRec = 1;
            public const int LotteryRecordRec = 2;
        }

        /// <summary>Monopoly RPC（大富翁/角色限定池）记录与分页消息枚举值。</summary>
        public static class MonopolyLotteryMsg
        {
            public const string CToSEnum = "EMonopolyRPCMsgCToS";
            public const string SToCEnum = "EMonopolyRPCMsgSToC";

            public const int LotteryRecordRequest = 5;       // EMRPCMCTS_LotteryRecord_Request
            public const int LotteryPageInfoRequest = 6;     // EMRPCMCTS_LotteryPageInfo_Request
            public const int LotteryRecordResponse = 6;      // EMRPCMCTS_LotteryRecord_Responce
            public const int LotteryPageInfoResponse = 7;    // EMRPCMCTS_LotteryPageInfo_Responce
        }

        /// <summary>usmap 中三条记录结构（字段顺序为 usmap 列出顺序；真实位流布局仍需抓包验证）。</summary>
        public static class RecordStructs
        {
            public const string Monopoly = "MonopolyLotteryRecordData";
            public const string Fork = "ForkLotteryRecordData";
            public const string Gashapon = "GashaponLotteryRecordData";

            /// <summary>DiceNum:int, ItemID:Name, CellClass:int, ItemIds:Array&lt;Name&gt;, PoolID:Name, Time:int64, ModuleID:Name。</summary>
            public static readonly string[] MonopolyFields =
            {
                "DiceNum:IntProperty", "ItemID:NameProperty", "CellClass:IntProperty",
                "ItemIds:ArrayProperty[NameProperty]", "PoolID:NameProperty",
                "Time:Int64Property", "ModuleID:NameProperty",
            };

            /// <summary>ItemID:Name, PoolID:Name, Time:int64。</summary>
            public static readonly string[] ForkFields =
            {
                "ItemID:NameProperty", "PoolID:NameProperty", "Time:Int64Property",
            };

            /// <summary>ItemID:Name, DiceNum:int, GashaponType:int8, Time:int64, LotteryID:Name, bSaveGame:bool。</summary>
            public static readonly string[] GashaponFields =
            {
                "ItemID:NameProperty", "DiceNum:IntProperty", "GashaponType:Int8Property",
                "Time:Int64Property", "LotteryID:NameProperty", "bSaveGame:BoolProperty",
            };
        }
    }
}