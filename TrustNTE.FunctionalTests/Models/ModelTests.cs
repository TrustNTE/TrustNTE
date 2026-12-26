using System.Text.Json;
using System.Windows.Input;
using TrustNTE.Models;
using TrustNTE.Models.Macro;
using TrustNTE.Models.Pathing;
using TrustNTE.Models.Position;
using Xunit;

namespace TrustNTE.FunctionalTests.Models;

/// <summary>数据模型：快捷键解析、宏文件结构、定位快照、路线与配置默认值。</summary>
public class ModelTests
{
    // ───────────────────────── HotKey ─────────────────────────

    [Fact]
    public void HotKey_None_IsEmptyAndFormatsAsPlaceholder()
    {
        var none = HotKey.None;

        Assert.True(none.IsEmpty);
        Assert.Equal("< None >", none.ToString());
        Assert.Equal(Key.None, none.Key);
        Assert.Equal(ModifierKeys.None, none.Modifiers);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("< None >")]
    [InlineData(null)]
    public void HotKey_Parse_EmptyOrPlaceholder_ReturnsNone(string? text)
    {
        Assert.Equal(HotKey.None, HotKey.Parse(text!));
    }

    [Fact]
    public void HotKey_Parse_TokensWithSpacesAndCase()
    {
        var hk = HotKey.Parse(" Ctrl + Shift + a ");

        Assert.Equal(Key.A, hk.Key);
        Assert.Equal(ModifierKeys.Control | ModifierKeys.Shift, hk.Modifiers);
        Assert.Equal("Ctrl+Shift+A", hk.ToString());
    }

    [Theory]
    [InlineData("Ctrl+Alt+F1", "Ctrl+Alt+F1")]
    [InlineData("Alt+Ctrl+F1", "Ctrl+Alt+F1")]          // 修饰键输出顺序固定 Ctrl→Alt→Shift→Win
    [InlineData("Win+Shift+Q", "Shift+Win+Q")]
    [InlineData("F5", "F5")]
    public void HotKey_ToString_RoundTripsCanonicalOrder(string input, string expected)
    {
        var hk = HotKey.Parse(input);
        Assert.Equal(expected, hk.ToString());
        Assert.Equal(hk, HotKey.Parse(hk.ToString()));
    }

    [Fact]
    public void HotKey_UnknownToken_Ignored()
    {
        var hk = HotKey.Parse("Ctrl+NotAKey+Q");

        Assert.Equal(Key.Q, hk.Key);
        Assert.Equal(ModifierKeys.Control, hk.Modifiers);
    }

    [Fact]
    public void HotKey_EqualityAndHashCode()
    {
        var a = new HotKey { Key = Key.F1, Modifiers = ModifierKeys.Alt };
        var b = HotKey.Parse("Alt+F1");
        var c = new HotKey { Key = Key.F2, Modifiers = ModifierKeys.Alt };

        Assert.True(a.Equals(b));
        Assert.True(a.Equals((object)b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(a.Equals(c));
        Assert.False(a.Equals("Alt+F1"));
    }

    // ───────────────────────── 定位快照 / 轨迹点 ─────────────────────────

    [Fact]
    public void PositionSnapshot_FromNull_ReturnsNull()
    {
        Assert.Null(PositionSnapshot.From(null));
    }

    [Fact]
    public void PositionSnapshot_FromSample_CopiesAllFields()
    {
        var ts = new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);
        var sample = new PositionSample(1, 2, 3, 4, 5, 1920, "main", ts, "bank");

        var snap = PositionSnapshot.From(sample);

        Assert.NotNull(snap);
        Assert.Equal((1, 2, 3, 4, 5), (snap!.X, snap.Y, snap.Z, snap.MapPx, snap.MapPy));
        Assert.Equal("main", snap.AreaName);
        Assert.Equal(ts, snap.Timestamp);
    }

    [Fact]
    public void PositionSnapshot_Distance2D_IgnoresZ_AndHandlesNull()
    {
        var a = new PositionSnapshot { X = 0, Y = 0, Z = 1 };
        var b = new PositionSnapshot { X = 3, Y = 4, Z = 999 };

        Assert.Equal(5, a.Distance2DTo(b), 6);
        Assert.Equal(5, b.Distance2DTo(a), 6);
        Assert.True(double.IsNaN(a.Distance2DTo(null)));
    }

    [Fact]
    public void PositionTrackPoint_Defaults_NoHeadingAndEmptyPosition()
    {
        var p = new PositionTrackPoint();

        Assert.NotNull(p.Position);
        Assert.Null(p.HeadingDeg);
        Assert.Null(p.HeadingConf);
        Assert.Null(p.HeadingAgeMs);
        Assert.Equal(0, p.TimeMs);
    }

    // ───────────────────────── 宏模型与 JSON ─────────────────────────

    [Fact]
    public void MacroFile_Defaults_AreV1WithEmptyCollections()
    {
        var f = new MacroFile();

        Assert.Equal(1, f.SchemaVersion);
        Assert.NotNull(f.Info);
        Assert.Empty(f.MacroEvents);
        Assert.Empty(f.PositionTrack);
    }

    [Fact]
    public void MacroInfo_Defaults_GateOffAndMacroOnly()
    {
        var info = new MacroInfo();

        Assert.Equal(PositionGateMode.Off, info.PositionGate);
        Assert.Equal(300, info.PositionGateRadiusCm);
        Assert.Equal(20, info.PositionGateCheckEvery);
        Assert.Equal(RecordMode.MacroOnly, info.RecordMode);
        Assert.Equal(0, info.PositionSampleCount);
    }

    [Fact]
    public void MacroFile_Json_RoundTripsWithEnumsAsStringsAndOmitsNullPosition()
    {
        var macro = new MacroFile
        {
            Info = new MacroInfo { Width = 1920, Height = 1080, PositionGate = PositionGateMode.Continuous, RecordMode = RecordMode.MacroPosition },
            MacroEvents = new List<MacroEvent>
            {
                new() { Type = MacroEventType.KeyDown, Time = 100, KeyCode = 70 },
                new() { Type = MacroEventType.MouseDown, Time = 200, MouseX = 10, MouseY = 20, MouseButton = "Left",
                        Position = new PositionSnapshot { X = 5, Y = 6 } },
            },
            PositionTrack = new List<PositionTrackPoint>
            {
                new() { TimeMs = 0, HeadingDeg = 90.5, HeadingConf = 0.9, HeadingAgeMs = 120, Position = new PositionSnapshot { X = 1, Y = 2 } }
            },
        };

        var json = JsonSerializer.Serialize(macro);
        Assert.Contains("\"PositionGate\":\"Continuous\"", json);
        Assert.Contains("\"RecordMode\":\"MacroPosition\"", json);
        Assert.Contains("\"Type\":\"KeyDown\"", json);
        Assert.DoesNotContain("\"Position\":null", json);

        var back = JsonSerializer.Deserialize<MacroFile>(json)!;
        Assert.Equal(PositionGateMode.Continuous, back.Info.PositionGate);
        Assert.Equal(RecordMode.MacroPosition, back.Info.RecordMode);
        Assert.Equal(2, back.MacroEvents.Count);
        Assert.Null(back.MacroEvents[0].Position);
        Assert.Equal(5, back.MacroEvents[1].Position!.X);
        Assert.Equal(90.5, back.PositionTrack[0].HeadingDeg);
        Assert.Equal(120, back.PositionTrack[0].HeadingAgeMs);
    }

    // ───────────────────────── 路线 / 走位配置 ─────────────────────────

    [Fact]
    public void PathRoute_Defaults()
    {
        var route = new PathRoute();

        Assert.Equal(string.Empty, route.Name);
        Assert.Equal("main", route.MapId);
        Assert.Empty(route.Waypoints);
        Assert.Equal(0, new PathWaypoint().X);
        Assert.Null(new PathWaypoint().HeadingHint);
    }

    [Fact]
    public void PathPlayerConfig_Defaults_MatchCalibratedValues()
    {
        var c = new PathPlayerConfig();

        Assert.Equal(0.07, c.DegPerCount, 6);
        Assert.Equal(300, c.ArriveRadiusCm);
        Assert.Equal(5000, c.StartGateRadiusCm);
        Assert.Equal(2000, c.PositionStaleMs);
        Assert.Equal(2000, c.HeadingStaleMs);
        Assert.Equal(0.60, c.MinHeadingConfidence, 6);
        Assert.Equal(100, c.TickMs);
        Assert.Equal(70, c.MaxCountsPerTick);
        Assert.Equal(300, c.TurnCooldownMs);
        Assert.Equal(6, c.DeadbandDeg);
        Assert.Equal(6000, c.StuckWindowMs);
        Assert.Equal(100, c.StuckMinMoveCm);
        Assert.Equal(8000, c.PositionStaleAbortMs);
        Assert.Equal(25, c.TurnFirstDeg);
        Assert.Equal(10, c.TurnResumeDeg);
        Assert.Equal(2500, c.TurnNoProgressMs);
        Assert.Equal(3, c.ArriveConfirmSamples);
        Assert.Equal(900, c.HeartbeatMs);
        Assert.Equal(250, c.LatencyCompMs);
        Assert.Equal(3, c.StuckRetries);
        Assert.Equal(350, c.BackoffMs);
        Assert.Equal(3000, c.DeviationRealignMs);
        Assert.True(c.TurnFirstDeg > c.TurnResumeDeg); // 转向滞回：恢复阈值必须更严
    }

    [Fact]
    public void PathPlayerConfig_Clone_IsIndependentShallowCopy()
    {
        var origin = new PathPlayerConfig();
        var clone = origin.Clone();

        Assert.NotSame(origin, clone);
        clone.ArriveRadiusCm = 999;
        clone.DegPerCount = 0.5;

        Assert.Equal(300, origin.ArriveRadiusCm);
        Assert.Equal(0.07, origin.DegPerCount, 6);
    }
}