using System.Text;
using System.Text.Json;
using TrustNTE.Helpers;
using TrustNTE.Models;
using TrustNTE.Models.Macro;
using TrustNTE.Models.Search;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Gacha.Protocol;
using Xunit;

namespace TrustNTE.FunctionalTests.Models;

/// <summary>抽卡协议常量/校验、任务配置与全局配置的默认值与 JSON 可序列化性、搜索目录完整性。</summary>
public class DataContractTests
{
    // ───────────────────────── GachaProtocolTypes ─────────────────────────

    [Fact]
    public void Gacha_MarkerBytes_MatchDeclaredMarkerStrings()
    {
        Assert.Equal(GachaProtocolTypes.MonopolyMarker, Encoding.ASCII.GetString(GachaProtocolTypes.MonopolyMarkerBytes));
        Assert.Equal(GachaProtocolTypes.ForkMarker, Encoding.ASCII.GetString(GachaProtocolTypes.ForkMarkerBytes));
        Assert.Equal("FMonopolyLotteryRecordData", GachaProtocolTypes.MonopolyMarker);
        Assert.Equal("FForkLotteryRecordData", GachaProtocolTypes.ForkMarker);
    }

    [Fact]
    public void Gacha_ExportContractConstants_AreStable()
    {
        Assert.Equal("nte-gacha-export", GachaProtocolTypes.PublicJsonSchema);
        Assert.Equal("2.1", GachaProtocolTypes.PublicJsonSchemaVersion);
        Assert.Equal(0x03000000u, GachaProtocolTypes.ProtocolConstant);
        Assert.Equal(527u, GachaProtocolTypes.MonopolyBlockKind);
        Assert.Equal(5906u, GachaProtocolTypes.ForkBlockKind);
        Assert.Equal(100u, GachaProtocolTypes.MaxRowsPerBlock);
        Assert.Equal(8, GachaProtocolTypes.ShiftViewByteOffset);
    }

    [Theory]
    [InlineData(0L, true)]
    [InlineData(4_294_967_295L, true)]
    [InlineData(1L, false)]
    [InlineData(-1L, false)]
    [InlineData(4_294_967_296L, false)]
    public void Gacha_RollPointSentinel(long value, bool expected)
    {
        Assert.Equal(expected, GachaProtocolTypes.IsRollPointSentinel(value));
    }

    [Fact]
    public void Gacha_RollLabelFromSentinel()
    {
        Assert.Equal("BPUI_LotteryResult_jidianzengli", GachaProtocolTypes.RollLabelFromSentinel(0));
        Assert.Equal("BPUI_LotteryResult_chenmiandi", GachaProtocolTypes.RollLabelFromSentinel(4_294_967_295));
        Assert.Null(GachaProtocolTypes.RollLabelFromSentinel(123));
    }

    [Theory]
    [InlineData("Lottery_abc_123", true)]
    [InlineData("Lottery_A", true)]
    [InlineData("Lottery_", false)]
    [InlineData("lottery_abc", false)]
    [InlineData("Lottery_a-b", false)]
    [InlineData("Lottery_a b", false)]
    [InlineData("Lottery_中文", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Gacha_LotteryIdValidation(string? id, bool expected)
    {
        Assert.Equal(expected, GachaProtocolTypes.IsValidLotteryId(id!));
    }

    [Theory]
    [InlineData("CardPool_Character", "monopoly_limited")]
    [InlineData("CardPool_NewRole", "monopoly_standard")]
    [InlineData("ForkLottery_2026", "fork_lottery")]
    [InlineData("ForkLottery_", "fork_lottery")]
    [InlineData("OtherPool", null)]
    [InlineData("cardpool_character", null)]
    [InlineData(null, null)]
    public void Gacha_ClassifyPoolKind(string? poolId, string? expected)
    {
        Assert.Equal(expected, GachaProtocolTypes.ClassifyPoolKind(poolId!));
    }

    [Theory]
    [InlineData("monopoly_limited", "monopoly")]
    [InlineData("monopoly_standard", "monopoly")]
    [InlineData("fork_lottery", "fork")]
    [InlineData("unknown", null)]
    [InlineData(null, null)]
    public void Gacha_ExpectedRecordType(string? poolKind, string? expected)
    {
        Assert.Equal(expected, GachaProtocolTypes.ExpectedRecordType(poolKind!));
    }

    [Fact]
    public void GachaBlockParser_EmptyOrGarbagePayload_ReturnsNothingWithoutThrowing()
    {
        var empty = GachaBlockParser.ParsePayloadBlocks(Array.Empty<byte>());
        Assert.Empty(empty.Records);
        Assert.Equal(0, empty.BlockCount);

        var garbage = GachaBlockParser.ParsePayloadBlocks(new byte[] { 1, 2, 3, 4, 5 });
        Assert.Empty(garbage.Records);
        Assert.Equal(0, garbage.BlockCount);
    }

    [Fact]
    public void GachaBlockParser_BareMarkerWithoutEnvelope_YieldsNoRecords()
    {
        var payload = GachaProtocolTypes.MonopolyMarkerBytes.Concat(new byte[] { 0, 0, 0, 0 }).ToArray();
        var result = GachaBlockParser.ParsePayloadBlocks(payload);

        Assert.Empty(result.Records);
        Assert.Equal(0, result.BlockCount);
    }

    // ───────────────────────── 任务配置（17 个） ─────────────────────────

    public static IEnumerable<object[]> TaskConfigTypes()
    {
        var asm = typeof(AutoFishingConfig).Assembly;
        return asm.GetTypes()
            .Where(t => t.Namespace == "TrustNTE.Models.TaskConfigs" && t.IsClass && !t.IsAbstract && t.IsPublic && t.GetConstructor(Type.EmptyTypes) != null)
            .OrderBy(t => t.Name)
            .Select(t => new object[] { t });
    }

    [Fact]
    public void TaskConfigTypes_DiscoveryFindsAllSeventeenConfigs()
    {
        Assert.Equal(17, TaskConfigTypes().Count());
    }

    [Theory]
    [MemberData(nameof(TaskConfigTypes))]
    public void EveryTaskConfig_DefaultConstructsAndJsonRoundTrips(Type type)
    {
        var obj = Activator.CreateInstance(type);
        Assert.NotNull(obj);

        var json = JsonSerializer.Serialize(obj, type);
        Assert.False(string.IsNullOrWhiteSpace(json));

        var back = JsonSerializer.Deserialize(json, type);
        Assert.NotNull(back);
        Assert.Equal(json, JsonSerializer.Serialize(back, type));
    }

    // ───────────────────────── AppConfig 默认值 ─────────────────────────

    [Fact]
    public void AppConfig_DefaultLaunchSettings()
    {
        var c = new AppConfig();

        Assert.Equal(string.Empty, c.GamePath);
        Assert.Equal("① WGC", c.CaptureMode);
        Assert.Equal("50", c.TriggerInterval);
        Assert.True(c.StartGameTogether);
        Assert.True(c.StartCaptureWithEngine);
        Assert.False(c.BackgroundPreload);
        Assert.False(c.PipEnabled);
        Assert.Equal(1, c.PipPosition);
        Assert.Equal(RecordMode.MacroOnly, c.RecordMode);
        Assert.True(c.IsLogEnabled);
        Assert.True(c.EnableLocalApi);
    }

    [Fact]
    public void AppConfig_DefaultAppearanceAndLanguage()
    {
        var c = new AppConfig();

        Assert.Equal("深色", c.AppTheme);
        Assert.Equal("简体中文", c.UiLanguage);
        Assert.Equal("system", c.UiFontId);
        Assert.Equal("简体中文", c.GameLanguage);
        Assert.Equal("通用点击", c.MouseDriveType);
        Assert.Equal("模板", c.AutoLootEngine);
        Assert.Equal("F", c.AutoLootKey);
        Assert.Equal("白名单模式", c.AutoLootListMode);
        Assert.Equal("双线输出", c.AutoStoryLogMode);
        Assert.Equal("第一个", c.AutoDialogueOptionStrategy);
    }

    [Fact]
    public void AppConfig_DefaultCombatAndGuardSettings()
    {
        var c = new AppConfig();

        Assert.False(c.AutoCombatEnabled);
        Assert.True(c.AutoCombatUseUltimate);
        Assert.True(c.AutoCombatTargeting);
        Assert.Equal(0.70, c.AutoCombatConfidence, 6);
        Assert.True(c.YoloUseGpu);
        Assert.True(c.CombatBackgroundMode);
        Assert.Equal(3.0, c.LostCombatSeconds, 6);
        Assert.False(c.IsCombatDebugWindowOpen);
        Assert.True(c.AutoUpdateGame);
        Assert.True(c.AutoReconnectEnabled);
        Assert.True(c.AutoRestartOnCrash);
        Assert.True(c.AutoResumeTask);
        Assert.True(c.IdleGuardEnabled);
        Assert.False(c.TaskSelfRescueRestartGame);
        Assert.True(c.MouseStealGuardEnabled);
        Assert.Equal(3, c.MouseStealPauseThreshold);
    }

    [Fact]
    public void AppConfig_DefaultMaskHotkeyAndColors()
    {
        var c = new AppConfig();

        Assert.Equal(0.1, c.MaskOpacity, 6);
        Assert.Equal(1.0, c.MaskTextOpacity, 6);
        Assert.True(c.MaskLogInfo);
        Assert.False(c.MaskLogWarn);
        Assert.False(c.MaskLogError);
        Assert.False(c.MaskLogDebug);
        Assert.False(c.MaskLogTrace);
        Assert.False(c.MaskLogCapture);
        Assert.Equal(0, c.MaskPosition);
        Assert.False(c.HotkeyHintMaskEnabled);
        Assert.Equal(4, c.HotkeyHintRowCount);
        Assert.Equal(20, c.HotkeyHintScrollSpeed);

        Assert.Equal("#8A8F98", c.LogColorDebug);
        Assert.Equal("#00FFFF", c.LogColorDefault);
        Assert.Equal("#FF5252", c.LogColorError);
        Assert.Equal("#FFA940", c.LogColorGuard);
        Assert.Equal("#7A828E", c.LogColorHighFreq);
        Assert.Equal("#FF00FF", c.LogColorMouse);
        Assert.Equal("#00FF00", c.LogColorKeyboard);
    }

    [Fact]
    public void AppConfig_DefaultDailyAndSubConfigs()
    {
        var c = new AppConfig();

        Assert.Equal(5, c.DailyResetHour);
        Assert.False(c.RiskAccepted);
        Assert.Empty(c.SearchHistory);
        Assert.Empty(c.HotKeySettings);
        Assert.Empty(c.LastClaimByUid);
        Assert.Equal(string.Empty, c.LastMonthlyCardClaimDate);
        Assert.Equal(string.Empty, c.LastDailyActiveClaimDate);

        Assert.NotNull(c.Fishing);
        Assert.NotNull(c.Music);
        Assert.NotNull(c.Paw);
        Assert.NotNull(c.Apartment);
        Assert.NotNull(c.Fountain);
        Assert.NotNull(c.Market);
        Assert.NotNull(c.Gift);
        Assert.NotNull(c.VolleyballHeart);
        Assert.NotNull(c.Hunt);
        Assert.NotNull(c.Pilgrimage);
        Assert.NotNull(c.Combat);
        Assert.NotNull(c.AutoRedeem);
        Assert.NotNull(c.Dungeon);
        Assert.NotNull(c.MapMatch);
        Assert.NotNull(c.PositionCapture);
        Assert.NotNull(c.Heading);
        Assert.NotNull(c.PathPlayer);
        Assert.NotNull(c.FishingCatchBattle);
        Assert.NotNull(c.HotKeyConfig);
        Assert.NotNull(c.DevTools);
        Assert.NotNull(c.Dps);
    }

    [Fact]
    public void AppConfig_Json_RoundTripsAndKeepsNestedConfigs()
    {
        var c = new AppConfig
        {
            GamePath = @"D:\game\launcher.exe",
            UiLanguage = "English",
            DailyResetHour = 4,
            RecordMode = RecordMode.MacroPosition,
            SearchHistory = new List<string> { "map", "search" },
        };
        c.PathPlayer.ArriveRadiusCm = 123;

        var json = JsonSerializer.Serialize(c);
        Assert.Contains("\"RecordMode\":\"MacroPosition\"", json);
        var back = JsonSerializer.Deserialize<AppConfig>(json)!;

        Assert.Equal(@"D:\game\launcher.exe", back.GamePath);
        Assert.Equal("English", back.UiLanguage);
        Assert.Equal(4, back.DailyResetHour);
        Assert.Equal(RecordMode.MacroPosition, back.RecordMode);
        Assert.Equal(new[] { "map", "search" }, back.SearchHistory);
        Assert.Equal(123, back.PathPlayer.ArriveRadiusCm);
        Assert.NotNull(back.Fishing);
        Assert.NotNull(back.HotKeyConfig);
    }

    // ───────────────────────── 搜索目录完整性 ─────────────────────────

    [Fact]
    public void SearchCatalog_EntriesAreCompleteAndUnique()
    {
        var entries = SearchCatalog.Entries;

        Assert.True(entries.Count >= 30, $"条目数偏少: {entries.Count}");
        Assert.Equal(entries.Count, entries.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(entries.Count, entries.Select(e => e.AnchorId).Distinct(StringComparer.Ordinal).Count());

        Assert.All(entries, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Id));
            Assert.Equal(e.Id, e.AnchorId);
            Assert.False(string.IsNullOrWhiteSpace(e.Name));
            Assert.False(string.IsNullOrWhiteSpace(e.Location));
            Assert.NotEmpty(e.Keywords);
            Assert.NotNull(e.PageType);
            Assert.True(typeof(System.Windows.FrameworkElement).IsAssignableFrom(e.PageType), $"{e.Id} 的 PageType 不是 WPF 页面");
        });
    }

    [Fact]
    public void SearchCatalog_ContainsRepresentativeGroups()
    {
        var entries = SearchCatalog.Entries;

        Assert.Contains(entries, e => e.Id == "start.capture" && e.PageType.Name == "StartPage" && e.IconName == "Camera24");
        Assert.Contains(entries, e => e.Id == "task.fishing" && e.PageType.Name == "TaskSettingsPage");
        Assert.Contains(entries, e => e.Id == "dungeon.exp" && e.PageType.Name == "AutoDungeonPage");
        Assert.Contains(entries, e => e.Id == "settings.about" && e.PageType.Name == "SettingsPage");
        Assert.Contains(entries, e => e.Location == "设置");
    }
}