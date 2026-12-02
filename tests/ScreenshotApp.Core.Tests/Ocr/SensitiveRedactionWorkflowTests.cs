using System.Collections.ObjectModel;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Ocr;

public sealed class SensitiveRedactionWorkflowTests
{
    [Fact]
    public void FilterUncoveredRegions_FiltersRegionsCoveredAtLeast90PercentAndKeepsBelowThreshold()
    {
        PixelRect candidateA = new(100, 100, 100, 20); // area = 2000
        PixelRect candidateB = new(100, 140, 100, 20); // area = 2000
        PixelRect candidateC = new(100, 180, 100, 20); // area = 2000
        PixelRect candidateD = new(100, 220, 100, 20); // area = 2000

        AnnotationItem[] existing =
        [
            // 完全包含 candidateA (100%)
            new MosaicRectAnnotation(new PixelRect(95, 95, 110, 30), 12),
            // 恰好覆盖 candidateB 90% (90 * 20 / 2000 = 0.90)
            new MosaicRectAnnotation(new PixelRect(100, 140, 90, 20), 12),
            // 覆盖 candidateC 89% (89 * 20 / 2000 = 0.89 < 0.90) -> 保留
            new MosaicRectAnnotation(new PixelRect(100, 180, 89, 20), 12),
            // 非马赛克矩形覆盖 candidateD 100% -> 不应阻挡脱敏打码
            new RectangleAnnotation(new PixelRect(95, 215, 110, 30), AnnotationColor.Red, 4f)
        ];

        IReadOnlyList<PixelRect> uncovered = SensitiveRedactionWorkflowMath.FilterUncoveredRegions(
            [candidateA, candidateB, candidateC, candidateD],
            existing);

        Assert.Equal([candidateC, candidateD], uncovered);
    }

    [Fact]
    public void FilterUncoveredRegions_ComputesExactUnionCoverageAcrossOverlappingMosaicsAndNegativeCoords()
    {
        // 负坐标副屏候选区域: 宽 100, 高 20, 面积 2000
        PixelRect candidate = new(-500, -200, 100, 20);

        // 两块互相重叠的马赛克: [-500,-440) (宽60) 与 [-470,-410) (宽60) -> 并集宽 90 (覆盖 90%)
        MosaicRectAnnotation[] mosaicsExact90 =
        [
            new MosaicRectAnnotation(new PixelRect(-500, -200, 60, 20), 12),
            new MosaicRectAnnotation(new PixelRect(-470, -200, 60, 20), 12)
        ];

        double ratio90 = SensitiveRedactionWorkflowMath.ComputeCoverageRatio(
            candidate,
            mosaicsExact90.Select(static m => m.Bounds).ToArray());
        Assert.Equal(0.90, ratio90, precision: 6);
        Assert.Empty(SensitiveRedactionWorkflowMath.FilterUncoveredRegions([candidate], mosaicsExact90));

        // 并集宽 80 (覆盖 80% < 90%) -> 即使单个叠加之和为 120%，真实并集仍应保留
        MosaicRectAnnotation[] mosaicsUnion80 =
        [
            new MosaicRectAnnotation(new PixelRect(-500, -200, 60, 20), 12),
            new MosaicRectAnnotation(new PixelRect(-480, -200, 60, 20), 12)
        ];

        double ratio80 = SensitiveRedactionWorkflowMath.ComputeCoverageRatio(
            candidate,
            mosaicsUnion80.Select(static m => m.Bounds).ToArray());
        Assert.Equal(0.80, ratio80, precision: 6);
        Assert.Equal([candidate], SensitiveRedactionWorkflowMath.FilterUncoveredRegions([candidate], mosaicsUnion80));
    }

    [Fact]
    public void FormatRedactionResult_FormatsStableChineseSummaryWithoutLeakingRawSecrets()
    {
        SensitiveRedactionPlan plan = new(
            [new PixelRect(10, 10, 80, 20), new PixelRect(10, 40, 80, 20), new PixelRect(10, 70, 80, 20)],
            new ReadOnlyDictionary<SensitiveDataCategory, int>(new Dictionary<SensitiveDataCategory, int>
            {
                [SensitiveDataCategory.Email] = 1,
                [SensitiveDataCategory.ApiKeyOrToken] = 2
            }),
            totalMatches: 3);

        string fullSummary = SensitiveRedactionSummaryFormatter.FormatRedactionResult(plan, addedRegionCount: 3);
        Assert.Equal("已自动打码 3 处（2 密钥 · 1 邮箱）· 单击块取消 · Alt 透视", fullSummary);

        string partialSummary = SensitiveRedactionSummaryFormatter.FormatRedactionResult(plan, addedRegionCount: 1);
        Assert.Equal("已新增打码 1 处（其余 2 处已打码）· 单击块取消 · Alt 透视", partialSummary);

        string allCovered = SensitiveRedactionSummaryFormatter.FormatRedactionResult(plan, addedRegionCount: 0);
        Assert.Equal(SensitiveRedactionSummaryFormatter.AllSensitiveAlreadyCoveredMessage, allCovered);

        string noneDetected = SensitiveRedactionSummaryFormatter.FormatRedactionResult(SensitiveRedactionPlan.Empty, addedRegionCount: 0);
        Assert.Equal(SensitiveRedactionSummaryFormatter.NoSensitiveDataMessage, noneDetected);

        Assert.Contains("智能脱敏规则已全部关闭", SensitiveRedactionSummaryFormatter.AllRulesDisabledMessage, StringComparison.Ordinal);
        Assert.Contains("托盘菜单", SensitiveRedactionSummaryFormatter.AllRulesDisabledMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void SummaryFormatter_CountsCharactersExcludingLineBreaksAndMapsStatusMessages()
    {
        Assert.Equal(6, SensitiveRedactionSummaryFormatter.CountExtractedCharacters("第一行\r\n第二行"));
        Assert.Equal(11, SensitiveRedactionSummaryFormatter.CountExtractedCharacters("Hello World"));
        Assert.Equal(0, SensitiveRedactionSummaryFormatter.CountExtractedCharacters(string.Empty));

        Assert.Equal("已提取文字到剪贴板（共 12 字）", SensitiveRedactionSummaryFormatter.FormatSelectionTextCopiedTrayMessage(12));
        Assert.Equal("已提取 12 字", SensitiveRedactionSummaryFormatter.FormatPinTextCopiedBadge(12));

        Assert.Equal(
            SensitiveRedactionSummaryFormatter.NoTextFoundMessage,
            SensitiveRedactionSummaryFormatter.FormatOverlayOcrStatusFailure(OcrStatus.NoTextFound));
        Assert.Equal(
            SensitiveRedactionSummaryFormatter.NoLanguagePackMessage,
            SensitiveRedactionSummaryFormatter.FormatOverlayOcrStatusFailure(OcrStatus.NoLanguageInstalled));
        Assert.Equal(
            SensitiveRedactionSummaryFormatter.PinNoLanguageBadge,
            SensitiveRedactionSummaryFormatter.FormatPinOcrStatusFailure(OcrStatus.NoLanguageInstalled));
        Assert.Equal(
            SensitiveRedactionSummaryFormatter.PinNoTextBadge,
            SensitiveRedactionSummaryFormatter.FormatPinOcrStatusFailure(OcrStatus.NoTextFound));
    }

    [Fact]
    public void ComputeFeedbackBadgePlacement_KeepsBadgeAdjacentToToolbarAndInsideMonitorBounds()
    {
        MonitorInfo monitor150 = new(
            @"\\.\DISPLAY1",
            new PixelRect(0, 0, 1920, 1080),
            new PixelRect(0, 0, 1920, 1040),
            144,
            144,
            IsPrimary: true);

        // 逻辑画布 1280 x 720；工具条在选区下方 -> 胶囊优先贴工具条下方
        PixelRect middleSelection = new(300, 150, 600, 300);
        LogicalRect toolbarBelow = new(200, 308, 400, 36);
        LogicalRect belowPlacement = SensitiveRedactionWorkflowMath.ComputeFeedbackBadgePlacement(
            toolbarBelow,
            middleSelection,
            monitor150,
            badgeLogicalWidth: 220,
            badgeLogicalHeight: 26);

        Assert.True(belowPlacement.Y > toolbarBelow.Bottom);
        Assert.True(belowPlacement.X >= 8.0 && belowPlacement.Right <= 1280.0 - 8.0);
        Assert.True(belowPlacement.Y >= 8.0 && belowPlacement.Bottom <= 720.0 - 8.0);

        // 工具条贴近底边（下方不足） -> 自动翻到工具条上方且不越界
        LogicalRect toolbarNearBottom = new(860, 676, 400, 36);
        LogicalRect flippedAbove = SensitiveRedactionWorkflowMath.ComputeFeedbackBadgePlacement(
            toolbarNearBottom,
            new PixelRect(1200, 700, 600, 300),
            monitor150,
            badgeLogicalWidth: 260,
            badgeLogicalHeight: 26);

        Assert.True(flippedAbove.Bottom <= toolbarNearBottom.Y);
        Assert.True(flippedAbove.X >= 8.0 && flippedAbove.Right <= 1280.0 - 8.0);
        Assert.True(flippedAbove.Y >= 8.0 && flippedAbove.Bottom <= 720.0 - 8.0);
    }
}
