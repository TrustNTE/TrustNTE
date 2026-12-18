using TrustNTE.Models.Dungeon;
using TrustNTE.Models.Dungeon.Routes;

namespace TrustNTE.Services.Dungeon
{
    /// <summary>异能升级材料进本流程（薄壳）。</summary>
    public sealed class AbilityMaterialDungeonFlow : DungeonFlowBase
    {
        public AbilityMaterialDungeonFlow(DungeonFlowEngine engine) : base(engine) { }
        protected override DungeonRoute BuildRoute() => AbilityMaterialRoute.Build();
    }
}
