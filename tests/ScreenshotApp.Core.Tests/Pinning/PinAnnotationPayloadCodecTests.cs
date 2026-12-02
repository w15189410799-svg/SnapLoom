using System.Text;
using System.Text.Json;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinAnnotationPayloadCodecTests
{
    [Fact]
    public void Serialize_EmptyOrNull_ReturnsNull()
    {
        Assert.Null(PinAnnotationPayloadCodec.Serialize(null));
        Assert.Null(PinAnnotationPayloadCodec.Serialize([]));
        Assert.Empty(PinAnnotationPayloadCodec.Deserialize(null));
    }

    [Fact]
    public void RoundTrip_All13AnnotationTypes_PreservesExactDataAndMetadata()
    {
        AnnotationItem[] original =
        [
            new RectangleAnnotation(new PixelRect(10, 20, 80, 50), AnnotationColor.Red, 3.5f, AnnotationShapeFillMode.Stroke),
            new RoundedRectangleAnnotation(new PixelRect(30, 40, 90, 60), AnnotationColor.Amber, 4f, AnnotationShapeFillMode.Fill),
            new EllipseAnnotation(new PixelRect(50, 60, 70, 40), AnnotationColor.Green, 5f, AnnotationShapeFillMode.Stroke),
            new ArrowAnnotation([new PixelPoint(5, 5), new PixelPoint(40, 25), new PixelPoint(90, 15)], AnnotationColor.Blue, 4.5f),
            new LineAnnotation([new PixelPoint(12, 18), new PixelPoint(110, 75)], AnnotationColor.White, 2.5f),
            new PenAnnotation([new PixelPoint(1, 2), new PixelPoint(3, 4), new PixelPoint(6, 9)], AnnotationColor.Black, 3f),
            new HighlighterAnnotation([new PixelPoint(10, 10), new PixelPoint(60, 10)], AnnotationStyleMetrics.WithHighlighterAlpha(AnnotationColor.Amber), 22f),
            new HighlighterRectAnnotation(new PixelRect(15, 25, 45, 20), AnnotationStyleMetrics.WithHighlighterAlpha(AnnotationColor.Green)),
            new MosaicAnnotation([new PixelPoint(22, 33), new PixelPoint(28, 39)], 18f, 12),
            new MosaicRectAnnotation(new PixelRect(40, 50, 66, 22), 14, IsAutoRedacted: true, AutoRedactionLabel: "API 密钥"),
            new TextAnnotation(new PixelPoint(18, 28), "中文批注\nLine 2", AnnotationColor.Blue, 26f, "Consolas"),
            new EraserAnnotation([new PixelPoint(5, 6), new PixelPoint(15, 16)], 20f),
            new EraserRectAnnotation(new PixelRect(70, 80, 30, 25))
        ];

        JsonElement? payload = PinAnnotationPayloadCodec.Serialize(original);
        Assert.NotNull(payload);

        // 模拟真实磁盘 JSON 持久化再解析往返
        string rawJson = payload.Value.GetRawText();
        using JsonDocument reparsed = JsonDocument.Parse(rawJson);
        IReadOnlyList<AnnotationItem> restored = PinAnnotationPayloadCodec.Deserialize(reparsed.RootElement);

        Assert.Equal(13, restored.Count);
        Assert.Equal(original[0], restored[0]);
        Assert.Equal(original[1], restored[1]);
        Assert.Equal(original[2], restored[2]);
        Assert.Equal(original[3], restored[3]);
        Assert.Equal(original[4], restored[4]);

        PenAnnotation pOrig = (PenAnnotation)original[5];
        PenAnnotation pRest = Assert.IsType<PenAnnotation>(restored[5]);
        Assert.Equal(pOrig.Points, pRest.Points);
        Assert.Equal(pOrig.Color, pRest.Color);
        Assert.Equal(pOrig.StrokeWidth, pRest.StrokeWidth);

        HighlighterAnnotation hOrig = (HighlighterAnnotation)original[6];
        HighlighterAnnotation hRest = Assert.IsType<HighlighterAnnotation>(restored[6]);
        Assert.Equal(hOrig.Points, hRest.Points);
        Assert.Equal(hOrig.Color, hRest.Color);
        Assert.Equal(hOrig.StrokeWidth, hRest.StrokeWidth);

        Assert.Equal(original[7], restored[7]);

        MosaicAnnotation mOrig = (MosaicAnnotation)original[8];
        MosaicAnnotation mRest = Assert.IsType<MosaicAnnotation>(restored[8]);
        Assert.Equal(mOrig.Points, mRest.Points);
        Assert.Equal(mOrig.BrushRadius, mRest.BrushRadius);
        Assert.Equal(mOrig.BlockSize, mRest.BlockSize);

        MosaicRectAnnotation mrRest = Assert.IsType<MosaicRectAnnotation>(restored[9]);
        Assert.Equal(original[9], mrRest);
        Assert.True(mrRest.IsAutoRedacted);
        Assert.Equal("API 密钥", mrRest.AutoRedactionLabel);

        Assert.Equal(original[10], restored[10]);

        EraserAnnotation eOrig = (EraserAnnotation)original[11];
        EraserAnnotation eRest = Assert.IsType<EraserAnnotation>(restored[11]);
        Assert.Equal(eOrig.Points, eRest.Points);
        Assert.Equal(eOrig.BrushRadius, eRest.BrushRadius);

        Assert.Equal(original[12], restored[12]);
    }

    [Fact]
    public void Deserialize_CorruptedTopLevelPayloads_NeverThrowsAndReturnsEmpty()
    {
        string[] malformedTopLevel =
        [
            "null",
            "[]",
            "123",
            "\"corrupt\"",
            "{}",
            """{"version":2,"items":[]}""",
            """{"version":"1","items":[]}""",
            """{"version":1,"items":"not-an-array"}"""
        ];

        foreach (string json in malformedTopLevel)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            IReadOnlyList<AnnotationItem> result = PinAnnotationPayloadCodec.Deserialize(doc.RootElement);
            Assert.Empty(result);
        }
    }

    [Fact]
    public void Deserialize_SkipsCorruptedEntriesAndPreservesValidSiblings()
    {
        const string mixedJson = """
        {
          "version": 1,
          "items": [
            { "kind": "unknownTool", "bounds": [0, 0, 10, 10] },
            { "kind": "rectangle", "bounds": [10, 20, 0, 30], "color": [255, 0, 0, 255], "strokeWidth": 3, "fillMode": "Stroke" },
            { "kind": "rectangle", "bounds": [10, 20, 40, 30], "color": [255, 0, 0, 255], "strokeWidth": -2, "fillMode": "Stroke" },
            { "kind": "rectangle", "bounds": [10, 20, 40, 30], "color": [255, 0, 0, 255], "strokeWidth": 4, "fillMode": "InvalidMode" },
            { "kind": "rectangle", "bounds": [10, 20, 40, 30], "color": [300, 0, 0, 255], "strokeWidth": 4, "fillMode": "Stroke" },
            { "kind": "rectangle", "bounds": [2147483640, 0, 100, 10], "color": [255, 0, 0, 255], "strokeWidth": 4, "fillMode": "Stroke" },
            { "kind": "arrow", "points": [10, 20], "color": [0, 0, 255, 255], "strokeWidth": 3 },
            { "kind": "line", "points": [10, 20, 30], "color": [0, 0, 255, 255], "strokeWidth": 3 },
            { "kind": "pen", "points": [], "color": [0, 0, 0, 255], "strokeWidth": 3 },
            { "kind": "mosaicRect", "bounds": [5, 5, 20, 20], "blockSize": 0 },
            { "kind": "text", "anchor": [10, 10], "text": "   ", "color": [255, 255, 255, 255], "fontSize": 20 },
            { "kind": "text", "anchor": [10, 10], "text": "ok", "color": [255, 255, 255, 255], "fontSize": "NaN" },
            { "kind": "rectangle", "bounds": [15, 25, 50, 40], "color": [239, 68, 68, 255], "strokeWidth": 4, "fillMode": "Stroke" },
            { "kind": "text", "anchor": [30, 40], "text": "保留有效标注", "color": [0, 168, 255, 255], "fontSize": 22 }
          ]
        }
        """;

        using JsonDocument doc = JsonDocument.Parse(mixedJson);
        IReadOnlyList<AnnotationItem> result = PinAnnotationPayloadCodec.Deserialize(doc.RootElement);

        Assert.Equal(2, result.Count);
        Assert.IsType<RectangleAnnotation>(result[0]);
        TextAnnotation text = Assert.IsType<TextAnnotation>(result[1]);
        Assert.Equal("保留有效标注", text.Text);
        Assert.Equal(AnnotationStyleMetrics.DefaultTextFontFamily, text.FontFamily);
    }

    [Fact]
    public void Deserialize_EnforcesOomGuardsForMaxItemsAndMaxStrokePoints()
    {
        // 1. 超过 2000 条标注时安全截断至 2000 条
        StringBuilder manyItems = new();
        manyItems.Append("""{"version":1,"items":[""");
        for (int i = 0; i < PinAnnotationPayloadCodec.MaxAnnotationCount + 25; i++)
        {
            if (i > 0)
            {
                manyItems.Append(',');
            }

            manyItems.Append("""{"kind":"eraserRect","bounds":[1,1,4,4]}""");
        }

        manyItems.Append("]}");

        using (JsonDocument doc = JsonDocument.Parse(manyItems.ToString()))
        {
            IReadOnlyList<AnnotationItem> parsed = PinAnnotationPayloadCodec.Deserialize(doc.RootElement);
            Assert.Equal(PinAnnotationPayloadCodec.MaxAnnotationCount, parsed.Count);
        }

        // 2. 单笔划超过 50000 个点时直接跳过拒绝，且保留后续合法条目
        StringBuilder hugeStroke = new();
        hugeStroke.Append("""{"version":1,"items":[{"kind":"pen","color":[255,0,0,255],"strokeWidth":3,"points":[""");
        int overLimitPoints = PinAnnotationPayloadCodec.MaxStrokePointCount + 2;
        for (int i = 0; i < overLimitPoints; i++)
        {
            if (i > 0)
            {
                hugeStroke.Append(',');
            }

            hugeStroke.Append("1,2");
        }

        hugeStroke.Append("""]},{"kind":"eraserRect","bounds":[2,3,10,12]}]}""");

        using (JsonDocument doc = JsonDocument.Parse(hugeStroke.ToString()))
        {
            IReadOnlyList<AnnotationItem> parsed = PinAnnotationPayloadCodec.Deserialize(doc.RootElement);
            EraserRectAnnotation survivor = Assert.IsType<EraserRectAnnotation>(Assert.Single(parsed));
            Assert.Equal(new PixelRect(2, 3, 10, 12), survivor.Bounds);
        }
    }
}
