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
