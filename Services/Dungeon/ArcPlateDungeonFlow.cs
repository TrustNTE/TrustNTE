using TrustNTE.Models.Dungeon;
using TrustNTE.Models.Dungeon.Routes;

namespace TrustNTE.Services.Dungeon
{
    /// <summary>弧盘突破材料进本流程（薄壳）。</summary>
    public sealed class ArcPlateDungeonFlow : DungeonFlowBase
    {
        public ArcPlateDungeonFlow(DungeonFlowEngine engine) : base(engine) { }
        protected override DungeonRoute BuildRoute() => ArcPlateRoute.Build();
    }
}
