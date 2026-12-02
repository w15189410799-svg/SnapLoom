using System.Text.Json;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 贴图快照矢量标注编解码器的底层 JSON 原始字段校验读取辅助（partial class）。
/// </summary>
public static partial class PinAnnotationPayloadCodec
{
    private static bool TryReadFillMode(JsonElement element, out AnnotationShapeFillMode fillMode)
    {
        fillMode = AnnotationShapeFillMode.Stroke;
        if (!element.TryGetProperty("fillMode", out JsonElement prop))
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw) ||
            !Enum.TryParse(raw, ignoreCase: true, out AnnotationShapeFillMode parsed) ||
            !Enum.IsDefined(parsed))
        {
            return false;
        }

        fillMode = parsed;
        return true;
    }

    private static bool TryReadRect(JsonElement element, string name, out PixelRect rect)
    {
        rect = PixelRect.Empty;
        if (!element.TryGetProperty(name, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.Array ||
            prop.GetArrayLength() != 4)
        {
            return false;
        }

        if (!prop[0].TryGetInt32(out int x) ||
            !prop[1].TryGetInt32(out int y) ||
            !prop[2].TryGetInt32(out int width) ||
            !prop[3].TryGetInt32(out int height))
        {
            return false;
        }

        if (width <= 0 || height <= 0 ||
            (long)x + width > int.MaxValue ||
            (long)y + height > int.MaxValue)
        {
            return false;
        }

        rect = new PixelRect(x, y, width, height);
        return true;
    }

    private static bool TryReadPoint(JsonElement element, string name, out PixelPoint point)
    {
        point = default;
        if (!element.TryGetProperty(name, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.Array ||
            prop.GetArrayLength() != 2)
        {
            return false;
        }

        if (!prop[0].TryGetInt32(out int x) || !prop[1].TryGetInt32(out int y))
        {
            return false;
        }

        point = new PixelPoint(x, y);
        return true;
    }

    private static bool TryReadPoints(JsonElement element, string name, int minPoints, out PixelPoint[]? points)
    {
        points = null;
        if (!element.TryGetProperty(name, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        int rawLen = prop.GetArrayLength();
        if ((rawLen & 1) != 0)
        {
            return false;
        }

        int pointCount = rawLen / 2;
        if (pointCount < minPoints || pointCount > MaxStrokePointCount)
        {
            return false;
        }

        PixelPoint[] parsed = new PixelPoint[pointCount];
        int index = 0;
        int pendingX = 0;
        bool hasX = false;

        foreach (JsonElement coord in prop.EnumerateArray())
        {
            if (coord.ValueKind != JsonValueKind.Number || !coord.TryGetInt32(out int value))
            {
                return false;
            }

            if (!hasX)
            {
                pendingX = value;
                hasX = true;
            }
            else
            {
                parsed[index++] = new PixelPoint(pendingX, value);
                hasX = false;
            }
        }

        if (index != pointCount)
        {
            return false;
        }

        points = parsed;
        return true;
    }

    private static bool TryReadColor(JsonElement element, string name, out AnnotationColor color)
    {
        color = default;
        if (!element.TryGetProperty(name, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.Array ||
            prop.GetArrayLength() != 4)
        {
            return false;
        }

        if (!TryReadByteElement(prop[0], out byte r) ||
            !TryReadByteElement(prop[1], out byte g) ||
            !TryReadByteElement(prop[2], out byte b) ||
            !TryReadByteElement(prop[3], out byte a))
        {
            return false;
        }

        color = new AnnotationColor(r, g, b, a);
        return true;
    }

    private static bool TryReadByteElement(JsonElement element, out byte value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number ||
            !element.TryGetInt32(out int raw) ||
            raw is < 0 or > 255)
        {
            return false;
        }

        value = (byte)raw;
        return true;
    }

    private static bool TryReadPositiveFloat(JsonElement element, string name, out float value)
    {
        value = 0f;
        if (!element.TryGetProperty(name, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.Number ||
            !prop.TryGetSingle(out float parsed) ||
            !IsPositiveFinite(parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryReadPositiveInt32(JsonElement element, string name, out int value)
    {
        value = 0;
        if (!TryReadInt32Property(element, name, out int parsed) || parsed <= 0)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryReadInt32Property(JsonElement element, string name, out int value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.Number ||
            !prop.TryGetInt32(out int parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }
}
