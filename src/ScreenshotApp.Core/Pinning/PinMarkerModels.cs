using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace ScreenshotApp.Core.Pinning;

/// <summary>
/// 活贴图轻量边框色标（纯桌面组织元信息，绝不烘焙进输出图像像素）。
/// </summary>
public enum PinMarkerColor
{
    None = 0,
    Blue = 1,
    Green = 2,
    Amber = 3,
    Red = 4,
    Purple = 5,
    Cyan = 6
}

/// <summary>
/// 活贴图轻量标记模型（边框色标 + 序号 1..99 + 简短书签 ≤ 24 字符），支持 JSON 持久化。
/// </summary>
public sealed record PinMarker
{
    public const int MinNumber = 1;
    public const int MaxNumber = 99;
    public const int MaxBookmarkLength = 24;

    public static PinMarker Empty { get; } = new();

    public PinMarkerColor Color { get; init; } = PinMarkerColor.None;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Number { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Bookmark { get; init; }

    [JsonIgnore]
    public bool IsEmpty =>
        Color == PinMarkerColor.None &&
        Number is null &&
        string.IsNullOrWhiteSpace(Bookmark);

    /// <summary>
    /// 归一化非法色标枚举、越界序号（超出 [1, 99] 归 null）与书签（去控制符/首尾空白并 UTF-16 安全截断至 24 字符）。
    /// </summary>
    public PinMarker Normalize()
    {
        PinMarkerColor normalizedColor = Enum.IsDefined(Color)
            ? Color
            : PinMarkerColor.None;

        int? normalizedNumber = Number is >= MinNumber and <= MaxNumber
            ? Number
            : null;

        string? normalizedBookmark = NormalizeBookmark(Bookmark);

        if (normalizedColor == PinMarkerColor.None &&
            normalizedNumber is null &&
            normalizedBookmark is null)
        {
            return Empty;
        }

        if (normalizedColor == Color &&
            normalizedNumber == Number &&
            string.Equals(normalizedBookmark, Bookmark, StringComparison.Ordinal))
        {
            return this;
        }

        return new PinMarker
        {
            Color = normalizedColor,
            Number = normalizedNumber,
            Bookmark = normalizedBookmark
        };
    }

    /// <summary>
    /// 组合紧凑展示文案（如 "#1 · 主页面"、"#3"、"接口报错"；无序号无书签时返回空串）。
    /// </summary>
    public string FormatCompactLabel()
    {
        PinMarker normalized = Normalize();
        bool hasNumber = normalized.Number.HasValue;
        bool hasBookmark = !string.IsNullOrEmpty(normalized.Bookmark);

        if (hasNumber && hasBookmark)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "#{0} · {1}",
                normalized.Number!.Value,
                normalized.Bookmark);
        }

        if (hasNumber)
        {
            return string.Format(CultureInfo.InvariantCulture, "#{0}", normalized.Number!.Value);
        }

        return hasBookmark ? normalized.Bookmark! : string.Empty;
    }

    private static string? NormalizeBookmark(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        StringBuilder builder = new(Math.Min(raw.Length, MaxBookmarkLength + 8));
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (!char.IsControl(c))
            {
                builder.Append(c);
            }
        }

        string cleaned = builder.ToString().Trim();
        if (cleaned.Length == 0)
        {
            return null;
        }

        if (cleaned.Length > MaxBookmarkLength)
        {
            int length = MaxBookmarkLength;
            if (length > 0 && char.IsHighSurrogate(cleaned[length - 1]))
            {
                length--;
            }

            cleaned = cleaned[..length].TrimEnd();
            if (cleaned.Length == 0)
            {
                return null;
            }
        }

        return cleaned;
    }
}

/// <summary>
/// 活贴图轻量标记纯算法辅助（如自动分配最小未占用工作台序号）。
/// </summary>
public static class PinMarkerHelper
{
    /// <summary>
    /// 扫描当前工作台已有标记，分配最小未占用的正整数序号（1..99；若全部占满返回 99）。
    /// </summary>
    public static int AllocateNextNumber(IEnumerable<PinMarker?>? existingMarkers)
    {
        Span<bool> used = stackalloc bool[PinMarker.MaxNumber + 1];

        if (existingMarkers is not null)
        {
            foreach (PinMarker? marker in existingMarkers)
            {
                if (marker is null)
                {
                    continue;
                }

                int? number = marker.Normalize().Number;
                if (number is >= PinMarker.MinNumber and <= PinMarker.MaxNumber)
                {
                    used[number.Value] = true;
                }
            }
        }

        for (int candidate = PinMarker.MinNumber; candidate <= PinMarker.MaxNumber; candidate++)
        {
            if (!used[candidate])
            {
                return candidate;
            }
        }

        return PinMarker.MaxNumber;
    }
}
