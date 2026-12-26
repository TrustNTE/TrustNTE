using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using Moq;
using TrustNTE.Helpers;
using TrustNTE.Helpers.Utils;
using TrustNTE.Models;
using TrustNTE.Services.Dps;
using TrustNTE.Services.Dps.LocalV2;
using Wpf.Ui.Controls;
using Xunit;

namespace TrustNTE.FunctionalTests.Helpers;

/// <summary>日志调色板、国际化与数据目录（角色名册 / 头像 / 属性图标）测试。</summary>
public class PresentationAndLocalizationTests
{
    private static string HexOf(Brush brush) => ((SolidColorBrush)brush).Color.ToString();

    // ───────────────────────── LogPalette ─────────────────────────

    [Theory]
    [InlineData("", "#FF00FFFF")]
    [InlineData("[ERROR] boom", "#FFFF5252")]
    [InlineData("[WARN] careful", "#FFFFA940")]
    [InlineData("[DEBUG] 错误 失败", "#FF8A8F98")]          // 标签优先于“错误/失败”关键词
    [InlineData("[TRACE] 抓包失败", "#FFFFD166")]
    [InlineData("[CAPTURE] 截图超时 卡死", "#FF4FC3F7")]
    [InlineData("普通失败日志", "#FFFF5252")]
    [InlineData("[守护] 守护触发", "#FFFFA940")]
    [InlineData("[钓鱼] 抛竿", "#FF00FFFF")]
    [InlineData("心跳 123", "#FF7A828E")]
    [InlineData("左键点击", "#FFFF00FF")]
    [InlineData("按下 F 键", "#FF00FF00")]
    [InlineData("普通信息", "#FF00FFFF")]
    public void LogPalette_Pick_FollowsPriorityRules(string line, string expectedArgb)
    {
        try
        {
            LogPalette.ResetToDefault(new AppConfig());
            Assert.Equal(expectedArgb, HexOf(LogPalette.Pick(line)));
        }
        finally
        {
            LogPalette.ResetToDefault(new AppConfig());
        }
    }

    [Fact]
    public void LogPalette_UpdateFromConfig_AppliesCustomColors()
    {
        var cfg = new AppConfig
        {
            LogColorError = "#112233",
            LogColorGuard = "#223344",
            LogColorMouse = "#334455",
            LogColorKeyboard = "#445566",
            LogColorHighFreq = "#556677",
            LogColorDefault = "#667788",
            LogColorDebug = "#778899",
        };
        try
        {
            LogPalette.UpdateFromConfig(cfg);
            Assert.Equal("#FF112233", HexOf(LogPalette.Pick("[ERROR] x")));
            Assert.Equal("#FF223344", HexOf(LogPalette.Pick("[WARN] x")));
            Assert.Equal("#FF778899", HexOf(LogPalette.Pick("[DEBUG] x")));
            Assert.Equal("#FF667788", HexOf(LogPalette.Pick("普通信息")));
            Assert.Equal("#FF334455", HexOf(LogPalette.Pick("点击")));
            Assert.Equal("#FF445566", HexOf(LogPalette.Pick("按键 [F]")));
            Assert.Equal("#FF556677", HexOf(LogPalette.Pick("心跳")));
        }
        finally
        {
            LogPalette.ResetToDefault(cfg);
        }
    }

    [Fact]
    public void LogPalette_ResetToDefault_RestoresAllColorFieldsOnConfig()
    {
        var cfg = new AppConfig
        {
            LogColorError = "#000000", LogColorGuard = "#000000", LogColorMouse = "#000000",
            LogColorKeyboard = "#000000", LogColorHighFreq = "#000000", LogColorDefault = "#000000",
            LogColorDebug = "#000000",
        };

        LogPalette.ResetToDefault(cfg);

        Assert.Equal("#FF5252", cfg.LogColorError);
        Assert.Equal("#FFA940", cfg.LogColorGuard);
        Assert.Equal("#FF00FF", cfg.LogColorMouse);
        Assert.Equal("#00FF00", cfg.LogColorKeyboard);
        Assert.Equal("#7A828E", cfg.LogColorHighFreq);
        Assert.Equal("#00FFFF", cfg.LogColorDefault);
        Assert.Equal("#8A8F98", cfg.LogColorDebug);
    }

    // ───────────────────────── SymbolNameConverter ─────────────────────────

    [Fact]
    public void SymbolNameConverter_ValidName_ReturnsEnumValue()
    {
        var conv = new SymbolNameConverter();
        Assert.Equal(SymbolRegular.Search24, conv.Convert("Search24", typeof(SymbolRegular), null!, CultureInfo.InvariantCulture));
        Assert.Equal(SymbolRegular.Camera24, conv.Convert("Camera24", typeof(SymbolRegular), null!, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("NotARealSymbolName")]
    [InlineData("")]
    [InlineData(null)]
    public void SymbolNameConverter_InvalidOrMissingName_FallsBackToSearch(string? name)
    {
        var conv = new SymbolNameConverter();
        Assert.Equal(SymbolRegular.Search24, conv.Convert(name!, typeof(SymbolRegular), null!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void SymbolNameConverter_NonStringAndConvertBack()
    {
        var conv = new SymbolNameConverter();
        Assert.Equal(SymbolRegular.Search24, conv.Convert(123, typeof(SymbolRegular), null!, CultureInfo.InvariantCulture));
        Assert.Same(Binding.DoNothing, conv.ConvertBack(SymbolRegular.Camera24, typeof(string), null!, CultureInfo.InvariantCulture));
    }

    // ───────────────────────── TranslationService / TransConverter ─────────────────────────

    [Fact]
    public void Translation_DefaultChinese_ReturnsKeyItself()
    {
        TranslationService.Instance.LoadLanguage("简体中文");

        Assert.Equal("设置", TranslationService.Instance["设置"]);
        Assert.Equal("任意不存在的键", TranslationService.Instance["任意不存在的键"]);
        Assert.Equal(string.Empty, TranslationService.Instance[""]);
        Assert.Equal("  ", TranslationService.Instance["  "]);
    }

    [Fact]
    public void Translation_English_LoadsDictionaryAndRaisesRefresh()
    {
        var changed = new List<string?>();
        void Handler(object? _, PropertyChangedEventArgs e) => changed.Add(e.PropertyName);
        TranslationService.Instance.PropertyChanged += Handler;
        try
        {
            TranslationService.Instance.LoadLanguage("English");

            Assert.Equal("Settings", TranslationService.Instance["设置"]);
            Assert.Equal("Map Tracker", TranslationService.Instance["地图追踪"]);
            Assert.Equal("Recording Tracking", TranslationService.Instance["录制追踪"]);
            Assert.Equal("未收录的键", TranslationService.Instance["未收录的键"]);
            Assert.Contains(nameof(TranslationService.RefreshTrigger), changed);
        }
        finally
        {
            TranslationService.Instance.PropertyChanged -= Handler;
            TranslationService.Instance.LoadLanguage("简体中文");
        }
    }

    [Fact]
    public void Translation_UnknownLanguage_FallsBackToEnglishDictionary()
    {
        try
        {
            TranslationService.Instance.LoadLanguage("Klingon");
            Assert.Equal("Settings", TranslationService.Instance["设置"]);
        }
        finally
        {
            TranslationService.Instance.LoadLanguage("简体中文");
        }
    }

    [Fact]
    public void TransConverter_UsesParameterAsKey_OrValueWhenString()
    {
        var conv = new TransConverter();
        Assert.Equal("设置", conv.Convert("忽略", typeof(string), "设置", CultureInfo.InvariantCulture));
        Assert.Equal("设置", conv.Convert("设置", typeof(string), null!, CultureInfo.InvariantCulture));
        Assert.Equal(42, conv.Convert(42, typeof(string), null!, CultureInfo.InvariantCulture));
        Assert.Throws<NotImplementedException>(() => conv.ConvertBack("x", typeof(string), null!, CultureInfo.InvariantCulture));
    }

    // ───────────────────────── 数据目录 ─────────────────────────

    [Fact]
    public void CharacterCatalog_LoadsRosterFromAssets()
    {
        Assert.NotEmpty(CharacterCatalog.All);
        Assert.All(CharacterCatalog.All, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Name));
            Assert.NotEmpty(c.Rarities);
            Assert.False(string.IsNullOrWhiteSpace(c.Element));
        });
    }

    [Fact]
    public void CharacterCatalog_Filter_AllWildcardReturnsEverything()
    {
        Assert.Equal(CharacterCatalog.All.Count(), CharacterCatalog.Filter("全部", "全部").Count());
    }

    [Fact]
    public void CharacterCatalog_Filter_ByRarity()
    {
        var result = CharacterCatalog.Filter("限定S", "全部").ToList();
        Assert.NotEmpty(result);
        Assert.All(result, c => Assert.Contains("限定S", c.Rarities));
        Assert.Empty(CharacterCatalog.Filter("不存在的稀有度", "全部"));
    }

    [Fact]
    public void CharacterCatalog_Filter_ByElement_ZeroAttributeIsWildcard()
    {
        var light = CharacterCatalog.Filter("全部", "光").ToList();
        var zero = CharacterCatalog.Filter("全部", "全").ToList();

        Assert.NotEmpty(light);
        Assert.All(light, c => Assert.True(c.Element == "光" || c.Element == "全"));
        Assert.All(zero, c => Assert.Equal("全", c.Element));
    }

    [Fact]
    public void CharacterCatalog_Filter_BothDimensionsCombineWithAnd()
    {
        var result = CharacterCatalog.Filter("常驻S", "暗").ToList();
        Assert.All(result, c =>
        {
            Assert.Contains("常驻S", c.Rarities);
            Assert.True(c.Element == "暗" || c.Element == "全");
        });
    }

    [Theory]
    [InlineData("光", "Cosmos.png")]
    [InlineData("暗", "Chaos.png")]
    [InlineData("魂", "Psyche.png")]
    [InlineData("相", "Lakshana.png")]
    [InlineData("灵", "Anima.png")]
    [InlineData("咒", "Incantation.png")]
    [InlineData(" 光 ", "Cosmos.png")]
    public void DpsAttributeIconCatalog_KnownAttributesResolveToExistingFile(string attr, string file)
    {
        var path = DpsAttributeIconCatalog.Resolve(attr);
        Assert.NotNull(path);
        Assert.Equal(file, Path.GetFileName(path));
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("雷")]
    public void DpsAttributeIconCatalog_UnknownReturnsNull(string? attr)
    {
        Assert.Null(DpsAttributeIconCatalog.Resolve(attr));
    }

    [Fact]
    public void DpsAvatarCatalog_UnknownCharIdReturnsNullWithoutThrowing()
    {
        Assert.Null(DpsAvatarCatalog.Resolve(uint.MaxValue));
    }

    [Fact]
    public void DpsCharacterTable_LoadsKnownCharacterAndMissingReturnsNull()
    {
        Assert.True(DpsCharacterTable.Count > 0);
        Assert.False(string.IsNullOrWhiteSpace(DpsCharacterTable.GetName(1003)));
        Assert.False(string.IsNullOrWhiteSpace(DpsCharacterTable.GetAttribute(1003)));
        Assert.Null(DpsCharacterTable.GetName(0));
        Assert.Null(DpsCharacterTable.GetAttribute(uint.MaxValue));
    }

    [Fact]
    public void DpsSkillTable_UnknownEffectIndex_UsesStableFallbackDisplayName()
    {
        Assert.Null(DpsSkillTable.GetName(uint.MaxValue));
        Assert.Equal($"技能 {uint.MaxValue}", DpsSkillTable.GetDisplayName(uint.MaxValue));
    }
}