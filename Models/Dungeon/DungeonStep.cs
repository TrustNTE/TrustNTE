using OpenCvSharp;

namespace TrustNTE.Models.Dungeon
{
    /// <summary>一个进本步骤：图集组名 + 1080P 逻辑 ROI(x,y,w,h) + 日志文案 + 是否点击 + 类型。</summary>
    /// <remarks>
    /// 坐标由用户清单的 (x1,y1,x2,y2) 转成 (x,y,w=x2-x1,h=y2-y1)。
    /// 用户清单里有些 ROI 只写了 4 个坐标没写宽高，统一按 x2-x1 / y2-y1 推算。
    /// Walk / Interact 不用图集：Group 固定，ROI 全 0。
    /// </remarks>
    public sealed record DungeonStep(
        string Group,
        Rect Roi,
        string LogText,
        StepAction Action = StepAction.Click,
        ScrollDirection Scroll = ScrollDirection.None,
        double? TargetX = null,
        double? TargetY = null,
        int? ToleranceCm = null,
        int? KeyCode = null)
    {
        /// <summary>由 (x1,y1,x2,y2) 构造。</summary>
        public static DungeonStep At(string group, int x1, int y1, int x2, int y2, string log,
            StepAction action = StepAction.Click, ScrollDirection scroll = ScrollDirection.None)
            => new(group, new Rect(x1, y1, x2 - x1, y2 - y1), log, action, scroll);

        /// <summary>由 (x,y,w,h) 直接构造，供已知宽高的场合。</summary>
        public static DungeonStep BySize(string group, int x, int y, int w, int h, string log,
            StepAction action = StepAction.Click, ScrollDirection scroll = ScrollDirection.None)
            => new(group, new Rect(x, y, w, h), log, action, scroll);

        /// <summary>
        /// 走位步：按坐标闭环走到大地图上的某个点（本游戏的副本就搭在大地图里，传送只到附近）。
        /// 坐标单位厘米，与 PositionSample 同源；toleranceCm 是到达半径。
        /// </summary>
        public static DungeonStep WalkTo(double x, double y, string log, int toleranceCm = 200)
            => new("Walk", new Rect(0, 0, 0, 0), log, StepAction.Walk, ScrollDirection.None, x, y, toleranceCm);

        /// <summary>交互步：按一个键（默认 F）进副本，随后确认真的进本了。</summary>
        public static DungeonStep Interact(int vk, string log)
            => new("Interact", new Rect(0, 0, 0, 0), log, StepAction.Interact, ScrollDirection.None, null, null, null, vk);
    }

    public enum StepAction
    {
        Click,        // 点击模板中心
        Verify,       // 只校验"找到了 XX 页面"，不点击（认证页/探索指南）
        Teleport,     // 点击模板中心并记为传送动作
        Walk,         // 按坐标闭环走到目标点（大地图）
        Interact,     // 按交互键进副本（F）
    }

    /// <summary>列表挪动方式。Down=滚轮向下；DragDown=按住左键把列表往上拖（部分列表不吃滚轮、只认拖拽）。</summary>
    public enum ScrollDirection
    {
        None,
        Down,      // 滚轮向下滚列表（贵腐巢母所在列表吃滚轮）
        DragDown,  // 按住左键从下往上拖列表（异象追猎里海囚/囿巢鸟/斑蝶所在列表只认拖拽）
    }

    /// <summary>一条进本路线：副本名 + 有序步骤表。</summary>
    public sealed record DungeonRoute(string Name, string Tag, IReadOnlyList<DungeonStep> Steps);
}
