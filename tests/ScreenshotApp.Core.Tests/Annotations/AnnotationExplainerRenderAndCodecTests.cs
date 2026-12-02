using System.Text.Json;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AnnotationExplainerRenderAndCodecTests
{
    [Fact]
    public void RenderAndRenderLocal_TwoSpotlightsKeepInteriorsExactAndDimOutsideOnceOnly()
    {
        CapturedImage baseImg = CreateSolidImage(new PixelRect(100, 100, 320, 240), r: 200, g: 160, b: 120);

        // 两个聚光灯（包含重叠与圆角/直角混合），有效暗度取最顶层 DimAlpha=148
        SpotlightAnnotation spot1 = new(new PixelRect(120, 120, 100, 90), AnnotationSpotlightShape.Rectangle, DimAlpha: 96);
        SpotlightAnnotation spot2 = new(new PixelRect(190, 160, 110, 90), AnnotationSpotlightShape.RoundedRectangle, DimAlpha: 148);
        StepAnnotation stepBright = new(new PixelPoint(360, 140), 1, AnnotationColor.Red, 16f, new PixelPoint(310, 180));
        StepAnnotation stepLightBg = new(new PixelPoint(360, 280), 22, AnnotationColor.White, 16f, TailTip: null);

        CapturedImage rendered = AnnotationRenderer.Render(baseImg, [spot1, spot2, stepBright, stepLightBg]);
        ReadOnlySpan<byte> px = rendered.GetPixelBytes();

        // 1. 两个聚光灯亮区内部（含重叠区）像素必须 100% 与原底图完全一致
        Assert.Equal((200, 160, 120), ReadRgb(px, rendered.Stride, 50, 50));   // spot1 内部 (150, 150)
        Assert.Equal((200, 160, 120), ReadRgb(px, rendered.Stride, 105, 80));  // spot1/spot2 重叠内部 (205, 180)
        Assert.Equal((200, 160, 120), ReadRgb(px, rendered.Stride, 150, 110)); // spot2 内部 (250, 210)

        // 2. 外围非亮区像素必须严格仅压暗 1 次（DimAlpha=148 => 保留比例 (255-148)/255），绝不因双亮区叠加变黑
        double keep = (255.0 - 148.0) / 255.0;
        byte expR = (byte)Math.Round(200 * keep);
        byte expG = (byte)Math.Round(160 * keep);
        byte expB = (byte)Math.Round(120 * keep);
        (byte outR, byte outG, byte outB) = ReadRgb(px, rendered.Stride, 5, 5);
        Assert.InRange(Math.Abs(outR - expR), 0, 2);
        Assert.InRange(Math.Abs(outG - expG), 0, 2);
        Assert.InRange(Math.Abs(outB - expB), 0, 2);

        // 3. 暗幕之上绘制的 StepAnnotation 不被聚光灯压暗（亮红圆圈边缘与白底圆圈均可清晰命中）
        (byte redEdgeR, byte redEdgeG, byte redEdgeB) = ReadRgb(px, rendered.Stride, 260 + 10, 40);
        Assert.True(redEdgeR > 190 && redEdgeG < 110 && redEdgeB < 110, $"Expected bright red step badge, got ({redEdgeR},{redEdgeG},{redEdgeB})");

        (byte whiteEdgeR, byte whiteEdgeG, byte whiteEdgeB) = ReadRgb(px, rendered.Stride, 260 + 11, 180);
        Assert.True(whiteEdgeR > 220 && whiteEdgeG > 220 && whiteEdgeB > 220, $"Expected bright white step badge, got ({whiteEdgeR},{whiteEdgeG},{whiteEdgeB})");

        // 4. RenderLocal 本地坐标系 1:1 一致验证
        IReadOnlyList<AnnotationItem> localItems = AnnotationCoordinateTransform.TranslateAll([spot1, spot2, stepBright], -100, -100);
        CapturedImage localRendered = AnnotationRenderer.RenderLocal(baseImg, localItems);
        Assert.Equal((200, 160, 120), ReadRgb(localRendered.GetPixelBytes(), localRendered.Stride, 50, 50));
        (byte locOutR, byte locOutG, byte locOutB) = ReadRgb(localRendered.GetPixelBytes(), localRendered.Stride, 5, 5);
        Assert.Equal((outR, outG, outB), (locOutR, locOutG, locOutB));
    }

    [Fact]
    public void RenderSpotlightBackdropSnapshot_MatchesBakedForegroundEraser_PreservesRimAndAvoidsWhiteHalo()
    {
        CapturedImage baseImg = CreateSolidImage(new PixelRect(100, 100, 260, 200), r: 220, g: 210, b: 200);
        SpotlightAnnotation spotlight = new(new PixelRect(140, 140, 100, 90), AnnotationSpotlightShape.Rectangle, DimAlpha: 148);

        // 在暗区及跨越聚光灯右边界 (x=240) 涂抹前景红笔，再以自由橡皮擦横向划过暗区与 1px 高光边进入亮区
        PenAnnotation pen = new(
            [new PixelPoint(210, 185), new PixelPoint(320, 185)],
            AnnotationColor.Red,
            StrokeWidth: 12f);
        EraserAnnotation eraser = new(
            [new PixelPoint(205, 185), new PixelPoint(325, 185)],
            BrushRadius: 16f);

        AnnotationItem[] stack = [spotlight, pen, eraser];
        CapturedImage snapshot = AnnotationRenderer.RenderSpotlightBackdropSnapshot(baseImg, stack);
        CapturedImage baked = AnnotationRenderer.Render(baseImg, stack);

        ReadOnlySpan<byte> snapPx = snapshot.GetPixelBytes();
        ReadOnlySpan<byte> bakePx = baked.GetPixelBytes();

        double keep = (255.0 - 148.0) / 255.0;
        byte expectedDimR = (byte)Math.Round(220 * keep);
        byte expectedDimG = (byte)Math.Round(210 * keep);
        byte expectedDimB = (byte)Math.Round(200 * keep);

        // 1. 扫描橡皮擦经过的暗区与上下抗锯齿边缘 (local x=160..220, y=160..210)：绝不允许出现超过暗幕亮度的白边溢出
        for (int ly = 60; ly <= 110; ly++)
        {
            for (int lx = 160; lx <= 220; lx++)
            {
                (byte sr, byte sg, byte sb) = ReadRgb(snapPx, snapshot.Stride, lx, ly);
                (byte br, byte bg, byte bb) = ReadRgb(bakePx, baked.Stride, lx, ly);
                Assert.InRange(Math.Abs(br - sr), 0, 2);
                Assert.InRange(Math.Abs(bg - sg), 0, 2);
                Assert.InRange(Math.Abs(bb - sb), 0, 2);
                Assert.True(
                    br <= expectedDimR + 2 && bg <= expectedDimG + 2 && bb <= expectedDimB + 2,
                    $"Unexpected bright halo at ({lx},{ly}): ({br},{bg},{bb}) vs dim ({expectedDimR},{expectedDimG},{expectedDimB})");
            }
        }

        // 2. 橡皮擦划过的 1px 高光边 (spot right=240 -> local x=140, y=85)：必须完好保留，显著亮于暗幕且与快照 1:1 一致
        (byte rimSnapR, byte rimSnapG, byte rimSnapB) = ReadRgb(snapPx, snapshot.Stride, 140, 85);
        (byte rimBakeR, byte rimBakeG, byte rimBakeB) = ReadRgb(bakePx, baked.Stride, 140, 85);
        Assert.Equal((rimSnapR, rimSnapG, rimSnapB), (rimBakeR, rimBakeG, rimBakeB));
        Assert.True(
            rimBakeR > expectedDimR + 20 && rimBakeG > expectedDimG + 20 && rimBakeB > expectedDimB + 20,
            $"1px spotlight rim highlight was erased at (140,85): got ({rimBakeR},{rimBakeG},{rimBakeB}) vs dim ({expectedDimR},{expectedDimG},{expectedDimB})");

        // 3. 亮区内部被橡皮擦划过处 (local x=120, y=85) 保持原亮底图色
        Assert.Equal((220, 210, 200), ReadRgb(bakePx, baked.Stride, 120, 85));
        Assert.Equal((220, 210, 200), ReadRgb(snapPx, snapshot.Stride, 120, 85));
    }

    [Fact]
    public void RenderSpotlightBackdropSnapshot_SubsequentMosaicAndAutoRedactedExclude_MatchSemantics()
    {
        // 高对比棋盘底图：原像素 250 / 10，马赛克格均色约 130
        PixelRect bounds = new(0, 0, 160, 120);
        int stride = bounds.Width * 4;
        byte[] stripe = new byte[stride * bounds.Height];
        for (int y = 0; y < bounds.Height; y++)
        {
            for (int x = 0; x < bounds.Width; x++)
            {
                byte v = ((x + y) & 1) == 0 ? (byte)250 : (byte)10;
                int idx = (y * stride) + (x * 4);
                stripe[idx] = v;
                stripe[idx + 1] = v;
                stripe[idx + 2] = v;
                stripe[idx + 3] = 255;
            }
        }

        CapturedImage baseImg = new(bounds, bounds.Width, bounds.Height, stride, stripe);
        AnnotationItem[] stack =
        [
            new RectangleAnnotation(new PixelRect(10, 10, 100, 80), AnnotationColor.Green, 2f, AnnotationShapeFillMode.Fill),
            new EraserRectAnnotation(new PixelRect(30, 20, 70, 60)),
            new MosaicRectAnnotation(new PixelRect(40, 30, 50, 40), BlockSize: 12, IsAutoRedacted: true),
            new SpotlightAnnotation(new PixelRect(10, 10, 110, 90), AnnotationSpotlightShape.Rectangle, DimAlpha: 148)
        ];

        CapturedImage postSnap = AnnotationRenderer.RenderSpotlightBackdropSnapshot(baseImg, stack, includeBaseLayerAnnotations: true, excludeAutoRedactedMosaic: false);
        CapturedImage peekSnap = AnnotationRenderer.RenderSpotlightBackdropSnapshot(baseImg, stack, includeBaseLayerAnnotations: true, excludeAutoRedactedMosaic: true);
        CapturedImage cleanSnap = AnnotationRenderer.RenderSpotlightBackdropSnapshot(baseImg, stack, includeBaseLayerAnnotations: false);
        CapturedImage baked = AnnotationRenderer.Render(baseImg, stack);

        // E1 ∩ M1 ∩ S1 内部像素 (60, 48)：postSnap 与 baked 均呈现马赛克均色 (~130)，而 peekSnap/cleanSnap 还原原始高对比棋盘像素 (250)
        (byte postR, _, _) = ReadRgb(postSnap.GetPixelBytes(), postSnap.Stride, 60, 48);
        (byte bakeR, _, _) = ReadRgb(baked.GetPixelBytes(), baked.Stride, 60, 48);
        (byte peekR, _, _) = ReadRgb(peekSnap.GetPixelBytes(), peekSnap.Stride, 60, 48);
        (byte cleanR, _, _) = ReadRgb(cleanSnap.GetPixelBytes(), cleanSnap.Stride, 60, 48);

        Assert.Equal(bakeR, postR);
        Assert.InRange(postR, 95, 165);
        Assert.Equal((byte)250, peekR);
        Assert.Equal((byte)250, cleanR);
    }

    [Fact]
    public void PinAnnotationPayloadCodec_RoundTripsStepAndSpotlight_AndSafelySkipsMalformedEntries()
    {
        AnnotationItem[] items =
        [
            new StepAnnotation(new PixelPoint(40, 50), 1, AnnotationColor.Red, 16f, TailTip: null),
            new StepAnnotation(new PixelPoint(120, 90), 12, AnnotationColor.Amber, 22f, TailTip: new PixelPoint(180, 140)),
            new SpotlightAnnotation(new PixelRect(10, 20, 140, 100), AnnotationSpotlightShape.RoundedRectangle, 148),
            new SpotlightAnnotation(new PixelRect(180, 30, 80, 80), AnnotationSpotlightShape.Rectangle, 196)
        ];

        JsonElement? payload = PinAnnotationPayloadCodec.Serialize(items);
        Assert.NotNull(payload);
        Assert.Equal(PinAnnotationPayloadCodec.CurrentPayloadVersion, payload.Value.GetProperty("version").GetInt32());

        IReadOnlyList<AnnotationItem> restored = PinAnnotationPayloadCodec.Deserialize(payload);
        Assert.Equal(items.Length, restored.Count);
        for (int i = 0; i < items.Length; i++)
        {
            Assert.Equal(items[i], restored[i]);
        }

        // 畸形数据容错：非法 number / radius / tailTip / bounds / shape / dimAlpha 均安全跳过，合法项保留
        const string corruptJson = """
        {
          "version": 1,
          "items": [
            { "kind": "step", "center": [10, 20], "number": 0, "color": [239, 68, 68, 255], "radius": 16 },
            { "kind": "step", "center": [10, 20], "number": 100, "color": [239, 68, 68, 255], "radius": 16 },
            { "kind": "step", "center": [10, 20], "number": 2, "color": [239, 68, 68, 255], "radius": -5 },
            { "kind": "step", "center": [10, 20], "number": 3, "color": [239, 68, 68, 255], "radius": 16, "tailTip": "bad" },
            { "kind": "step", "center": [30, 40], "number": 4, "color": [0, 168, 255, 255], "radius": 16, "tailTip": [90, 90] },
            { "kind": "spotlight", "bounds": [0, 0, 0, 50], "shape": "Rectangle", "dimAlpha": 148 },
            { "kind": "spotlight", "bounds": [0, 0, 50, 50], "shape": "Star", "dimAlpha": 148 },
            { "kind": "spotlight", "bounds": [0, 0, 50, 50], "shape": "Rectangle", "dimAlpha": 0 },
            { "kind": "spotlight", "bounds": [0, 0, 50, 50], "shape": "Rectangle", "dimAlpha": 300 },
            { "kind": "spotlight", "bounds": [5, 10, 60, 40], "shape": "RoundedRectangle", "dimAlpha": 96 }
          ]
        }
        """;

        using JsonDocument doc = JsonDocument.Parse(corruptJson);
        IReadOnlyList<AnnotationItem> recovered = PinAnnotationPayloadCodec.Deserialize(doc.RootElement);
        Assert.Equal(2, recovered.Count);
        StepAnnotation validStep = Assert.IsType<StepAnnotation>(recovered[0]);
        Assert.Equal(4, validStep.Number);
        Assert.Equal(new PixelPoint(90, 90), validStep.TailTip);
        SpotlightAnnotation validSpot = Assert.IsType<SpotlightAnnotation>(recovered[1]);
        Assert.Equal(AnnotationSpotlightShape.RoundedRectangle, validSpot.Shape);
        Assert.Equal((byte)96, validSpot.DimAlpha);
    }

    [Fact]
    public void AppConfig_LegacyLoadDefaultsAndNewExplainerPreferencesRoundTrip()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenshotApp_ExplainerCfg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string legacyPath = Path.Combine(tempDir, "legacy.json");
            File.WriteAllText(
                legacyPath,
                """
                {
                  "schemaVersion": 1,
                  "annotation": {
                    "colorHex": "#00A8FF",
                    "sizePreset": "Large"
                  }
                }
                """);

            JsonAppConfigStore legacyStore = new(legacyPath);
            AppConfigLoadResult legacyResult = legacyStore.Load();
            Assert.True(legacyResult.LoadedFromDisk);
            Assert.False(legacyResult.RecoveredFromCorruption);
            Assert.Equal(AnnotationSpotlightShape.RoundedRectangle, legacyResult.Config.Annotation.SpotlightShape);
            AnnotationToolStylesPreferences legacyStyles = legacyResult.Config.Annotation.GetEffectiveToolStyles();
            Assert.Equal(AnnotationColor.Red, legacyStyles.GetColor(AnnotationToolGroup.StepCounter));
            Assert.Equal(AnnotationSizePreset.Medium, legacyStyles.GetSizePreset(AnnotationToolGroup.StepCounter));
            Assert.Equal(AnnotationSizePreset.Medium, legacyStyles.GetSizePreset(AnnotationToolGroup.Spotlight));

            // 新偏好往返序列化（且 spotlight 绝不输出无意义的 colorHex）
            string nextPath = Path.Combine(tempDir, "next.json");
            JsonAppConfigStore nextStore = new(nextPath);
            AnnotationToolStyleSet styleSet = AnnotationToolStyleSet.Default with
            {
                StepCounter = new AnnotationToolStyle(AnnotationColor.Blue, AnnotationSizePreset.Large),
                SpotlightSizePreset = AnnotationSizePreset.Small
            };
            AppConfig toSave = AppConfig.CreateDefault() with
            {
                Annotation = new AnnotationPreferences
                {
                    SpotlightShape = AnnotationSpotlightShape.Rectangle,
                    ToolStyles = AnnotationToolStylesPreferences.FromToolStyleSet(styleSet)
                }
            };

            Assert.True(nextStore.TrySave(toSave, out string? error));
            Assert.Null(error);

            using (JsonDocument savedDoc = JsonDocument.Parse(File.ReadAllText(nextPath)))
            {
                JsonElement spotNode = savedDoc.RootElement
                    .GetProperty("annotation")
                    .GetProperty("toolStyles")
                    .GetProperty("spotlight");
                Assert.False(spotNode.TryGetProperty("colorHex", out _));
                Assert.Equal("Small", spotNode.GetProperty("sizePreset").GetString());
            }

            AppConfigLoadResult reloaded = nextStore.Load();
            Assert.Equal(AnnotationSpotlightShape.Rectangle, reloaded.Config.Annotation.SpotlightShape);
            AnnotationToolStyleSet reloadedStyles = reloaded.Config.Annotation.GetEffectiveToolStyles().ToToolStyleSet();
            Assert.Equal(AnnotationColor.Blue, reloadedStyles.StepCounter.Color);
            Assert.Equal(AnnotationSizePreset.Large, reloadedStyles.StepCounter.SizePreset);
            Assert.Equal(AnnotationSizePreset.Small, reloadedStyles.SpotlightSizePreset);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static CapturedImage CreateSolidImage(PixelRect bounds, byte r, byte g, byte b)
    {
        int stride = bounds.Width * 4;
        byte[] pixels = new byte[stride * bounds.Height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(bounds, bounds.Width, bounds.Height, stride, pixels);
    }

    private static (byte R, byte G, byte B) ReadRgb(ReadOnlySpan<byte> bgra, int stride, int x, int y)
    {
        int idx = (y * stride) + (x * 4);
        return (bgra[idx + 2], bgra[idx + 1], bgra[idx]);
    }
}
