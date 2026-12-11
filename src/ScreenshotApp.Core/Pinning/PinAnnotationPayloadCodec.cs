using System.Buffers;
using System.Text.Json;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 贴图工作台快照矢量标注编解码器（对接 PinWorkspaceSnapshotItem.AnnotationsPayload，纯 Core 零平台依赖）：
/// - 空标注栈返回 null 保持 100% 向后兼容；
/// - 完整覆盖全部 13 种矢量标注子类型及自动脱敏标记、填充模式与字体属性；
/// - 严格执行 2000 条/图、50000 点/笔划防 OOM 守卫与永不抛异常的容错反序列化。
/// </summary>
public static partial class PinAnnotationPayloadCodec
{
    public const int CurrentPayloadVersion = 1;
    public const int MaxAnnotationCount = 2000;
    public const int MaxStrokePointCount = 50000;
    public const int MaxTextLength = 100_000;

    private const string KindRectangle = "rectangle";
    private const string KindRoundedRectangle = "roundedRectangle";
    private const string KindEllipse = "ellipse";
    private const string KindArrow = "arrow";
    private const string KindLine = "line";
    private const string KindPen = "pen";
    private const string KindHighlighter = "highlighter";
    private const string KindHighlighterRect = "highlighterRect";
    private const string KindMosaic = "mosaic";
    private const string KindMosaicRect = "mosaicRect";
    private const string KindText = "text";
    private const string KindEraser = "eraser";
    private const string KindEraserRect = "eraserRect";
    private const string KindStep = "step";
    private const string KindSpotlight = "spotlight";
    private const string KindLoupe = "loupe";

    public static JsonElement? Serialize(IReadOnlyList<AnnotationItem>? annotations)
    {
        if (annotations is null || annotations.Count == 0)
        {
            return null;
        }

        ArrayBufferWriter<byte> buffer = new();
        int writtenCount = 0;

        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", CurrentPayloadVersion);
            writer.WritePropertyName("items");
            writer.WriteStartArray();

            for (int i = 0; i < annotations.Count && writtenCount < MaxAnnotationCount; i++)
            {
                if (annotations[i] is { } item && TryWriteAnnotationItem(writer, item))
                {
                    writtenCount++;
                }
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (writtenCount == 0)
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static bool TryWriteAnnotationItem(Utf8JsonWriter writer, AnnotationItem item)
    {
        switch (item)
        {
            case RectangleAnnotation rect:
                return TryWriteShape(writer, KindRectangle, rect);

            case RoundedRectangleAnnotation rounded:
                return TryWriteShape(writer, KindRoundedRectangle, rounded);

            case EllipseAnnotation ellipse:
                return TryWriteShape(writer, KindEllipse, ellipse);

            case ArrowAnnotation arrow:
                return TryWriteColoredStroke(writer, KindArrow, arrow.Points, arrow.Color, arrow.StrokeWidth, minPoints: 2);

            case LineAnnotation line:
                return TryWriteColoredStroke(writer, KindLine, line.Points, line.Color, line.StrokeWidth, minPoints: 2);

            case PenAnnotation pen:
                return TryWriteColoredStroke(writer, KindPen, pen.Points, pen.Color, pen.StrokeWidth, minPoints: 1);

            case HighlighterAnnotation highlighter:
                return TryWriteColoredStroke(writer, KindHighlighter, highlighter.Points, highlighter.Color, highlighter.StrokeWidth, minPoints: 1);

            case HighlighterRectAnnotation highlighterRect:
                if (highlighterRect.Bounds.IsEmpty)
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindHighlighterRect);
                WriteRect(writer, "bounds", highlighterRect.Bounds);
                WriteColor(writer, "color", highlighterRect.Color);
                writer.WriteEndObject();
                return true;

            case MosaicAnnotation mosaic:
                if (mosaic.Points is null || mosaic.Points.Count < 1 || mosaic.Points.Count > MaxStrokePointCount ||
                    !IsPositiveFinite(mosaic.BrushRadius) || mosaic.BlockSize <= 0)
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindMosaic);
                WritePoints(writer, "points", mosaic.Points);
                writer.WriteNumber("brushRadius", mosaic.BrushRadius);
                writer.WriteNumber("blockSize", mosaic.BlockSize);
                writer.WriteEndObject();
                return true;

            case MosaicRectAnnotation mosaicRect:
                if (mosaicRect.Bounds.IsEmpty || mosaicRect.BlockSize <= 0)
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindMosaicRect);
                WriteRect(writer, "bounds", mosaicRect.Bounds);
                writer.WriteNumber("blockSize", mosaicRect.BlockSize);
                if (mosaicRect.IsAutoRedacted)
                {
                    writer.WriteBoolean("isAutoRedacted", true);
                }

                if (!string.IsNullOrEmpty(mosaicRect.AutoRedactionLabel))
                {
                    writer.WriteString("autoRedactionLabel", mosaicRect.AutoRedactionLabel);
                }

                writer.WriteEndObject();
                return true;

            case TextAnnotation text:
                if (string.IsNullOrWhiteSpace(text.Text) || !IsPositiveFinite(text.FontSize))
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindText);
                WritePoint(writer, "anchor", text.Anchor);
                writer.WriteString("text", text.Text);
                WriteColor(writer, "color", text.Color);
                writer.WriteNumber("fontSize", text.FontSize);
                string fontFamily = string.IsNullOrWhiteSpace(text.FontFamily)
                    ? AnnotationStyleMetrics.DefaultTextFontFamily
                    : text.FontFamily;
                writer.WriteString("fontFamily", fontFamily);
                writer.WriteEndObject();
                return true;

            case EraserAnnotation eraser:
                if (eraser.Points is null || eraser.Points.Count < 1 || eraser.Points.Count > MaxStrokePointCount ||
                    !IsPositiveFinite(eraser.BrushRadius))
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindEraser);
                WritePoints(writer, "points", eraser.Points);
                writer.WriteNumber("brushRadius", eraser.BrushRadius);
                writer.WriteEndObject();
                return true;

            case EraserRectAnnotation eraserRect:
                if (eraserRect.Bounds.IsEmpty)
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindEraserRect);
                WriteRect(writer, "bounds", eraserRect.Bounds);
                writer.WriteEndObject();
                return true;

            case StepAnnotation step:
                if (step.Number is < StepAnnotation.MinStepNumber or > StepAnnotation.MaxStepNumber ||
                    !IsPositiveFinite(step.Radius))
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindStep);
                WritePoint(writer, "center", step.Center);
                writer.WriteNumber("number", step.Number);
                WriteColor(writer, "color", step.Color);
                writer.WriteNumber("radius", step.Radius);
                if (step.TailTip is { } tailTip && AnnotationExplainerMath.HasVisibleTail(step.Center, step.Radius, tailTip))
                {
                    WritePoint(writer, "tailTip", tailTip);
                }

                writer.WriteEndObject();
                return true;

            case SpotlightAnnotation spotlight:
                if (spotlight.Bounds.IsEmpty || !Enum.IsDefined(spotlight.Shape) || spotlight.DimAlpha == 0)
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindSpotlight);
                WriteRect(writer, "bounds", spotlight.Bounds);
                writer.WriteString("shape", spotlight.Shape.ToString());
                writer.WriteNumber("dimAlpha", spotlight.DimAlpha);
                writer.WriteEndObject();
                return true;

            case LoupeAnnotation loupe:
                if (!IsPositiveFinite(loupe.Radius) ||
                    loupe.Radius < LoupeAnnotation.MinRadius ||
                    loupe.Radius > LoupeAnnotation.MaxRadius ||
                    !IsPositiveFinite(loupe.ZoomFactor) ||
                    loupe.ZoomFactor < LoupeAnnotation.MinZoomFactor ||
                    loupe.ZoomFactor > LoupeAnnotation.MaxZoomFactor ||
                    !IsPositiveFinite(loupe.BorderWidth) ||
                    loupe.BorderWidth < LoupeAnnotation.MinBorderWidth ||
                    loupe.BorderWidth > LoupeAnnotation.MaxBorderWidth)
                {
                    return false;
                }

                writer.WriteStartObject();
                writer.WriteString("kind", KindLoupe);
                WritePoint(writer, "lensCenter", loupe.LensCenter);
                WritePoint(writer, "sourceCenter", loupe.SourceCenter);
                writer.WriteNumber("radius", loupe.Radius);
                writer.WriteNumber("zoomFactor", loupe.ZoomFactor);
                WriteColor(writer, "borderColor", loupe.BorderColor);
                writer.WriteNumber("borderWidth", loupe.BorderWidth);
                writer.WriteEndObject();
                return true;

            default:
                return false;
        }
    }

    private static bool TryWriteShape(Utf8JsonWriter writer, string kind, ShapeAnnotation shape)
    {
        if (shape.Bounds.IsEmpty || !IsPositiveFinite(shape.StrokeWidth) || !Enum.IsDefined(shape.FillMode))
        {
            return false;
        }

        writer.WriteStartObject();
        writer.WriteString("kind", kind);
        WriteRect(writer, "bounds", shape.Bounds);
        WriteColor(writer, "color", shape.Color);
        writer.WriteNumber("strokeWidth", shape.StrokeWidth);
        writer.WriteString("fillMode", shape.FillMode.ToString());
        writer.WriteEndObject();
        return true;
    }

    private static bool TryWriteColoredStroke(
        Utf8JsonWriter writer,
        string kind,
        IReadOnlyList<PixelPoint>? points,
        AnnotationColor color,
        float strokeWidth,
        int minPoints)
    {
        if (points is null || points.Count < minPoints || points.Count > MaxStrokePointCount ||
            !IsPositiveFinite(strokeWidth))
        {
            return false;
        }

        writer.WriteStartObject();
        writer.WriteString("kind", kind);
        WritePoints(writer, "points", points);
        WriteColor(writer, "color", color);
        writer.WriteNumber("strokeWidth", strokeWidth);
        writer.WriteEndObject();
        return true;
    }

    private static void WriteRect(Utf8JsonWriter writer, string name, PixelRect rect)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        writer.WriteNumberValue(rect.X);
        writer.WriteNumberValue(rect.Y);
        writer.WriteNumberValue(rect.Width);
        writer.WriteNumberValue(rect.Height);
        writer.WriteEndArray();
    }

    private static void WritePoint(Utf8JsonWriter writer, string name, PixelPoint pt)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        writer.WriteNumberValue(pt.X);
        writer.WriteNumberValue(pt.Y);
        writer.WriteEndArray();
    }

    private static void WritePoints(Utf8JsonWriter writer, string name, IReadOnlyList<PixelPoint> points)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        for (int i = 0; i < points.Count; i++)
        {
            writer.WriteNumberValue(points[i].X);
            writer.WriteNumberValue(points[i].Y);
        }

        writer.WriteEndArray();
    }

    private static void WriteColor(Utf8JsonWriter writer, string name, AnnotationColor color)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        writer.WriteNumberValue(color.R);
        writer.WriteNumberValue(color.G);
        writer.WriteNumberValue(color.B);
        writer.WriteNumberValue(color.A);
        writer.WriteEndArray();
    }

    private static bool IsPositiveFinite(float value)
    {
        return float.IsFinite(value) && value > 0f;
    }
}
