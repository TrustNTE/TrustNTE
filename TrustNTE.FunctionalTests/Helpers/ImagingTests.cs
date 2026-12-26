using Moq;
using OpenCvSharp;
using TrustNTE.Helpers;
using TrustNTE.Helpers.MiniMap;
using TrustNTE.Services;
using TrustNTE.Services.Interfaces;
using TrustNTE.Services.SpearFish;
using TrustNTE.Services.Triggers;
using Xunit;

namespace TrustNTE.FunctionalTests.Helpers;

/// <summary>OpenCV 图像算子与视觉预处理：模板匹配、截图编辑算子、小地图归一化、战斗视觉工具。</summary>
public class ImagingTests
{
    // ───────────────────────── ImageMatcher ─────────────────────────

    private static Mat BuildPatternSource()
    {
        // 100×100 灰度图：在 (30,40) 的 20×20 区域内画一个非对称图案，作为唯一匹配目标
        var src = new Mat(100, 100, MatType.CV_8UC1, new Scalar(20));
        Cv2.Rectangle(src, new Rect(32, 42, 6, 3), new Scalar(250), -1);
        Cv2.Rectangle(src, new Rect(40, 44, 4, 9), new Scalar(180), -1);
        Cv2.Rectangle(src, new Rect(34, 52, 12, 4), new Scalar(90), -1);
        Cv2.Line(src, new Point(31, 40), new Point(46, 58), new Scalar(220), 1);
        return src;
    }

    [Fact]
    public void ImageMatcher_Match_FindsKnownPatternLocation()
    {
        using var src = BuildPatternSource();
        using var tpl = new Mat(src, new Rect(30, 40, 20, 20)).Clone();

        bool ok = ImageMatcher.Match(src, tpl, new Rect(0, 0, 100, 100), 1.0, 0.9, out var matched);

        Assert.True(ok);
        Assert.Equal(new Rect(30, 40, 20, 20), matched);
    }

    [Fact]
    public void ImageMatcher_Match_RoiOutsideTarget_ReturnsFalse()
    {
        using var src = BuildPatternSource();
        using var tpl = new Mat(src, new Rect(30, 40, 20, 20)).Clone();

        bool ok = ImageMatcher.Match(src, tpl, new Rect(60, 0, 40, 40), 1.0, 0.9, out _);

        Assert.False(ok);
    }

    [Fact]
    public void ImageMatcher_Match_RoiOffsetIsAppliedToResult()
    {
        using var src = BuildPatternSource();
        using var tpl = new Mat(src, new Rect(30, 40, 20, 20)).Clone();

        bool ok = ImageMatcher.Match(src, tpl, new Rect(25, 35, 40, 40), 1.0, 0.9, out var matched);

        Assert.True(ok);
        Assert.Equal(30, matched.X);
        Assert.Equal(40, matched.Y);
    }

    [Fact]
    public void ImageMatcher_Match_EmptyTemplateListReturnsFalse()
    {
        using var src = BuildPatternSource();
        Assert.False(ImageMatcher.MatchMulti(src, new List<Mat>(), new Rect(0, 0, 100, 100), 1.0, 0.5, out _));
        Assert.False(ImageMatcher.MatchMulti(src, null!, new Rect(0, 0, 100, 100), 1.0, 0.5, out _));
    }

    [Fact]
    public void ImageMatcher_MatchMulti_PicksBestAmongTemplates()
    {
        using var src = BuildPatternSource();
        using var good = new Mat(src, new Rect(30, 40, 20, 20)).Clone();
        // 非恒定内容的“错误模板”（恒定灰度模板在 CCoeffNormed 下会因零方差产生假满分）
        using var bad = new Mat(20, 20, MatType.CV_8UC1, new Scalar(60));
        Cv2.Rectangle(bad, new Rect(2, 2, 5, 12), new Scalar(200), -1);
        Cv2.Line(bad, new Point(12, 0), new Point(18, 19), new Scalar(150), 1);

        bool ok = ImageMatcher.MatchMulti(src, new List<Mat> { bad, good }, new Rect(0, 0, 100, 100), 1.0, 0.95, out var matched);

        Assert.True(ok);
        Assert.Equal(new Rect(30, 40, 20, 20), matched);
    }

    // ───────────────────────── ScreenEditorOps ─────────────────────────

    [Fact]
    public void ScreenEditorOps_PickColor_ReturnsRgbAndClampsCoordinates()
    {
        using var mat = new Mat(10, 10, MatType.CV_8UC3, new Scalar(0, 0, 0));
        Cv2.Rectangle(mat, new Rect(0, 0, 10, 10), new Scalar(10, 20, 30), -1); // B=10,G=20,R=30

        Assert.Equal(((byte)30, (byte)20, (byte)10), ScreenEditorOps.PickColor(mat, 5, 5));
        Assert.Equal(((byte)30, (byte)20, (byte)10), ScreenEditorOps.PickColor(mat, -99, 999)); // clamp 而非越界
    }

    [Fact]
    public void ScreenEditorOps_MaskEdgePolygons_SinglePixelProducesOuterCornerPolygon()
    {
        using var mask = new Mat(5, 5, MatType.CV_8UC1, new Scalar(0));
        Cv2.Rectangle(mask, new Rect(2, 2, 1, 1), new Scalar(255), -1);

        var polys = ScreenEditorOps.MaskEdgePolygons(mask);

        var poly = Assert.Single(polys);
        Assert.Equal(4, poly.Length);
        Assert.Contains(poly, p => Math.Abs(p.X - 1.5) < 1e-6 && Math.Abs(p.Y - 1.5) < 1e-6);
        Assert.Contains(poly, p => Math.Abs(p.X - 2.5) < 1e-6 && Math.Abs(p.Y - 2.5) < 1e-6);
    }

    [Fact]
    public void ScreenEditorOps_MaskEdgePolygons_InvalidInputsReturnEmpty()
    {
        using var empty = new Mat();
        using var wrongType = new Mat(4, 4, MatType.CV_8UC3, new Scalar(255, 255, 255));

        Assert.Empty(ScreenEditorOps.MaskEdgePolygons(empty));
        Assert.Empty(ScreenEditorOps.MaskEdgePolygons(wrongType));
        Assert.Empty(ScreenEditorOps.MaskEdgePolygons(null!));
    }

    [Fact]
    public void ScreenEditorOps_FloodFill_FillsRegionAndRejectsSameColor()
    {
        using var mat = new Mat(6, 6, MatType.CV_8UC3, new Scalar(255, 255, 255));

        bool filled = ScreenEditorOps.FloodFill(mat, 3, 3, 255, 0, 0, 10);
        Assert.True(filled);
        Assert.Equal(new Vec3b(0, 0, 255), mat.At<Vec3b>(0, 0)); // 整图连通，全部染红

        bool again = ScreenEditorOps.FloodFill(mat, 0, 0, 255, 0, 0, 10);
        Assert.False(again); // 种子色 == 填充色 → 直接拒绝
    }

    [Fact]
    public void ScreenEditorOps_MagicWandSelection_SelectsConnectedRegionOnly()
    {
        using var src = new Mat(10, 10, MatType.CV_8UC3, new Scalar(0, 0, 0));
        Cv2.Rectangle(src, new Rect(0, 0, 5, 10), new Scalar(255, 255, 255), -1);

        using var sel = ScreenEditorOps.MagicWandSelection(src, 2, 2, 0, out var bounds);

        Assert.NotNull(sel);
        Assert.Equal(50, Cv2.CountNonZero(sel));
        Assert.Equal(new Rect(0, 0, 5, 10), bounds);
    }

    [Fact]
    public void ScreenEditorOps_MagicWandSelection_OutOfBoundsOrInvalidReturnsNull()
    {
        using var color = new Mat(4, 4, MatType.CV_8UC1, new Scalar(0));
        Assert.Null(ScreenEditorOps.MagicWandSelection(color, 0, 0, 10, out _));

        using var src = new Mat(10, 10, MatType.CV_8UC3, new Scalar(0, 0, 0));
        Assert.Null(ScreenEditorOps.MagicWandSelection(src, 10, 0, 10, out _));
        Assert.Null(ScreenEditorOps.MagicWandSelection(src, -1, 0, 10, out _));
    }

    [Fact]
    public void ScreenEditorOps_AutoCrop_CropsForegroundOnUniformBackground()
    {
        using var src = new Mat(30, 30, MatType.CV_8UC3, new Scalar(255, 255, 255));
        Cv2.Rectangle(src, new Rect(10, 12, 6, 5), new Scalar(0, 0, 255), -1); // 红色前景 6×5

        using var cropped = ScreenEditorOps.AutoCrop(src, 10);

        Assert.NotNull(cropped);
        Assert.Equal(6, cropped!.Width);
        Assert.Equal(5, cropped.Height);
    }

    [Fact]
    public void ScreenEditorOps_AutoCrop_RejectsCornersNotUniformOrTooSmall()
    {
        using var varied = new Mat(30, 30, MatType.CV_8UC3, new Scalar(255, 255, 255));
        Cv2.Rectangle(varied, new Rect(0, 0, 3, 3), new Scalar(0, 0, 0), -1); // 左上角与其它角不同
        Assert.Null(ScreenEditorOps.AutoCrop(varied, 5));

        using var tiny = new Mat(4, 4, MatType.CV_8UC3, new Scalar(255, 255, 255));
        Assert.Null(ScreenEditorOps.AutoCrop(tiny, 5));
    }

    [Fact]
    public void ScreenEditorOps_Binarize_ToGray_Invert_ReturnBgr()
    {
        using var src = new Mat(4, 4, MatType.CV_8UC3, new Scalar(10, 200, 30)); // B=10,G=200,R=30 → 灰度 ≈ 143
        using var bin = ScreenEditorOps.Binarize(src, 100);
        using var gray = ScreenEditorOps.ToGray(src);
        using var inv = ScreenEditorOps.Invert(src);

        Assert.Equal(3, bin.Channels());
        Assert.Equal(new Vec3b(255, 255, 255), bin.At<Vec3b>(0, 0));   // 灰度 143 > 100 → 白
        Assert.Equal(3, gray.Channels());
        Assert.Equal(gray.At<Vec3b>(0, 0), gray.At<Vec3b>(3, 3));      // 整图同色
        Assert.Equal(3, inv.Channels());
        Assert.Equal(new Vec3b(245, 55, 225), inv.At<Vec3b>(0, 0));    // 255 - (10,200,30)
    }

    // ───────────────────────── 小地图数学辅助 ─────────────────────────

    [Fact]
    public void MiniMap_LinearSpaced_EndpointModes()
    {
        Assert.Equal(new[] { 0f, 2.5f, 5f, 7.5f, 10f }, MiniMapPreprocessorUtils.LinearSpaced(0, 10, 5, true));
        Assert.Equal(new[] { 0f, 2f, 4f, 6f, 8f }, MiniMapPreprocessorUtils.LinearSpaced(0, 10, 5, false));
        Assert.Equal(new[] { -1f, 1f }, MiniMapPreprocessorUtils.LinearSpaced(-1, 1, 2, true));
    }

    [Fact]
    public void MiniMap_RightShiftCv_RotatesColumnsRight()
    {
        using var input = new Mat(1, 4, MatType.CV_8UC1, new Scalar(0));
        Cv2.Rectangle(input, new Rect(0, 0, 1, 1), new Scalar(10), -1);
        Cv2.Rectangle(input, new Rect(1, 0, 1, 1), new Scalar(20), -1);
        Cv2.Rectangle(input, new Rect(2, 0, 1, 1), new Scalar(30), -1);
        Cv2.Rectangle(input, new Rect(3, 0, 1, 1), new Scalar(40), -1);

        using var output = new Mat();
        MiniMapPreprocessorUtils.RightShiftCv(input, output, 2);

        Assert.Equal(30, output.At<byte>(0, 0));
        Assert.Equal(40, output.At<byte>(0, 1));
        Assert.Equal(10, output.At<byte>(0, 2));
        Assert.Equal(20, output.At<byte>(0, 3));
    }

    [Fact]
    public void MiniMap_TemplateMatchNormalizer_SqDiff_ConfidenceMapping()
    {
        using var tpl = new Mat(4, 4, MatType.CV_8UC1, new Scalar(100));
        var n = new TemplateMatchNormalizer(tpl);

        // 越界值一律拒绝
        Assert.False(n.Update(-1));
        Assert.False(n.Update(384401));
        Assert.False(n.Update(double.PositiveInfinity));
        Assert.False(n.Update(double.NegativeInfinity));

        // 最差值（worst = 16 * max(100,155)^2 = 384400）→ 置信度 0
        Assert.True(n.Update(384400));
        Assert.Equal(0.0, n.Confidence(), 6);
        Assert.False(n.Update(384400));

        // 更优值才更新：中值 → 0.5，完全一致 → 1
        Assert.True(n.Update(192200));
        Assert.Equal(0.5, n.Confidence(), 6);
        Assert.True(n.Update(0));
        Assert.Equal(1.0, n.Confidence(), 6);
        Assert.False(n.Update(1));          // 更差 → 不更新
    }

    [Fact]
    public void MiniMap_TemplateMatchNormalizer_UnsupportedModeThrows()
    {
        using var tpl = new Mat(4, 4, MatType.CV_8UC1, new Scalar(100));
        Assert.Throws<ArgumentException>(() => new TemplateMatchNormalizer(tpl, null, (TemplateMatchModes)999));
    }

    [Fact]
    public void MiniMap_FastSqDiff_PreProcess_ValidatesInputs()
    {
        using var tpl = new Mat(8, 8, MatType.CV_8UC1, new Scalar(120));
        using var wrongType = new Mat(8, 8, MatType.CV_8UC3, new Scalar(0));
        using var wrongSize = new Mat(7, 8, MatType.CV_8UC1, new Scalar(255));

        Assert.Throws<Exception>(() => FastSqDiffMatcher.PreProcess(tpl, wrongType));
        Assert.Throws<Exception>(() => FastSqDiffMatcher.PreProcess(tpl, wrongSize));

        using var mask = new Mat(8, 8, MatType.CV_8UC1, new Scalar(0));
        Cv2.Rectangle(mask, new Rect(1, 1, 6, 6), new Scalar(255), -1); // 不能是恒定遮罩：MinMax 归一化要求 min!=max
        var (maskedTemplates, maskF) = FastSqDiffMatcher.PreProcess(tpl, mask);
        try
        {
            Assert.Single(maskedTemplates);
            Assert.Equal(MatType.CV_32FC1, maskF.Type());
            Assert.Equal(0.0, maskF.At<float>(0, 0), 6);
            Assert.Equal(1.0, maskF.At<float>(1, 1), 6);
            Assert.Equal(0.0, maskedTemplates[0].At<byte>(0, 0));
            Assert.Equal(120.0, maskedTemplates[0].At<byte>(1, 1));
            Assert.Equal(120 * 120.0 * 36, FastSqDiffMatcher.GetTplSumSq(maskedTemplates), 3);
        }
        finally
        {
            foreach (var t in maskedTemplates) t.Dispose();
            maskF.Dispose();
        }
    }

    [Fact]
    public void MiniMap_FastSqDiff_MatchesTemplateAtExactLocation()
    {
        using var source = new Mat(30, 30, MatType.CV_8UC1, new Scalar(80));
        Cv2.Rectangle(source, new Rect(2, 2, 5, 4), new Scalar(240), -1);
        Cv2.Rectangle(source, new Rect(14, 12, 7, 6), new Scalar(20), -1);
        Cv2.Line(source, new Point(0, 25), new Point(29, 18), new Scalar(160), 2);

        using var tpl = new Mat(source, new Rect(6, 7, 10, 10)).Clone();
        using var mask = new Mat(10, 10, MatType.CV_8UC1, new Scalar(0));
        Cv2.Rectangle(mask, new Rect(1, 1, 8, 8), new Scalar(255), -1);
        var (masked, maskF) = FastSqDiffMatcher.PreProcess(tpl, mask);
        try
        {
            using var matcher = new FastSqDiffMatcher(source, new OpenCvSharp.Size(10, 10));
            var (loc, val) = matcher.Match(masked, maskF);

            Assert.Equal(new Point(6, 7), loc);
            Assert.Equal(-FastSqDiffMatcher.GetTplSumSq(masked), val, 1.0);
        }
        finally
        {
            foreach (var t in masked) t.Dispose();
            maskF.Dispose();
        }
    }

    [Fact]
    public void MiniMap_FastSqDiff_ConstructorGuards()
    {
        using var gray = new Mat(10, 10, MatType.CV_8UC1, new Scalar(1));
        using var color = new Mat(10, 10, MatType.CV_8UC3, new Scalar(1));
        using var empty = new Mat();

        Assert.Throws<Exception>(() => new FastSqDiffMatcher(empty, new OpenCvSharp.Size(4, 4)));
        Assert.Throws<Exception>(() => new FastSqDiffMatcher(color, new OpenCvSharp.Size(4, 4)));
        Assert.Throws<Exception>(() => new FastSqDiffMatcher(gray, new OpenCvSharp.Size(11, 4)));
    }

    // ───────────────────────── 战斗视觉工具 ─────────────────────────

    [Fact]
    public void NteVisionUtils_RestoreWorldBrightness_ScalesDimImageUpAndClonesBrightImage()
    {
        using var dim = new Mat(20, 20, MatType.CV_8UC3, new Scalar(0, 0, 0));
        Cv2.Rectangle(dim, new Rect(0, 0, 20, 20), new Scalar(150, 150, 150), -1); // robustMax=150 → 缩放 255/150
        using var restored = NteVisionUtils.RestoreWorldBrightness(dim);
        Assert.Equal(255, restored.At<Vec3b>(0, 0).Item0);

        using var dark = new Mat(20, 20, MatType.CV_8UC3, new Scalar(50, 50, 50));   // robustMax≤100 → 原样克隆
        using var cloned = NteVisionUtils.RestoreWorldBrightness(dark);
        Assert.Equal(50, cloned.At<Vec3b>(0, 0).Item0);
        Assert.NotSame(dark, cloned);
    }

    [Fact]
    public void NteVisionUtils_IsolateLvToWhite_DetectsWhiteTextOnBlack()
    {
        using var img = new Mat(60, 80, MatType.CV_8UC3, new Scalar(0, 0, 0));
        Cv2.Rectangle(img, new Rect(20, 20, 20, 15), new Scalar(255, 255, 255), -1);

        using var mask = NteVisionUtils.IsolateLvToWhite(img);

        Assert.Equal(MatType.CV_8UC1, mask.Type());
        Assert.Equal(80, mask.Width);
        Assert.Equal(60, mask.Height);
        Assert.Equal(255, mask.At<byte>(27, 30));   // 白色块中心被选中
        Assert.Equal(0, mask.At<byte>(0, 0));       // 黑背景不选中
    }

    [Fact]
    public void NteVisionUtils_BinarizeAdaptiveBrightness_DarkUniformImageYieldsAllBlack()
    {
        using var dark = new Mat(50, 50, MatType.CV_8UC3, new Scalar(30, 30, 30));

        using var bin = NteVisionUtils.BinarizeAdaptiveBrightness(dark);

        Assert.Equal(MatType.CV_8UC1, bin.Type());
        Assert.Equal(0, Cv2.CountNonZero(bin));
    }

    [Fact]
    public void NteVisionUtils_BinarizeAdaptiveBrightness_DetectsBrightRegionOnDarkBackground()
    {
        using var img = new Mat(50, 50, MatType.CV_8UC3, new Scalar(30, 30, 30));
        Cv2.Rectangle(img, new Rect(10, 10, 15, 15), new Scalar(255, 255, 255), -1); // 15% 面积高亮

        using var bin = NteVisionUtils.BinarizeAdaptiveBrightness(img);

        Assert.Equal(255, bin.At<byte>(15, 15));
        Assert.Equal(0, bin.At<byte>(45, 45));
    }

    [Fact]
    public void LvShapeMatcher_BlankTemplateFailsToBuildAndFindReturnsNullBeforeReady()
    {
        var log = new Mock<ILogService>();
        using var matcher = new LvShapeMatcher(log.Object);
        using var blank = new Mat(60, 80, MatType.CV_8UC3, new Scalar(0, 0, 0));
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(0, 0, 0));

        Assert.False(matcher.IsReady);
        Assert.Null(matcher.FindLv(frame));
        Assert.False(matcher.BuildTemplate(blank));
        Assert.False(matcher.IsReady);
        Assert.Null(matcher.FindLv(frame));
        log.Verify(l => l.LogError(It.IsAny<string>()), Times.AtLeastOnce);
    }

    // ───────────────────────── 鱼群 / 钓鱼控条分析 ─────────────────────────

    [Fact]
    public void SpearFishSwarmAnalyzer_EmptyWater_NoFishNoWeapon()
    {
        using var water = new Mat(1080, 1920, MatType.CV_8UC3, new Scalar(120, 60, 0));
        var analyzer = new SpearFishSwarmAnalyzer();

        var result = analyzer.Analyze(water);

        Assert.False(result.HasFish);
        Assert.Equal(0, result.FragmentCount);
        Assert.Equal(0, result.FishUnitCount);
        Assert.Equal(FishWeapon.None, result.Weapon);
        Assert.Equal(new Rect(425, 183, 1082, 423), result.RoiUsed);
    }

    [Fact]
    public void SpearFishSwarmAnalyzer_TinyFrame_RoiTooSmallReturnsNone()
    {
        using var tiny = new Mat(30, 30, MatType.CV_8UC3, new Scalar(120, 60, 0));
        var analyzer = new SpearFishSwarmAnalyzer();

        var result = analyzer.Analyze(tiny);

        Assert.False(result.HasFish);
        Assert.Equal(FishWeapon.None, result.Weapon);
        Assert.True(result.RoiUsed.Width < 40 || result.RoiUsed.Height < 40);
    }

    [Fact]
    public void FishingRoiAnalyzer_FindsBothColorRectanglesInAbsoluteCoordinates()
    {
        using var roi = new Mat(20, 100, MatType.CV_8UC3, new Scalar(20, 20, 20)); // 高 20 × 宽 100
        Cv2.Rectangle(roi, new Point(10, 5), new Point(29, 10), new Scalar(180, 213, 47), -1);   // 绿条 A
        Cv2.Rectangle(roi, new Point(60, 2), new Point(69, 12), new Scalar(149, 244, 254), -1);  // 黄指针 B

        var (a, b) = new FishingRoiAnalyzer().Analyze(roi, offsetX: 100, offsetY: 50);

        Assert.Equal(new Rect(110, 55, 20, 6), a.Rect);
        Assert.Equal(120, a.CenterX);
        Assert.Equal(120, a.PixelCount);
        Assert.Equal(new Rect(160, 52, 10, 11), b.Rect);
        Assert.Equal(165, b.CenterX);
        Assert.Equal(110, b.PixelCount);
    }

    [Fact]
    public void FishingRoiAnalyzer_EmptyRoi_ReturnsEmptyResults()
    {
        using var empty = new Mat();
        var (a, b) = new FishingRoiAnalyzer().Analyze(empty, 0, 0);

        Assert.Equal(0, a.PixelCount);
        Assert.Null(a.Rect);
        Assert.Equal(-1, a.CenterX);
        Assert.Equal(0, b.PixelCount);
        Assert.Null(b.Rect);
    }
}