using TrustNTE.Helpers;
using TrustNTE.Models.Dungeon;
using TrustNTE.Models.Dungeon.Routes;
using Xunit;

namespace TrustNTE.FunctionalTests.Models;

/// <summary>副本路线数据（6 条进本路线）：步骤顺序、动作类型、拖拽/滚动标记与默认目标回退。</summary>
public class DungeonRoutesTests
{
    // ───────────────────────── DungeonStep 工厂 ─────────────────────────

    [Fact]
    public void DungeonStep_At_ConvertsCornerCoordinatesToRect()
    {
        var step = DungeonStep.At("G", 100, 200, 160, 230, "日志");

        Assert.Equal(new OpenCvSharp.Rect(100, 200, 60, 30), step.Roi);
        Assert.Equal("G", step.Group);
        Assert.Equal(StepAction.Click, step.Action);
        Assert.Equal(ScrollDirection.None, step.Scroll);
    }

    [Fact]
    public void DungeonStep_BySize_UsesWidthHeightDirectly()
    {
        var step = DungeonStep.BySize("G", 5, 6, 7, 8, "日志", StepAction.Verify);

        Assert.Equal(new OpenCvSharp.Rect(5, 6, 7, 8), step.Roi);
        Assert.Equal(StepAction.Verify, step.Action);
    }

    [Fact]
    public void DungeonStep_WalkTo_And_Interact_CarryActionSpecificFields()
    {
        var walk = DungeonStep.WalkTo(-90844, 131959, "走到副本门口");
        Assert.Equal("Walk", walk.Group);
        Assert.Equal(StepAction.Walk, walk.Action);
        Assert.Equal(-90844, walk.TargetX);
        Assert.Equal(131959, walk.TargetY);
        Assert.Equal(200, walk.ToleranceCm);
        Assert.Equal(new OpenCvSharp.Rect(0, 0, 0, 0), walk.Roi);

        var interact = DungeonStep.Interact(KeyCode.F, "按 F 进入副本");
        Assert.Equal("Interact", interact.Group);
        Assert.Equal(StepAction.Interact, interact.Action);
        Assert.Equal(KeyCode.F, interact.KeyCode);
    }

    [Fact]
    public void DungeonSteps_SharedPrefixAndTeleport_HaveExpectedActions()
    {
        Assert.Equal(StepAction.Verify, DungeonSteps.ExplorationGuide.Action);
        Assert.Equal("Nte_ExplorationGuide", DungeonSteps.ExplorationGuide.Group);
        Assert.Equal(StepAction.Teleport, DungeonSteps.Teleport.Action);
        Assert.Equal(StepAction.Verify, DungeonSteps.PilgrimageVerify.Action);
        Assert.Equal(StepAction.Verify, DungeonSteps.HuntVerify.Action);
    }

    // ───────────────────────── 经验及甲硬币（唯一含走位+交互） ─────────────────────────

    [Fact]
    public void ExperienceRoute_HasFullFlowIncludingWalkAndInteract()
    {
        var route = ExperienceRoute.Build();

        Assert.Equal("经验及甲硬币", route.Name);
        Assert.Equal(route.Tag, route.Name);
        Assert.Equal(9, route.Steps.Count);

        Assert.Equal("Nte_ExplorationGuide", route.Steps[0].Group);
        Assert.Equal(StepAction.Verify, route.Steps[0].Action);
        Assert.Equal("Nte_DungeonList", route.Steps[1].Group);

        Assert.Equal("Nte_ExperienceAndArmorCoin_Page", route.Steps[3].Group);
        Assert.Equal(StepAction.Verify, route.Steps[3].Action);

        var teleport = route.Steps[6];
        Assert.Equal(StepAction.Teleport, teleport.Action);
        Assert.Equal(new OpenCvSharp.Rect(1583, 928, 124, 56), teleport.Roi);

        var walk = route.Steps[7];
        Assert.Equal(StepAction.Walk, walk.Action);
        Assert.Equal(-90844, walk.TargetX);
        Assert.Equal(131959, walk.TargetY);
        Assert.Equal(200, walk.ToleranceCm);

        var interact = route.Steps[8];
        Assert.Equal(StepAction.Interact, interact.Action);
        Assert.Equal(KeyCode.F, interact.KeyCode);
    }

    [Fact]
    public void ExperienceRoute_EveryClickOrVerifyStepHasPositiveRoi()
    {
        var route = ExperienceRoute.Build();
        Assert.All(route.Steps.Where(s => s.Action is StepAction.Click or StepAction.Verify or StepAction.Teleport),
            s => Assert.True(s.Roi.Width > 0 && s.Roi.Height > 0, $"{s.Group} ROI 无效"));
    }

    // ───────────────────────── 三条材料本路线 ─────────────────────────

    public static IEnumerable<object[]> MaterialRoutes => new[]
    {
        new object[] { "弧盘突破材料", "Nte_ArcDiscBreakthroughMaterial", "Nte_ArcDiscBreakthroughMaterial_Page", "Nte_BubbleShadowCannery" },
        new object[] { "异能升级材料", "Nte_EsperUpgradeMaterial", "Nte_EsperUpgradeMaterial_Page", "Nte_HoudiniTrickStage" },
        new object[] { "空幕", "Nte_EmptyCurtain", "Nte_EmptyCurtain_Page", "Nte_RabbitHole" },
    };

    [Theory]
    [MemberData(nameof(MaterialRoutes))]
    public void MaterialRoutes_ShareSevenStepSkeleton(string tag, string entryKey, string pageKey, string stageKey)
    {
        DungeonRoute route = tag switch
        {
            "弧盘突破材料" => ArcPlateRoute.Build(),
            "异能升级材料" => AbilityMaterialRoute.Build(),
            _ => EmptyCurtainRoute.Build(),
        };

        Assert.Equal(tag, route.Name);
        Assert.Equal(tag, route.Tag);
        Assert.Equal(7, route.Steps.Count);
        Assert.Equal("Nte_ExplorationGuide", route.Steps[0].Group);
        Assert.Equal("Nte_DungeonList", route.Steps[1].Group);
        Assert.Equal(entryKey, route.Steps[2].Group);
        Assert.Equal(pageKey, route.Steps[3].Group);
        Assert.Equal(StepAction.Verify, route.Steps[3].Action);
        Assert.Equal("Nte_Go", route.Steps[4].Group);
        Assert.Equal(stageKey, route.Steps[5].Group);
        Assert.Equal("Nte_Teleport", route.Steps[6].Group);
        Assert.Equal(StepAction.Teleport, route.Steps[6].Action);
    }

    // ───────────────────────── 异象追猎 ─────────────────────────

    [Fact]
    public void HuntRoute_Targets_AreExactlySevenBosses()
    {
        Assert.Equal(new[] { "音霸魔王", "无首铁驭", "塞润尼缇", "黑之书", "海囚", "囿巢鸟", "斑蝶" }, HuntRoute.Targets);
    }

    [Fact]
    public void HuntRoute_Build_UnknownTarget_FallsBackToFirstBoss()
    {
        var fallback = HuntRoute.Build("不存在的Boss");
        var first = HuntRoute.Build("音霸魔王");

        Assert.Equal(first.Steps.Select(s => s.Group), fallback.Steps.Select(s => s.Group));
    }

    [Theory]
    [InlineData("音霸魔王", "Nte_Hunt_YinBaMoWang", ScrollDirection.None)]
    [InlineData("无首铁驭", "Nte_Hunt_WuShouTieYu", ScrollDirection.None)]
    [InlineData("塞润尼缇", "Nte_Hunt_SaiRunNiTi", ScrollDirection.None)]
    [InlineData("黑之书", "Nte_Hunt_HeiZhiShu", ScrollDirection.None)]
    [InlineData("海囚", "Nte_Hunt_HaiQiu", ScrollDirection.DragDown)]
    [InlineData("囿巢鸟", "Nte_Hunt_YouChaoNiao", ScrollDirection.DragDown)]
    [InlineData("斑蝶", "Nte_Hunt_BanDie", ScrollDirection.DragDown)]
    public void HuntRoute_Build_PerBossEntryScrollAndSkeleton(string boss, string entryKey, ScrollDirection scroll)
    {
        var route = HuntRoute.Build(boss);

        Assert.Equal("异象追猎", route.Name);
        Assert.Equal(8, route.Steps.Count);
        Assert.Equal("Nte_ExplorationGuide", route.Steps[0].Group);
        Assert.Equal("Nte_DungeonList", route.Steps[1].Group);
        Assert.Equal("Nte_AnomalyHunt", route.Steps[2].Group);
        Assert.Equal("Nte_AnomalyHunt_Page", route.Steps[3].Group);
        Assert.Equal(StepAction.Verify, route.Steps[3].Action);

        Assert.Equal(entryKey, route.Steps[4].Group);
        Assert.Equal(scroll, route.Steps[4].Scroll);
        Assert.Equal(boss, route.Steps[4].LogText);

        Assert.Equal("Nte_Go", route.Steps[5].Group);
        Assert.Equal(entryKey + "_ICO", route.Steps[6].Group);
        Assert.Equal("Nte_Teleport", route.Steps[7].Group);
        Assert.Equal(StepAction.Teleport, route.Steps[7].Action);
    }

    // ───────────────────────── 异象巡礼 ─────────────────────────

    [Fact]
    public void PilgrimageRoute_Targets_AreExactlyFourBosses()
    {
        Assert.Equal(new[] { "墨菲克斯", "永不谢幕的阿拉克涅", "讨债人", "贵腐巢母" }, PilgrimageRoute.Targets);
    }

    [Fact]
    public void PilgrimageRoute_Build_UnknownTarget_FallsBackToFirstBoss()
    {
        var fallback = PilgrimageRoute.Build("不存在的Boss");
        var first = PilgrimageRoute.Build("墨菲克斯");

        Assert.Equal(first.Steps.Select(s => s.Group), fallback.Steps.Select(s => s.Group));
    }

    [Theory]
    [InlineData("墨菲克斯", "Nte_MoFeiKeSi", "Nte_MoFeiKeSi_Ico", ScrollDirection.None)]
    [InlineData("永不谢幕的阿拉克涅", "Nte_NeverEndingArachne", "Nte_NeverEndingArachne_ICO", ScrollDirection.None)]
    [InlineData("讨债人", "Nte_DebtCollector", "Nte_DebtCollector_ICO", ScrollDirection.None)]
    [InlineData("贵腐巢母", "Nte_NobleRotBroodmother", "Nte_NobleRotBroodmother_ICO", ScrollDirection.Down)]
    public void PilgrimageRoute_Build_PerBossEntryScrollAndSkeleton(string boss, string entryKey, string icoKey, ScrollDirection scroll)
    {
        var route = PilgrimageRoute.Build(boss);

        Assert.Equal("异象巡礼", route.Name);
        Assert.Equal(8, route.Steps.Count);
        Assert.Equal("Nte_ExplorationGuide", route.Steps[0].Group);
        Assert.Equal("Nte_DungeonList", route.Steps[1].Group);
        Assert.Equal("Nte_AnomalyPilgrimage", route.Steps[2].Group);
        Assert.Equal("Nte_AnomalyPilgrimage_Page", route.Steps[3].Group);
        Assert.Equal(StepAction.Verify, route.Steps[3].Action);

        Assert.Equal(entryKey, route.Steps[4].Group);
        Assert.Equal(scroll, route.Steps[4].Scroll);
        Assert.Equal(boss, route.Steps[4].LogText);

        Assert.Equal("Nte_Go", route.Steps[5].Group);
        Assert.Equal(icoKey, route.Steps[6].Group);
        Assert.Equal("Nte_Teleport", route.Steps[7].Group);
        Assert.Equal(StepAction.Teleport, route.Steps[7].Action);
    }
}