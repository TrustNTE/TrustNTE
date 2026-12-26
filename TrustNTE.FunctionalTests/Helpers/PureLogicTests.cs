using Moq;
using TrustNTE.Helpers;
using TrustNTE.Helpers.Utils;
using TrustNTE.Models;
using TrustNTE.Services.Interfaces;
using Xunit;

namespace TrustNTE.FunctionalTests.Helpers;

/// <summary>通用工具类纯函数：ChangeDetector / PickupListEvaluator / RoiBox / 输入枚举 / 日志标签 / 抓包日志格式。</summary>
public class PureLogicTests
{
    // ───────────────────────── ChangeDetector ─────────────────────────

    [Fact]
    public void ChangeDetector_FirstValue_IsAlwaysChanged()
    {
        var d = new ChangeDetector<int>();
        Assert.True(d.IsChanged(0));   // 首次即使等于 default 也必须算变化
        Assert.False(d.IsChanged(0));
    }

    [Fact]
    public void ChangeDetector_ReportsChangeOnlyWhenValueDiffers()
    {
        var d = new ChangeDetector<string>();
        Assert.True(d.IsChanged("A"));
        Assert.False(d.IsChanged("A"));
        Assert.True(d.IsChanged("B"));
        Assert.False(d.IsChanged("B"));
        Assert.True(d.IsChanged("A"));
    }

    [Fact]
    public void ChangeDetector_StoresLatestValueEveryCall()
    {
        var d = new ChangeDetector<int?>();
        Assert.True(d.IsChanged(null));
        Assert.False(d.IsChanged(null));
        Assert.True(d.IsChanged(5));
        Assert.False(d.IsChanged(5));
    }

    // ───────────────────────── PickupListEvaluator ─────────────────────────

    [Theory]
    [InlineData("ＡＢＣ１２３", "abc123")]          // 全角 ASCII → 半角 + 小写
    [InlineData("  灵 芝草  ", "灵 芝草")]         // 首尾裁剪，中间全角空格转半角
    [InlineData("", "")]
    public void PickupList_Normalize(string input, string expected)
    {
        Assert.Equal(expected, PickupListEvaluator.Normalize(input));
    }

    [Fact]
    public void PickupList_Normalize_NullBecomesEmpty()
    {
        Assert.Equal(string.Empty, PickupListEvaluator.Normalize(null!));
    }

    [Fact]
    public void PickupList_ParseLines_SplitsOnAllSeparators_DedupsAndNormalizes()
    {
        var lines = PickupListEvaluator.ParseLines("灵芝， 矿石\r\n木材, 矿石、\n  ， ");

        Assert.Equal(new[] { "灵芝", "矿石", "木材" }, lines);
    }

    [Fact]
    public void PickupList_ParseLines_NullIsEmpty()
    {
        Assert.Empty(PickupListEvaluator.ParseLines(null));
    }

    [Fact]
    public void PickupList_Whitelist_RequiresAnyConfiguredKeyword()
    {
        var white = new[] { "灵芝", "矿石" };

        Assert.True(PickupListEvaluator.ShouldPick("蓝色矿石 ×2", false, white, Array.Empty<string>()));
        Assert.False(PickupListEvaluator.ShouldPick("木材 ×1", false, white, Array.Empty<string>()));
    }

    [Fact]
    public void PickupList_Whitelist_EmptyListRejectsEverything()
    {
        Assert.False(PickupListEvaluator.ShouldPick("任何文本", false, Array.Empty<string>(), Array.Empty<string>()));
    }

    [Fact]
    public void PickupList_Whitelist_IsCaseAndWidthInsensitive()
    {
        Assert.True(PickupListEvaluator.ShouldPick("abc 灵芝草", false, new[] { "ABC" }, Array.Empty<string>()));
        Assert.True(PickupListEvaluator.ShouldPick("abc", false, new[] { "ＡＢＣ" }, Array.Empty<string>()));
    }

    [Fact]
    public void PickupList_Blacklist_RejectsMatchesAndAcceptsOthers()
    {
        var black = new[] { "垃圾", "废料" };

        Assert.False(PickupListEvaluator.ShouldPick("废料 ×3", true, Array.Empty<string>(), black));
        Assert.True(PickupListEvaluator.ShouldPick("灵石 ×1", true, Array.Empty<string>(), black));
    }

    [Fact]
    public void PickupList_ShouldPick_EmptyOcrTextIsAlwaysFalse()
    {
        Assert.False(PickupListEvaluator.ShouldPick("   ", false, new[] { "a" }, Array.Empty<string>()));
        Assert.False(PickupListEvaluator.ShouldPick("", true, Array.Empty<string>(), new[] { "a" }));
    }

    [Fact]
    public void PickupList_ShouldPick_NullListsTolerated()
    {
        Assert.False(PickupListEvaluator.ShouldPick("abc", false, null, null));
        Assert.True(PickupListEvaluator.ShouldPick("abc", true, null, null));
    }

    // ───────────────────────── RoiBox ─────────────────────────

    [Fact]
    public void RoiBox_Parse_ValidString()
    {
        var box = RoiBox.Parse("10, 20, 110, 70");

        Assert.Equal((10, 20, 110, 70), (box.X1, box.Y1, box.X2, box.Y2));
        Assert.Equal(100, box.Width);
        Assert.Equal(50, box.Height);
        Assert.Equal(new OpenCvSharp.Rect(10, 20, 100, 50), box.ToCvRect());
    }

    [Fact]
    public void RoiBox_Parse_ReversedPointsAreNormalized()
    {
        var box = RoiBox.Parse("300,200,100,50");

        Assert.Equal((100, 50, 300, 200), (box.Left, box.Top, box.X2, box.Y2));
        Assert.Equal(200, box.Width);
        Assert.Equal(150, box.Height);
    }

    [Fact]
    public void RoiBox_Parse_InvalidFallsBackToDefault()
    {
        var box = RoiBox.Parse("not,a,roi");

        Assert.Equal((605, 61, 1322, 88), (box.Left, box.Top, box.X2, box.Y2));
    }

    [Fact]
    public void RoiBox_Parse_InvalidUsesCustomFallback()
    {
        var box = RoiBox.Parse("1,2,3", "0,0,10,20");

        Assert.Equal(new OpenCvSharp.Rect(0, 0, 10, 20), box.ToCvRect());
    }

    // ───────────────────────── 输入驱动枚举 ─────────────────────────

    [Theory]
    [InlineData("物理点击", InputDriveType.Physical)]
    [InlineData("后台点击", InputDriveType.Background)]
    [InlineData("通用点击", InputDriveType.Trick)]
    [InlineData(" 后台点击 ", InputDriveType.Background)]
    [InlineData("未知", InputDriveType.Trick)]
    [InlineData("", InputDriveType.Trick)]
    [InlineData(null, InputDriveType.Trick)]
    public void InputDriveType_Parse(string? raw, InputDriveType expected)
    {
        Assert.Equal(expected, InputDriveTypeExtensions.Parse(raw));
    }

    [Theory]
    [InlineData(InputDriveType.Physical, "物理点击")]
    [InlineData(InputDriveType.Background, "后台点击")]
    [InlineData(InputDriveType.Trick, "通用点击")]
    public void InputDriveType_ToConfigString_RoundTrips(InputDriveType drive, string text)
    {
        Assert.Equal(text, drive.ToConfigString());
        Assert.Equal(drive, InputDriveTypeExtensions.Parse(text));
    }

    // ───────────────────────── 键码与输入日志标签 ─────────────────────────

    [Theory]
    [InlineData(KeyCode.Esc, "ESC")]
    [InlineData(KeyCode.Space, "Space")]
    [InlineData(KeyCode.Enter, "Enter")]
    [InlineData(KeyCode.Tab, "Tab")]
    [InlineData(KeyCode.Backspace, "Backspace")]
    [InlineData(KeyCode.F, "F")]
    [InlineData(KeyCode.Q, "Q")]
    [InlineData(KeyCode.D0, "0")]
    [InlineData(KeyCode.D9, "9")]
    [InlineData(KeyCode.F1, "0x70")]
    [InlineData(0x7B, "0x7B")]
    public void InputLogTag_KeyCodeName(int vk, string expected)
    {
        Assert.Equal(expected, InputLogTagExtensions.KeyCodeName(vk));
    }

    [Fact]
    public void InputLogTag_ClickTag_UsesDriveDisplayName()
    {
        var router = new Mock<IInputRouter>();
        router.SetupGet(r => r.CurrentDrive).Returns(InputDriveType.Background);

        Assert.Equal("→ 左键点击 (960,540) [后台点击]", router.Object.ClickTag(960, 540, "左键点击"));
        Assert.Equal("→ 点击 (10,20) [后台点击]", router.Object.ClickTag(10, 20));
        Assert.Equal("→ 按下 F 键 [后台点击]", router.Object.KeyTag(KeyCode.F));
    }

    [Fact]
    public void KeyCode_ConstantsMatchWin32VirtualKeys()
    {
        Assert.Equal(0x41, KeyCode.A);
        Assert.Equal(0x5A, KeyCode.Z);
        Assert.Equal(0x46, KeyCode.F);
        Assert.Equal(0x20, KeyCode.Space);
        Assert.Equal(0x1B, KeyCode.Esc);
        Assert.Equal(0x70, KeyCode.F1);
        Assert.Equal(0x7B, KeyCode.F12);
        Assert.Equal(0x26, KeyCode.Up);
        Assert.Equal(0xA0, KeyCode.LShift);
    }

    [Fact]
    public void QwertyKeyMapper_A_ScanCodeAndLParamBits()
    {
        Assert.Equal(0x1Eu, QwertyKeyMapper.GetScanCode(KeyCode.A));

        var down = QwertyKeyMapper.BuildKeyLParam(KeyCode.A, isKeyUp: false);
        var up = QwertyKeyMapper.BuildKeyLParam(KeyCode.A, isKeyUp: true);

        long downBits = down.ToInt64();
        long upBits = up.ToInt64();
        Assert.Equal(1L, downBits & 1L);                        // 重复计数位恒 1
        Assert.Equal((long)(0x1E << 16), downBits & 0x00FF0000); // scan code 写入 16..23 位
        Assert.Equal(0L, downBits & 0x01000000L);               // 字母键无扩展位
        Assert.Equal(0xC0000000L, upBits & 0xC0000000L);        // 抬起：前一状态 + 转换状态
    }

    [Fact]
    public void QwertyKeyMapper_ArrowKeys_SetExtendedBit()
    {
        foreach (var vk in new[] { KeyCode.Left, KeyCode.Up, KeyCode.Right, KeyCode.Down, KeyCode.Home, KeyCode.End, KeyCode.PageUp, KeyCode.PageDown })
        {
            long bits = QwertyKeyMapper.BuildKeyLParam(vk, isKeyUp: false).ToInt64();
            Assert.NotEqual(0L, bits & 0x01000000L);
        }
    }

    // ───────────────────────── PacketTrace ─────────────────────────

    [Fact]
    public void PacketTrace_RxTxAndHex_ForwardFormattedLinesToLogTrace()
    {
        var log = new Mock<ILogService>();
        var lines = new List<string>();
        log.Setup(l => l.LogTrace(It.IsAny<string>())).Callback<string>(s => lines.Add(s));

        PacketTrace.Rx(log.Object, "POS", 100, "p=13");
        PacketTrace.RxFolded(log.Object, "DPS", 5, 2048, "汇总");
        PacketTrace.Tx(log.Object, "REQ", 42, "x");
        PacketTrace.Hex(log.Object, "raw", new byte[] { 0x00, 0x0A, 0xAB, 0xFF, 0x10, 0x20, 0x30 }, maxBytes: 4);

        Assert.Equal(4, lines.Count);
        Assert.StartsWith("[抓包] RX #", lines[0]);
        Assert.Contains("POS len=100 p=13", lines[0]);
        Assert.Contains("×5包 2048B 汇总", lines[1]);
        Assert.StartsWith("[抓包] TX #", lines[2]);
        Assert.Contains("REQ len=42 x", lines[2]);
        Assert.Equal("[抓包] HEX raw (7B) 00 0A AB FF …", lines[3]);
    }

    [Fact]
    public void PacketTrace_Hex_NoEllipsisWhenFullyDumped()
    {
        var log = new Mock<ILogService>();
        string? captured = null;
        log.Setup(l => l.LogTrace(It.IsAny<string>())).Callback<string>(s => captured = s);

        PacketTrace.Hex(log.Object, "t", new byte[] { 0x01, 0x02 });

        Assert.Equal("[抓包] HEX t (2B) 01 02", captured);
    }
}