using TrustNTE.Helpers;
using TrustNTE.Models.Dungeon;

namespace TrustNTE.Models.Dungeon.Routes
{
    /// <summary>经验及甲硬币进本路线（唯一一条，关卡选择暂缓）。</summary>
    public static class ExperienceRoute
    {
        public const string Tag = "经验及甲硬币";

        public static DungeonRoute Build() => new(Tag, Tag,
        [
            DungeonSteps.ExplorationGuide,
            DungeonSteps.DungeonList,
            DungeonStep.At("Nte_ExperienceAndArmorCoin", 226, 134, 351, 198, "经验及甲硬币"),
            DungeonStep.At("Nte_ExperienceAndArmorCoin_Page", 334, 780, 476, 865, "经验及甲硬币页面", StepAction.Verify),
            DungeonSteps.GoCommon,
            DungeonStep.At("Nte_HoudiniMagicStage", 1539, 57, 1797, 138, "胡迪尼的魔术舞台"),
            DungeonSteps.Teleport,
            // 传送只到附近，最后一段在大地图走过去再按 F 进本。
            // 坐标来自 2026-12-13 录制：落地 (-91210,132034) 野外 → 门口 (-90844,131959) 桥间地，直线 3.7m。
            DungeonStep.WalkTo(-90844, 131959, "走到副本门口", 200),
            DungeonStep.Interact(KeyCode.F, "按 F 进入副本"),
        ]);
    }
}
