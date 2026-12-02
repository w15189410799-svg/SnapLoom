using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Collage;

public sealed class SmartCollageTests
{
    [Theory]
    [InlineData(CollageAlignment.Start, 16, 16, 16)]
    [InlineData(CollageAlignment.Center, 16, 116, 66)]
    [InlineData(CollageAlignment.End, 16, 216, 116)]
    public void ComputeLayout_VerticalMixedWidths_AppliesExactPaddingSpacingAndAlignment(
        CollageAlignment alignment,
        int expectedX0,
        int expectedX1,
        int expectedX2)
    {
        CollageTileSize[] sizes =
        [
            new CollageTileSize(300, 100),
            new CollageTileSize(100, 200),
            new CollageTileSize(200, 150)
        ];

        CollageOptions options = new()
        {
            Layout = CollageLayout.Vertical,
            Padding = 16,
            Spacing = 12,
            CrossAxisAlignment = alignment,
            ShowStepBadges = true
        };

        CollageLayoutPlan plan = CollageLayoutCalculator.ComputeLayout(sizes, options);

        Assert.Equal(332, plan.CanvasWidth);   // 16*2 + 300
        Assert.Equal(506, plan.CanvasHeight);  // 16*2 + (100+200+150) + 12*2
        Assert.Equal(1.0, plan.ScaleFactor);
        Assert.Equal(3, plan.Placements.Count);

        Assert.Equal(new PixelRect(expectedX0, 16, 300, 100), plan.Placements[0].ImageBounds);
        Assert.Equal(new PixelRect(expectedX1, 128, 100, 200), plan.Placements[1].ImageBounds);
        Assert.Equal(new PixelRect(expectedX2, 340, 200, 150), plan.Placements[2].ImageBounds);
        AssertNoOverlapsAndWithinCanvas(plan);
    }

    [Fact]
    public void ComputeLayout_HorizontalMixedHeights_PlacesSideBySideCentered()
    {
        CollageTileSize[] sizes =
        [
            new CollageTileSize(120, 80),
            new CollageTileSize(200, 160),
            new CollageTileSize(100, 60)
        ];

        CollageOptions options = new()
        {
            Layout = CollageLayout.Horizontal,
            Padding = 10,
            Spacing = 8,
            CrossAxisAlignment = CollageAlignment.Center,
            ShowStepBadges = false
        };

        CollageLayoutPlan plan = CollageLayoutCalculator.ComputeLayout(sizes, options);

        Assert.Equal(456, plan.CanvasWidth);  // 20 + (120+200+100) + 16
        Assert.Equal(180, plan.CanvasHeight); // 20 + 160
        Assert.Equal(new PixelRect(10, 50, 120, 80), plan.Placements[0].ImageBounds);
        Assert.Equal(new PixelRect(138, 10, 200, 160), plan.Placements[1].ImageBounds);
        Assert.Equal(new PixelRect(346, 60, 100, 60), plan.Placements[2].ImageBounds);
        Assert.All(plan.Placements, p => Assert.True(p.BadgeBounds.IsEmpty));
        AssertNoOverlapsAndWithinCanvas(plan);
    }

    [Fact]
    public void ComputeLayout_GridTwoColumn_SingleItemAvoidsEmptyGhostColumn()
    {
        CollageLayoutPlan plan = CollageLayoutCalculator.ComputeLayout(
            [new CollageTileSize(240, 160)],
            new CollageOptions { Layout = CollageLayout.GridTwoColumn, Padding = 12, Spacing = 10 });

        Assert.Equal(264, plan.CanvasWidth);
        Assert.Equal(184, plan.CanvasHeight);
        Assert.Single(plan.Placements);
        Assert.Equal(0, plan.Placements[0].Row);
        Assert.Equal(0, plan.Placements[0].Column);
    }

    [Fact]
    public void ComputeLayout_GridTwoColumn_OddCountAndMixedSizes_UsesTrackGridWithoutOverlap()
    {
        // Row 0: (300x100), (200x140) -> Row0Height = 140
        // Row 1: (180x90)             -> Row1Height = 90
        // Col0Width = max(300, 180) = 300; Col1Width = 200
        CollageTileSize[] sizes =
        [
            new CollageTileSize(300, 100),
            new CollageTileSize(200, 140),
            new CollageTileSize(180, 90)
        ];

        CollageOptions options = new()
        {
            Layout = CollageLayout.GridTwoColumn,
            Padding = 20,
            Spacing = 10,
            CrossAxisAlignment = CollageAlignment.Center,
            ShowStepBadges = true
        };

        CollageLayoutPlan plan = CollageLayoutCalculator.ComputeLayout(sizes, options);

        Assert.Equal(550, plan.CanvasWidth);  // 40 + (300+200) + 10
        Assert.Equal(280, plan.CanvasHeight); // 40 + (140+90) + 10

        Assert.Equal(1, plan.Placements[0].StepNumber);
        Assert.Equal(new PixelRect(20, 40, 300, 100), plan.Placements[0].ImageBounds);

        Assert.Equal(2, plan.Placements[1].StepNumber);
        Assert.Equal(new PixelRect(330, 20, 200, 140), plan.Placements[1].ImageBounds);

        Assert.Equal(3, plan.Placements[2].StepNumber);
        Assert.Equal(1, plan.Placements[2].Row);
        Assert.Equal(0, plan.Placements[2].Column);
        Assert.Equal(new PixelRect(80, 170, 180, 90), plan.Placements[2].ImageBounds);

        AssertNoOverlapsAndWithinCanvas(plan);
    }

    [Fact]
    public void ComputeLayout_ExceedingMaxCanvasDimensionOrPixelCap_UniformlyDownscalesWithinSafetyCeiling()
    {
        CollageTileSize[] largeTiles =
        [
            new CollageTileSize(2000, 1200),
            new CollageTileSize(2000, 1200),
            new CollageTileSize(2000, 1200)
        ];

        CollageOptions dimCapped = new()
        {
            Layout = CollageLayout.Vertical,
            MaxCanvasDimension = 1000,
            MaxCanvasPixels = 10_000_000L
        };

        CollageLayoutPlan dimPlan = CollageLayoutCalculator.ComputeLayout(largeTiles, dimCapped);
        Assert.True(dimPlan.ScaleFactor < 1.0);
        Assert.InRange(dimPlan.CanvasWidth, 1, 1000);
        Assert.InRange(dimPlan.CanvasHeight, 1, 1000);
        AssertNoOverlapsAndWithinCanvas(dimPlan);

        CollageOptions pixelCapped = new()
        {
            Layout = CollageLayout.GridTwoColumn,
            MaxCanvasDimension = 8192,
            MaxCanvasPixels = 500_000L
        };

        CollageLayoutPlan pixelPlan = CollageLayoutCalculator.ComputeLayout(largeTiles, pixelCapped);
        Assert.True(pixelPlan.ScaleFactor < 1.0);
        Assert.True((long)pixelPlan.CanvasWidth * pixelPlan.CanvasHeight <= 500_000L);
        AssertNoOverlapsAndWithinCanvas(pixelPlan);
    }

    [Fact]
    public void ComputeLayout_ExtremeAspectRatioClampedTiles_StrictlyHonorsMaxDimensionAndPixelCaps()
    {
        // 复现 1：3 张纵向图 [4000x4000, 4000x1, 4000x1]，MaxCanvasDimension=1000 绝不能因 1px 抬升溢出至 1001
        CollageTileSize[] repro1 =
        [
            new CollageTileSize(4000, 4000),
            new CollageTileSize(4000, 1),
            new CollageTileSize(4000, 1)
        ];
        CollageLayoutPlan plan1 = CollageLayoutCalculator.ComputeLayout(
            repro1,
            new CollageOptions { Layout = CollageLayout.Vertical, Padding = 0, Spacing = 0, MaxCanvasDimension = 1000 });

        Assert.InRange(plan1.CanvasWidth, 1, 1000);
        Assert.InRange(plan1.CanvasHeight, 1, 1000);
        AssertNoOverlapsAndWithinCanvas(plan1);

        // 复现 2：5 张纵向图 [4000x4000, 4000x1 x4]，MaxCanvasPixels=1_000_000 绝不能溢出
        CollageTileSize[] repro2 =
        [
            new CollageTileSize(4000, 4000),
            new CollageTileSize(4000, 1),
            new CollageTileSize(4000, 1),
            new CollageTileSize(4000, 1),
            new CollageTileSize(4000, 1)
        ];
        CollageLayoutPlan plan2 = CollageLayoutCalculator.ComputeLayout(
            repro2,
            new CollageOptions
            {
                Layout = CollageLayout.Vertical,
                Padding = 0,
                Spacing = 0,
                MaxCanvasDimension = 8192,
                MaxCanvasPixels = 1_000_000L
            });

        Assert.True((long)plan2.CanvasWidth * plan2.CanvasHeight <= 1_000_000L);
        AssertNoOverlapsAndWithinCanvas(plan2);

        // 极端退化单列细长条 [1x10000]，宽已触底 1px 仍需把高收敛至总像素 <= 5000
        CollageLayoutPlan stripPlan = CollageLayoutCalculator.ComputeLayout(
            [new CollageTileSize(1, 10000)],
            new CollageOptions
            {
                Layout = CollageLayout.Vertical,
                Padding = 0,
                Spacing = 0,
                MaxCanvasDimension = 10000,
                MaxCanvasPixels = 5000L
            });

        Assert.Equal(1, stripPlan.CanvasWidth);
        Assert.InRange(stripPlan.CanvasHeight, 1, 5000);
        Assert.True((long)stripPlan.CanvasWidth * stripPlan.CanvasHeight <= 5000L);

        // 复现 3：行数本身超过 MaxCanvasDimension (65 > 64) 无法放下每张 >= 1px，应明确抛 InvalidOperationException
        CollageTileSize[] sixtyFiveTiles = Enumerable.Repeat(new CollageTileSize(100, 100), 65).ToArray();
        Assert.Throws<InvalidOperationException>(() => CollageLayoutCalculator.ComputeLayout(
            sixtyFiveTiles,
            new CollageOptions { Layout = CollageLayout.Vertical, Padding = 0, Spacing = 0, MaxCanvasDimension = 64 }));
    }

    [Fact]
    public void ComputeLayout_DefaultZeroTileSize_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CollageLayoutCalculator.ComputeLayout(
            [default],
            new CollageOptions { Padding = 16 }));

        Assert.Throws<ArgumentOutOfRangeException>(() => CollageLayoutCalculator.ComputeLayout(
            [default],
            new CollageOptions { Padding = 0 }));
    }

    [Fact]
    public void ComputeLayout_StepBadges_StayStrictlyInsideTilesAndExpandForTwoDigitNumbers()
    {
        CollageTileSize[] twelveTiles = Enumerable.Repeat(new CollageTileSize(200, 150), 12).ToArray();
        CollageLayoutPlan plan = CollageLayoutCalculator.ComputeLayout(
            twelveTiles,
            new CollageOptions { Layout = CollageLayout.GridTwoColumn, ShowStepBadges = true });

        AssertNoOverlapsAndWithinCanvas(plan);

        // 第 1 项为圆形徽章（宽 == 高），第 10~12 项两位数应自动扩展为胶囊（宽 > 高）
        Assert.Equal(plan.Placements[0].BadgeBounds.Width, plan.Placements[0].BadgeBounds.Height);
        Assert.True(plan.Placements[9].BadgeBounds.Width > plan.Placements[9].BadgeBounds.Height);
        Assert.True(plan.Placements[11].BadgeBounds.Width > plan.Placements[11].BadgeBounds.Height);

        // 极小图 (< 12px) 自动跳过角标，小图 (16x16) 自动缩放至图内
        CollageLayoutPlan tinyPlan = CollageLayoutCalculator.ComputeLayout(
            [new CollageTileSize(8, 8), new CollageTileSize(16, 16)],
            new CollageOptions { ShowStepBadges = true });

        Assert.True(tinyPlan.Placements[0].BadgeBounds.IsEmpty);
        Assert.False(tinyPlan.Placements[1].BadgeBounds.IsEmpty);
        AssertRectContained(tinyPlan.Placements[1].BadgeBounds, tinyPlan.Placements[1].ImageBounds);
    }

    [Fact]
    public void Render_VerticalWithoutBadges_PreservesExactBackgroundGapAndTilePixelsLosslessly()
    {
        CapturedImage red = CreateSolidImage(60, 40, b: 10, g: 20, r: 230);
        CapturedImage green = CreateSolidImage(40, 30, b: 25, g: 210, r: 15);
        CapturedImage blue = CreateSolidImage(50, 20, b: 240, g: 40, r: 30);

        CollageOptions options = new()
        {
            Layout = CollageLayout.Vertical,
            Padding = 10,
            Spacing = 6,
            ShowStepBadges = false,
            DrawTileBorder = false,
            BackgroundColor = new CollageColor(240, 242, 245, 255)
        };

        CollageRenderResult result = SmartCollageRenderer.Render([red, green, blue], options);

        Assert.Equal(80, result.Image.Width);   // 20 + 60
        Assert.Equal(122, result.Image.Height); // 20 + (40+30+20) + 12
        Assert.True(result.PngBytes.Length > 8);

        ReadOnlySpan<byte> px = result.Image.GetPixelBytes();

        // 外留白背景像素 (2, 2)
        AssertPixel(px, result.Image.Stride, 2, 2, b: 245, g: 242, r: 240, a: 255);

        // 子图间留白缝隙 (40, 52) 位于第 1 张底边 (50) 与第 2 张顶边 (56) 之间
        AssertPixel(px, result.Image.Stride, 40, 52, b: 245, g: 242, r: 240, a: 255);

        // 3 张子图中心像素精确一致（1:1 零模糊）
        AssertPixel(px, result.Image.Stride, 40, 30, b: 10, g: 20, r: 230, a: 255);
        AssertPixel(px, result.Image.Stride, 40, 70, b: 25, g: 210, r: 15, a: 255);
        AssertPixel(px, result.Image.Stride, 40, 102, b: 240, g: 40, r: 30, a: 255);

        // PNG 编码往返逐像素无损
        CapturedImage? decoded = ImageCodec.DecodePng(result.PngBytes);
        Assert.NotNull(decoded);
        Assert.Equal(result.Image.GetPixelBytes().ToArray(), decoded.GetPixelBytes().ToArray());
    }

    [Fact]
    public void Render_GridTwoColumnWithStepBadges_DrawsVisibleBadgesWithoutCorruptingRestOfTiles()
    {
        CapturedImage tile1 = CreateSolidImage(180, 120, b: 20, g: 20, r: 20);
        CapturedImage tile2 = CreateSolidImage(180, 120, b: 235, g: 235, r: 235);
        CapturedImage tile3 = CreateSolidImage(180, 120, b: 40, g: 120, r: 200);

        CollageOptions options = new()
        {
            Layout = CollageLayout.GridTwoColumn,
            ShowStepBadges = true,
            DrawTileBorder = true,
            Padding = 16,
            Spacing = 12,
            BadgeBackgroundColor = new CollageColor(37, 99, 235, 255),
            BadgeTextColor = CollageColor.White
        };

        CollageRenderResult result = SmartCollageRenderer.Render([tile1, tile2, tile3], options);

        Assert.Equal(404, result.Image.Width);  // 32 + 360 + 12
        Assert.Equal(284, result.Image.Height); // 32 + 240 + 12

        ReadOnlySpan<byte> px = result.Image.GetPixelBytes();
        for (int i = 3; i < px.Length; i += 4)
        {
            Assert.Equal(255, px[i]);
        }

        // 每张子图的角标区域内都应检测到角标主色填充与内部白色数字字形，而右下角仍精确保持原图色
        AssertBadgeRenderedInsideRegion(result.Image, result.LayoutPlan.Placements[0], options, origB: 20, origG: 20, origR: 20);
        AssertBadgeRenderedInsideRegion(result.Image, result.LayoutPlan.Placements[1], options, origB: 235, origG: 235, origR: 235);
        AssertBadgeRenderedInsideRegion(result.Image, result.LayoutPlan.Placements[2], options, origB: 40, origG: 120, origR: 200);

        // 右下角避开角标区域应与原图逐像素一致（含验证 1px 边框画在外缘不侵蚀图像内部）
        PixelRect img0 = result.LayoutPlan.Placements[0].ImageBounds;
        AssertPixel(px, result.Image.Stride, img0.Right - 1, img0.Bottom - 1, b: 20, g: 20, r: 20, a: 255);

        PixelRect img1 = result.LayoutPlan.Placements[1].ImageBounds;
        AssertPixel(px, result.Image.Stride, img1.Right - 1, img1.Bottom - 1, b: 235, g: 235, r: 235, a: 255);

        CapturedImage? decoded = ImageCodec.DecodePng(result.PngBytes);
        Assert.NotNull(decoded);
        Assert.Equal(result.Image.Width, decoded.Width);
        Assert.Equal(result.Image.Height, decoded.Height);
    }

    [Fact]
    public void Render_HorizontalLayout_PlacesTilesSideBySideWithExactPixelsAndGap()
    {
        CapturedImage left = CreateSolidImage(50, 40, b: 15, g: 35, r: 225);
        CapturedImage right = CreateSolidImage(70, 60, b: 220, g: 160, r: 25);

        CollageOptions options = new()
        {
            Layout = CollageLayout.Horizontal,
            Padding = 10,
            Spacing = 8,
            CrossAxisAlignment = CollageAlignment.Center,
            ShowStepBadges = false,
            DrawTileBorder = false,
            BackgroundColor = new CollageColor(242, 244, 247, 255)
        };

        CollageRenderResult result = SmartCollageRenderer.Render([left, right], options);

        Assert.Equal(148, result.Image.Width); // 20 + 50 + 70 + 8
        Assert.Equal(80, result.Image.Height); // 20 + 60
        ReadOnlySpan<byte> px = result.Image.GetPixelBytes();

        // 左图上方居中留白与两图间竖向间隙应为精确背景色
        AssertPixel(px, result.Image.Stride, 35, 14, b: 247, g: 244, r: 242, a: 255);
        AssertPixel(px, result.Image.Stride, 63, 40, b: 247, g: 244, r: 242, a: 255);

        // 左图与右图中心区域逐像素精确一致
        AssertPixel(px, result.Image.Stride, 35, 40, b: 15, g: 35, r: 225, a: 255);
        AssertPixel(px, result.Image.Stride, 100, 40, b: 220, g: 160, r: 25, a: 255);
    }

    [Fact]
    public void Render_ZeroSpacingWithTileBorder_NeverOverwritesAdjacentTileEdgePixels()
    {
        CapturedImage left = CreateSolidImage(20, 20, b: 10, g: 20, r: 240);
        CapturedImage right = CreateSolidImage(20, 20, b: 240, g: 20, r: 10);

        CollageRenderResult result = SmartCollageRenderer.Render(
            [left, right],
            new CollageOptions
            {
                Layout = CollageLayout.Horizontal,
                Padding = 4,
                Spacing = 0,
                ShowStepBadges = false,
                DrawTileBorder = true
            });

        ReadOnlySpan<byte> px = result.Image.GetPixelBytes();
        PixelRect leftBounds = result.LayoutPlan.Placements[0].ImageBounds;
        PixelRect rightBounds = result.LayoutPlan.Placements[1].ImageBounds;

        // 左图最右列与右图最左列紧贴，均必须 100% 保持原图色，不被邻图边框覆盖
        AssertPixel(px, result.Image.Stride, leftBounds.Right - 1, leftBounds.Top + 10, b: 10, g: 20, r: 240, a: 255);
        AssertPixel(px, result.Image.Stride, rightBounds.Left, rightBounds.Top + 10, b: 240, g: 20, r: 10, a: 255);
    }

    [Fact]
    public void Render_TwelveTilesAndDownscaledCollage_VerifiesPositionsColorsAndTwoDigitBadges()
    {
        CapturedImage[] twelve = Enumerable.Range(0, 12)
            .Select(i => CreateSolidImage(160, 100, b: (byte)(20 + (i * 15)), g: 80, r: (byte)(220 - (i * 15))))
            .ToArray();

        CollageOptions gridOptions = new()
        {
            Layout = CollageLayout.GridTwoColumn,
            ShowStepBadges = true,
            BadgeBackgroundColor = CollageColor.BadgeAccent,
            BadgeTextColor = CollageColor.White
        };

        CollageRenderResult grid12 = SmartCollageRenderer.Render(twelve, gridOptions);

        Assert.Equal(12, grid12.LayoutPlan.Placements.Count);
        CapturedImage? decodedGrid = ImageCodec.DecodePng(grid12.PngBytes);
        Assert.NotNull(decodedGrid);
        Assert.Equal(grid12.Image.Width, decodedGrid.Width);
        Assert.Equal(grid12.Image.Height, decodedGrid.Height);

        // 抽检第 1、10、12 张子图的非角标右下角像素及两位数角标字形
        ReadOnlySpan<byte> gridPx = decodedGrid.GetPixelBytes();
        foreach (int idx in new[] { 0, 9, 11 })
        {
            CollageTilePlacement p = grid12.LayoutPlan.Placements[idx];
            byte expectedB = (byte)(20 + (idx * 15));
            byte expectedR = (byte)(220 - (idx * 15));
            AssertPixel(gridPx, decodedGrid.Stride, p.ImageBounds.Right - 5, p.ImageBounds.Bottom - 5, b: expectedB, g: 80, r: expectedR, a: 255);
            AssertBadgeRenderedInsideRegion(decodedGrid, p, gridOptions, origB: expectedB, origG: 80, origR: expectedR);
        }

        CollageRenderResult scaled = SmartCollageRenderer.Render(
            [CreateSolidImage(600, 400, b: 10, g: 50, r: 200), CreateSolidImage(600, 400, b: 200, g: 50, r: 10)],
            new CollageOptions { Layout = CollageLayout.Horizontal, MaxCanvasDimension = 300, ShowStepBadges = true });

        Assert.True(scaled.LayoutPlan.ScaleFactor < 1.0);
        Assert.InRange(scaled.Image.Width, 1, 300);
        Assert.InRange(scaled.Image.Height, 1, 300);

        CapturedImage? decodedScaled = ImageCodec.DecodePng(scaled.PngBytes);
        Assert.NotNull(decodedScaled);
        ReadOnlySpan<byte> scaledPx = decodedScaled.GetPixelBytes();
        PixelRect leftImg = scaled.LayoutPlan.Placements[0].ImageBounds;
        PixelRect rightImg = scaled.LayoutPlan.Placements[1].ImageBounds;

        AssertPixelNear(scaledPx, decodedScaled.Stride, leftImg.Right - 10, leftImg.Bottom - 10, b: 10, g: 50, r: 200, tolerance: 3);
        AssertPixelNear(scaledPx, decodedScaled.Stride, rightImg.Right - 10, rightImg.Bottom - 10, b: 200, g: 50, r: 10, tolerance: 3);
    }

    [Fact]
    public void Validation_RejectsInvalidInputsAndOptions()
    {
        Assert.Throws<ArgumentNullException>(() => SmartCollageRenderer.Render(null!));
        Assert.Throws<ArgumentException>(() => SmartCollageRenderer.Render([]));
        Assert.Throws<ArgumentException>(() => SmartCollageRenderer.Render([null!]));
        Assert.Throws<ArgumentException>(() => CollageLayoutCalculator.ComputeLayout([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CollageTileSize(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CollageTileSize(10, -5));

        CollageOptions options = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Padding = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Spacing = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxCanvasDimension = 32);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxCanvasPixels = 1000);
    }

    private static void AssertBadgeRenderedInsideRegion(
        CapturedImage canvas,
        CollageTilePlacement placement,
        CollageOptions options,
        byte origB,
        byte origG,
        byte origR)
    {
        PixelRect badge = placement.BadgeBounds;
        Assert.False(badge.IsEmpty);
        AssertRectContained(badge, placement.ImageBounds);

        ReadOnlySpan<byte> px = canvas.GetPixelBytes();
        int changedPixels = 0;
        for (int y = badge.Top; y < badge.Bottom; y++)
        {
            for (int x = badge.Left; x < badge.Right; x++)
            {
                int idx = (y * canvas.Stride) + (x * 4);
                if (px[idx] != origB || px[idx + 1] != origG || px[idx + 2] != origR)
                {
                    changedPixels++;
                }
            }
        }

        Assert.True(changedPixels > (badge.Width * badge.Height) / 3, "Badge should visibly paint its circular/pill region.");

        // 进一步在剔除外白边环后的角标内部核心区，同时断言角标主色填充像素与白色数字字形像素均存在
        int ringGuard = Math.Max(4, badge.Height / 5);
        int innerLeft = badge.Left + ringGuard;
        int innerRight = badge.Right - ringGuard;
        int innerTop = badge.Top + ringGuard;
        int innerBottom = badge.Bottom - ringGuard;
        Assert.True(innerRight > innerLeft && innerBottom > innerTop, "Badge interior must have valid area for glyph verification.");

        int accentFillPixels = 0;
        int brightGlyphPixels = 0;
        CollageColor bg = options.BadgeBackgroundColor;

        for (int y = innerTop; y < innerBottom; y++)
        {
            for (int x = innerLeft; x < innerRight; x++)
            {
                int idx = (y * canvas.Stride) + (x * 4);
                byte b = px[idx];
                byte g = px[idx + 1];
                byte r = px[idx + 2];

                if (Math.Abs(r - bg.R) <= 12 && Math.Abs(g - bg.G) <= 12 && Math.Abs(b - bg.B) <= 12)
                {
                    accentFillPixels++;
                }

                if (r >= 170 && g >= 170 && b >= 200)
                {
                    brightGlyphPixels++;
                }
            }
        }

        Assert.True(accentFillPixels > 0, "Badge interior must contain accent fill color.");
        Assert.True(brightGlyphPixels > 0, $"Badge interior for step {placement.StepNumber} must contain rendered white digit glyph pixels.");
    }

    private static void AssertNoOverlapsAndWithinCanvas(CollageLayoutPlan plan)
    {
        PixelRect canvasRect = new(0, 0, plan.CanvasWidth, plan.CanvasHeight);
        for (int i = 0; i < plan.Placements.Count; i++)
        {
            CollageTilePlacement current = plan.Placements[i];
            Assert.Equal(i + 1, current.StepNumber);
            AssertRectContained(current.CellBounds, canvasRect);
            AssertRectContained(current.ImageBounds, current.CellBounds);

            if (!current.BadgeBounds.IsEmpty)
            {
                AssertRectContained(current.BadgeBounds, current.ImageBounds);
            }

            for (int j = i + 1; j < plan.Placements.Count; j++)
            {
                PixelRect a = current.CellBounds;
                PixelRect b = plan.Placements[j].CellBounds;
                bool overlaps = a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;
                Assert.False(overlaps, $"Tiles {i + 1} and {j + 1} cell bounds must not overlap.");
            }
        }
    }

    private static void AssertRectContained(PixelRect inner, PixelRect outer)
    {
        Assert.True(inner.Left >= outer.Left, $"Inner left {inner.Left} < outer left {outer.Left}");
        Assert.True(inner.Top >= outer.Top, $"Inner top {inner.Top} < outer top {outer.Top}");
        Assert.True(inner.Right <= outer.Right, $"Inner right {inner.Right} > outer right {outer.Right}");
        Assert.True(inner.Bottom <= outer.Bottom, $"Inner bottom {inner.Bottom} > outer bottom {outer.Bottom}");
    }

    private static void AssertPixel(
        ReadOnlySpan<byte> pixels,
        int stride,
        int x,
        int y,
        byte b,
        byte g,
        byte r,
        byte a)
    {
        int idx = (y * stride) + (x * 4);
        Assert.Equal(b, pixels[idx]);
        Assert.Equal(g, pixels[idx + 1]);
        Assert.Equal(r, pixels[idx + 2]);
        Assert.Equal(a, pixels[idx + 3]);
    }

    private static void AssertPixelNear(
        ReadOnlySpan<byte> pixels,
        int stride,
        int x,
        int y,
        byte b,
        byte g,
        byte r,
        int tolerance)
    {
        int idx = (y * stride) + (x * 4);
        Assert.InRange(pixels[idx], Math.Max(0, b - tolerance), Math.Min(255, b + tolerance));
        Assert.InRange(pixels[idx + 1], Math.Max(0, g - tolerance), Math.Min(255, g + tolerance));
        Assert.InRange(pixels[idx + 2], Math.Max(0, r - tolerance), Math.Min(255, r + tolerance));
        Assert.Equal(255, pixels[idx + 3]);
    }

    private static CapturedImage CreateSolidImage(int width, int height, byte b, byte g, byte r)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }
}
