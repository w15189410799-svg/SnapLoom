using System.IO;
using System.Text.Json;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AnnotationLoupeEraserAndCodecTests
{
    [Fact]
    public void Eraser_TouchedLock_PreciselyChecksLensSourceAndCalloutWithoutFalsePositiveInEmptyCorners()
    {
        // 错位放大镜：镜心 (300, 300) 半径 50，源心 (120, 120) 源半径 25，包围盒涵盖 (95..353, 95..353)
        LoupeAnnotation loupe = new(
            LensCenter: new PixelPoint(300, 300),
            SourceCenter: new PixelPoint(120, 120),
            Radius: 50f,
            ZoomFactor: 2.0f,
            BorderColor: AnnotationColor.Blue,
            BorderWidth: 3.0f);

        // 1. 包围盒右上角空白 (320, 120) 与左下角空白 (120, 320) 被擦除 -> 绝不误锁！
        AnnotationItem[] emptyCornerErased = [loupe, new EraserRectAnnotation(new PixelRect(310, 110, 30, 30))];
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(emptyCornerErased, 0));

        // 2. 镜面圆周包围盒四角空白（如镜心右上角偏移 (+45, -45)，距镜心 63.6 > 51.5）-> 绝不误锁！
        AnnotationItem[] lensCornerEmpty = [loupe, new EraserAnnotation([new PixelPoint(345, 255)], BrushRadius: 5f)];
        Assert.False(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(lensCornerEmpty, 0));

        // 3. 擦到镜面圆内部 -> 精确锁定
        AnnotationItem[] lensTouched = [loupe, new EraserAnnotation([new PixelPoint(310, 300)], BrushRadius: 8f)];
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(lensTouched, 0));

        // 4. 擦到错位源取样圆环（圆心 (120,120)，半径 25，环上点 (145, 120)）-> 精确锁定
        AnnotationItem[] sourceRingTouched = [loupe, new EraserAnnotation([new PixelPoint(145, 120)], BrushRadius: 4f)];
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(sourceRingTouched, 0));

        // 5. 擦到引导线中点 (210, 210) -> 精确锁定
        AnnotationItem[] calloutTouched = [loupe, new EraserAnnotation([new PixelPoint(210, 210)], BrushRadius: 4f)];
        Assert.True(AnnotationEraserMath.IsEditableItemTouchedByAnyEraserAbove(calloutTouched, 0));
    }

    [Fact]
    public void Eraser_OccludingPreventionFullEraseCleanupAndObjectEraser_WorkEndToEnd()
    {
        AnnotationSessionState session = new();
        PixelRect selection = new(0, 0, 500, 400);
        session.SelectToolGroup(AnnotationToolGroup.Loupe);

        // 创建原地放大镜 (200, 200), r=40
        Assert.True(session.BeginStroke(200, 200, selection, dpiScale: 1.0));
        Assert.True(session.UpdateStroke(240, 200, selection));
        Assert.True(session.CommitStroke());
        Assert.True(session.CommitActiveAnnotation());

        // 1. 局部矩形擦除左半圆 -> 遮挡防穿透 + 局部擦损锁定
        session.SelectToolGroup(AnnotationToolGroup.Eraser);
        Assert.True(session.SetEraserMode(AnnotationEraserMode.Rectangle));
        Assert.True(session.BeginStroke(140, 140, selection));
        Assert.True(session.UpdateStroke(200, 260, selection));
        Assert.True(session.CommitStroke());
        Assert.Equal(2, session.CommittedItems.Count);

        session.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.False(session.TrySelectAnnotationAt(180, 200, selection)); // 被橡皮擦遮挡 + 局部擦损锁定
        Assert.False(session.TrySelectAnnotationAt(220, 200, selection)); // 局部擦损锁定不可拖出复活

        // 2. 继续矩形擦除右半圆 -> 两块橡皮擦联合全覆盖擦净，原子移除 LoupeAnnotation
        session.SelectToolGroup(AnnotationToolGroup.Eraser);
        Assert.True(session.BeginStroke(195, 140, selection));
        Assert.True(session.UpdateStroke(260, 260, selection));
        Assert.True(session.CommitStroke());
        Assert.DoesNotContain(session.CommittedItems, static item => item is LoupeAnnotation);

        // Undo 恢复放大镜
        Assert.True(session.Undo());
        Assert.Contains(session.CommittedItems, static item => item is LoupeAnnotation);
        Assert.True(session.Undo()); // 撤销第一笔橡皮擦，仅剩干净放大镜
        Assert.Single(session.CommittedItems);

        // 3. 对象整擦模式划过放大镜一键清除并支持撤销
        Assert.True(session.SetEraserMode(AnnotationEraserMode.Object));
        Assert.Equal(0, session.HitTestObjectEraserCandidate(210, 200));
        Assert.True(session.BeginStroke(210, 200, selection));
        Assert.True(session.CommitStroke());
        Assert.Empty(session.CommittedItems);

        Assert.True(session.Undo());
        Assert.IsType<LoupeAnnotation>(Assert.Single(session.CommittedItems));
    }

    [Fact]
    public void PayloadCodec_RoundTripsLoupeAndSkipsMalformedEntriesGracefully()
    {
        Assert.Equal(1, PinAnnotationPayloadCodec.CurrentPayloadVersion);

        LoupeAnnotation inPlace = new(
            new PixelPoint(120, 90),
            new PixelPoint(120, 90),
            Radius: 56f,
            ZoomFactor: 2.0f,
            BorderColor: AnnotationColor.Blue,
            BorderWidth: 3.0f);
        LoupeAnnotation offset = new(
            new PixelPoint(-300, 180),
            new PixelPoint(-420, 120),
            Radius: 84.5f,
            ZoomFactor: 3.0f,
            BorderColor: AnnotationColor.White,
            BorderWidth: 3.5f);

        JsonElement? encoded = PinAnnotationPayloadCodec.Serialize([inPlace, offset]);
        Assert.True(encoded.HasValue);

        IReadOnlyList<AnnotationItem> decoded = PinAnnotationPayloadCodec.Deserialize(encoded);
        Assert.Equal(2, decoded.Count);
        Assert.Equal(inPlace, decoded[0]);
        Assert.Equal(offset, decoded[1]);

        // 畸形数据：缺字段、半径超限/0、倍率越界、错误类型、混入一条合法放大镜 -> 仅保留合法项绝不抛异常
        const string malformedJson = """
            {
              "version": 1,
              "items": [
                { "kind": "loupe", "lensCenter": [10, 10], "sourceCenter": [10, 10], "radius": 0, "zoomFactor": 2.0, "borderColor": [0,168,255,255], "borderWidth": 3.0 },
                { "kind": "loupe", "lensCenter": [10, 10], "sourceCenter": [10, 10], "radius": 999, "zoomFactor": 2.0, "borderColor": [0,168,255,255], "borderWidth": 3.0 },
                { "kind": "loupe", "lensCenter": [10, 10], "sourceCenter": [10, 10], "radius": 50, "zoomFactor": 5.0, "borderColor": [0,168,255,255], "borderWidth": 3.0 },
                { "kind": "loupe", "lensCenter": "bad", "sourceCenter": [10, 10], "radius": 50, "zoomFactor": 2.0, "borderColor": [0,168,255,255], "borderWidth": 3.0 },
                { "kind": "loupe", "lensCenter": [80, 90], "sourceCenter": [40, 50], "radius": 48, "zoomFactor": 1.5, "borderColor": [239,68,68,255], "borderWidth": 2.5 }
              ]
            }
            """;

        using JsonDocument doc = JsonDocument.Parse(malformedJson);
        IReadOnlyList<AnnotationItem> recovered = PinAnnotationPayloadCodec.Deserialize(doc.RootElement);
        LoupeAnnotation valid = Assert.IsType<LoupeAnnotation>(Assert.Single(recovered));
        Assert.Equal(new PixelPoint(80, 90), valid.LensCenter);
        Assert.Equal(new PixelPoint(40, 50), valid.SourceCenter);
        Assert.Equal(48f, valid.Radius);
        Assert.Equal(1.5f, valid.ZoomFactor);
        Assert.Equal(AnnotationColor.Red, valid.BorderColor);
        Assert.Equal(2.5f, valid.BorderWidth);
    }

    [Fact]
    public void AppConfig_PersistsLoupePreferencesAndBackfillsLegacyMissingJsonFields()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_LoupeCfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            // 1. 旧版 JSON 缺失 loupeZoomFactor 与 toolStyles.loupe 时必须平滑补全默认值 (2.0f + Blue)
            File.WriteAllText(configPath, """
                {
                  "schemaVersion": 1,
                  "annotation": {
                    "colorHex": "#EF4444",
                    "sizePreset": "Medium",
                    "toolStyles": {
                      "shape": { "colorHex": "#22C55E", "sizePreset": "Large" }
                    }
                  }
                }
                """);

            AppConfigLoadResult legacyLoaded = store.Load();
            Assert.True(legacyLoaded.LoadedFromDisk);
            Assert.Equal(2.0f, legacyLoaded.Config.Annotation.LoupeZoomFactor);
            Assert.Equal(AnnotationColor.Blue, legacyLoaded.Config.Annotation.GetEffectiveToolStyles().GetColor(AnnotationToolGroup.Loupe));

            // 2. 保存自定义放大镜倍率 (3.0f) 与镜环颜色 (Green) 往返精确保持
            AnnotationToolStyleSet customStyles = AnnotationToolStyleSet.Default with
            {
                Loupe = new AnnotationToolStyle(AnnotationColor.Green, AnnotationSizePreset.Medium)
            };
            AppConfig updated = legacyLoaded.Config with
            {
                Annotation = legacyLoaded.Config.Annotation with
                {
                    LoupeZoomFactor = 3.0f,
                    ToolStyles = AnnotationToolStylesPreferences.FromToolStyleSet(customStyles)
                }
            };
            store.Save(updated);

            AppConfigLoadResult reloaded = store.Load();
            Assert.Equal(3.0f, reloaded.Config.Annotation.LoupeZoomFactor);
            Assert.Equal(AnnotationColor.Green, reloaded.Config.Annotation.GetEffectiveToolStyles().GetColor(AnnotationToolGroup.Loupe));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
