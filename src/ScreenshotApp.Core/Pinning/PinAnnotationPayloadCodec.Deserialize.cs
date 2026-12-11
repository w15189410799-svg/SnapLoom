using System.Text.Json;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 贴图工作台快照矢量标注严格容错反序列化扩展（partial class）：
/// 永不抛异常，单条损坏安全跳过并保留其余合法标注，严格校验类型、有限正数、点数边界与容量上限。
/// </summary>
public static partial class PinAnnotationPayloadCodec
{
    public static IReadOnlyList<AnnotationItem> Deserialize(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } root)
        {
            return [];
        }

        try
        {
            if (!TryReadInt32Property(root, "version", out int version) || version != CurrentPayloadVersion)
            {
                return [];
            }

            if (!root.TryGetProperty("items", out JsonElement itemsElement) ||
                itemsElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            int declaredLength = itemsElement.GetArrayLength();
            if (declaredLength == 0)
            {
                return [];
            }

            List<AnnotationItem> result = new(Math.Min(declaredLength, MaxAnnotationCount));
            foreach (JsonElement element in itemsElement.EnumerateArray())
            {
                if (result.Count >= MaxAnnotationCount)
                {
                    break;
                }

                if (TryDeserializeItem(element, out AnnotationItem? item) && item is not null)
                {
                    result.Add(item);
                }
            }

            return result.Count == 0 ? [] : result.ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            return [];
        }
    }

    private static bool TryDeserializeItem(JsonElement element, out AnnotationItem? item)
    {
        item = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!element.TryGetProperty("kind", out JsonElement kindProp) || kindProp.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? kind = kindProp.GetString();
        if (string.IsNullOrWhiteSpace(kind))
        {
            return false;
        }

        switch (kind)
        {
            case KindRectangle:
            case KindRoundedRectangle:
            case KindEllipse:
                return TryReadShape(element, kind, out item);

            case KindArrow:
                if (!TryReadPoints(element, "points", minPoints: 2, out PixelPoint[]? arrowPts) ||
                    !TryReadColor(element, "color", out AnnotationColor arrowColor) ||
                    !TryReadPositiveFloat(element, "strokeWidth", out float arrowStroke))
                {
                    return false;
                }

                item = new ArrowAnnotation(arrowPts!, arrowColor, arrowStroke);
                return true;

            case KindLine:
                if (!TryReadPoints(element, "points", minPoints: 2, out PixelPoint[]? linePts) ||
                    !TryReadColor(element, "color", out AnnotationColor lineColor) ||
                    !TryReadPositiveFloat(element, "strokeWidth", out float lineStroke))
                {
                    return false;
                }

                item = new LineAnnotation(linePts!, lineColor, lineStroke);
                return true;

            case KindPen:
                if (!TryReadPoints(element, "points", minPoints: 1, out PixelPoint[]? penPts) ||
                    !TryReadColor(element, "color", out AnnotationColor penColor) ||
                    !TryReadPositiveFloat(element, "strokeWidth", out float penStroke))
                {
                    return false;
                }

                item = new PenAnnotation(penPts!, penColor, penStroke);
                return true;

            case KindHighlighter:
                if (!TryReadPoints(element, "points", minPoints: 1, out PixelPoint[]? hlPts) ||
                    !TryReadColor(element, "color", out AnnotationColor hlColor) ||
                    !TryReadPositiveFloat(element, "strokeWidth", out float hlStroke))
                {
                    return false;
                }

                item = new HighlighterAnnotation(hlPts!, hlColor, hlStroke);
                return true;

            case KindHighlighterRect:
                if (!TryReadRect(element, "bounds", out PixelRect hlRect) ||
                    !TryReadColor(element, "color", out AnnotationColor hlRectColor))
                {
                    return false;
                }

                item = new HighlighterRectAnnotation(hlRect, hlRectColor);
                return true;

            case KindMosaic:
                if (!TryReadPoints(element, "points", minPoints: 1, out PixelPoint[]? mosaicPts) ||
                    !TryReadPositiveFloat(element, "brushRadius", out float mosaicRadius) ||
                    !TryReadPositiveInt32(element, "blockSize", out int mosaicBlockSize))
                {
                    return false;
                }

                item = new MosaicAnnotation(mosaicPts!, mosaicRadius, mosaicBlockSize);
                return true;

            case KindMosaicRect:
                return TryReadMosaicRect(element, out item);

            case KindText:
                return TryReadText(element, out item);

            case KindEraser:
                if (!TryReadPoints(element, "points", minPoints: 1, out PixelPoint[]? eraserPts) ||
                    !TryReadPositiveFloat(element, "brushRadius", out float eraserRadius))
                {
                    return false;
                }

                item = new EraserAnnotation(eraserPts!, eraserRadius);
                return true;

            case KindEraserRect:
                if (!TryReadRect(element, "bounds", out PixelRect eraserRect))
                {
                    return false;
                }

                item = new EraserRectAnnotation(eraserRect);
                return true;

            case KindStep:
                return TryReadStep(element, out item);

            case KindSpotlight:
                return TryReadSpotlight(element, out item);

            case KindLoupe:
                return TryReadLoupe(element, out item);

            default:
                return false;
        }
    }

    private static bool TryReadShape(JsonElement element, string kind, out AnnotationItem? item)
    {
        item = null;
        if (!TryReadRect(element, "bounds", out PixelRect bounds) ||
            !TryReadColor(element, "color", out AnnotationColor color) ||
            !TryReadPositiveFloat(element, "strokeWidth", out float strokeWidth) ||
            !TryReadFillMode(element, out AnnotationShapeFillMode fillMode))
        {
            return false;
        }

        item = kind switch
        {
            KindRoundedRectangle => new RoundedRectangleAnnotation(bounds, color, strokeWidth, fillMode),
            KindEllipse => new EllipseAnnotation(bounds, color, strokeWidth, fillMode),
            _ => new RectangleAnnotation(bounds, color, strokeWidth, fillMode)
        };
        return true;
    }

    private static bool TryReadMosaicRect(JsonElement element, out AnnotationItem? item)
    {
        item = null;
        if (!TryReadRect(element, "bounds", out PixelRect bounds) ||
            !TryReadPositiveInt32(element, "blockSize", out int blockSize))
        {
            return false;
        }

        bool isAutoRedacted = false;
        if (element.TryGetProperty("isAutoRedacted", out JsonElement autoProp))
        {
            if (autoProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return false;
            }

            isAutoRedacted = autoProp.GetBoolean();
        }

        string? label = null;
        if (element.TryGetProperty("autoRedactionLabel", out JsonElement labelProp) &&
            labelProp.ValueKind != JsonValueKind.Null)
        {
            if (labelProp.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            string? rawLabel = labelProp.GetString();
            if (!string.IsNullOrEmpty(rawLabel))
            {
                label = rawLabel.Length > 256 ? rawLabel[..256] : rawLabel;
            }
        }

        item = new MosaicRectAnnotation(bounds, blockSize, isAutoRedacted, label);
        return true;
    }

    private static bool TryReadText(JsonElement element, out AnnotationItem? item)
    {
        item = null;
        if (!TryReadPoint(element, "anchor", out PixelPoint anchor) ||
            !element.TryGetProperty("text", out JsonElement textProp) ||
            textProp.ValueKind != JsonValueKind.String ||
            !TryReadColor(element, "color", out AnnotationColor color) ||
            !TryReadPositiveFloat(element, "fontSize", out float fontSize))
        {
            return false;
        }

        string? text = textProp.GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength)
        {
            return false;
        }

        string fontFamily = AnnotationStyleMetrics.DefaultTextFontFamily;
        if (element.TryGetProperty("fontFamily", out JsonElement fontProp) &&
            fontProp.ValueKind != JsonValueKind.Null)
        {
            if (fontProp.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            string? rawFont = fontProp.GetString();
            if (!string.IsNullOrWhiteSpace(rawFont))
            {
                fontFamily = rawFont.Length > 128 ? rawFont[..128] : rawFont;
            }
        }

        item = new TextAnnotation(anchor, text, color, fontSize, fontFamily);
        return true;
    }

    private static bool TryReadStep(JsonElement element, out AnnotationItem? item)
    {
        item = null;
        if (!TryReadPoint(element, "center", out PixelPoint center) ||
            !TryReadInt32Property(element, "number", out int number) ||
            number is < StepAnnotation.MinStepNumber or > StepAnnotation.MaxStepNumber ||
            !TryReadColor(element, "color", out AnnotationColor color) ||
            !TryReadPositiveFloat(element, "radius", out float radius))
        {
            return false;
        }

        PixelPoint? tailTip = null;
        if (element.TryGetProperty("tailTip", out JsonElement tailProp) &&
            tailProp.ValueKind != JsonValueKind.Null)
        {
            if (!TryReadPoint(element, "tailTip", out PixelPoint parsedTip))
            {
                return false;
            }

            if (AnnotationExplainerMath.HasVisibleTail(center, radius, parsedTip))
            {
                tailTip = parsedTip;
            }
        }

        item = new StepAnnotation(center, number, color, radius, tailTip);
        return true;
    }

    private static bool TryReadSpotlight(JsonElement element, out AnnotationItem? item)
    {
        item = null;
        if (!TryReadRect(element, "bounds", out PixelRect bounds) ||
            !element.TryGetProperty("shape", out JsonElement shapeProp) ||
            shapeProp.ValueKind != JsonValueKind.String ||
            !TryReadInt32Property(element, "dimAlpha", out int rawDimAlpha) ||
            rawDimAlpha is < 1 or > 255)
        {
            return false;
        }

        string? rawShape = shapeProp.GetString();
        if (string.IsNullOrWhiteSpace(rawShape) ||
            !Enum.TryParse(rawShape, ignoreCase: true, out AnnotationSpotlightShape shape) ||
            !Enum.IsDefined(shape))
        {
            return false;
        }

        item = new SpotlightAnnotation(bounds, shape, (byte)rawDimAlpha);
        return true;
    }

    private static bool TryReadLoupe(JsonElement element, out AnnotationItem? item)
    {
        item = null;
        if (!TryReadPoint(element, "lensCenter", out PixelPoint lensCenter) ||
            !TryReadPoint(element, "sourceCenter", out PixelPoint sourceCenter) ||
            !TryReadPositiveFloat(element, "radius", out float radius) ||
            radius < LoupeAnnotation.MinRadius ||
            radius > LoupeAnnotation.MaxRadius ||
            !TryReadPositiveFloat(element, "zoomFactor", out float zoomFactor) ||
            zoomFactor < LoupeAnnotation.MinZoomFactor ||
            zoomFactor > LoupeAnnotation.MaxZoomFactor ||
            !TryReadColor(element, "borderColor", out AnnotationColor borderColor) ||
            !TryReadPositiveFloat(element, "borderWidth", out float borderWidth) ||
            borderWidth < LoupeAnnotation.MinBorderWidth ||
            borderWidth > LoupeAnnotation.MaxBorderWidth)
        {
            return false;
        }

        item = new LoupeAnnotation(lensCenter, sourceCenter, radius, zoomFactor, borderColor, borderWidth);
        return true;
    }
}
