using System.Text;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 轻量本地截屏历史库持久化偏好（纯 net8.0，与旧版 config.json 100% 向后兼容）。
/// </summary>
public sealed record HistoryPreferences
{
    public const bool DefaultEnabled = true;
    public const int DefaultMaxItems = 100;
    public const int MinMaxItems = 20;
    public const int MaxMaxItems = 500;
    public const int DefaultMaxTotalMegabytes = 150;
    public const int MinMaxTotalMegabytes = 50;
    public const int MaxMaxTotalMegabytes = 1000;
    public const bool DefaultSkipSensitiveWindows = true;
    public const int MaxExcludedProcessCount = 128;
    public const int MaxProcessNameLength = 128;

    public bool Enabled { get; init; } = DefaultEnabled;

    public int MaxItems { get; init; } = DefaultMaxItems;

    public int MaxTotalMegabytes { get; init; } = DefaultMaxTotalMegabytes;

    public bool SkipSensitiveWindows { get; init; } = DefaultSkipSensitiveWindows;

    public IReadOnlyList<string> ExcludedProcessNames { get; init; } = [];

    public bool HasShownFirstCaptureNotice { get; init; }

    /// <summary>
    /// 可选全局历史窗口唤起热键；默认 null 表示未绑定（零系统抢键风险）。
    /// </summary>
    public HotkeyConfig? OpenHistoryHotkey { get; init; }

    public long GetMaxTotalBytes()
    {
        int clampedMb = Math.Clamp(MaxTotalMegabytes, MinMaxTotalMegabytes, MaxMaxTotalMegabytes);
        return clampedMb * 1024L * 1024L;
    }

    public HistoryPreferences Normalize()
    {
        return new HistoryPreferences
        {
            Enabled = Enabled,
            MaxItems = Math.Clamp(MaxItems, MinMaxItems, MaxMaxItems),
            MaxTotalMegabytes = Math.Clamp(MaxTotalMegabytes, MinMaxTotalMegabytes, MaxMaxTotalMegabytes),
            SkipSensitiveWindows = SkipSensitiveWindows,
            ExcludedProcessNames = NormalizeExcludedProcessNames(ExcludedProcessNames),
            HasShownFirstCaptureNotice = HasShownFirstCaptureNotice,
            OpenHistoryHotkey = NormalizeOptionalOpenHistoryHotkey(OpenHistoryHotkey)
        };
    }

    public static string NormalizeProcessFileName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        StringBuilder sb = new(rawName.Length);
        for (int i = 0; i < rawName.Length; i++)
        {
            char c = rawName[i];
            if (char.IsControl(c) || c == '\u200B' || c == '\uFEFF')
            {
                continue;
            }

            sb.Append(c);
        }

        string cleaned = sb.ToString().Trim().Trim('"', '\'').Trim();
        if (string.IsNullOrEmpty(cleaned))
        {
            return string.Empty;
        }

        int lastSep = cleaned.LastIndexOfAny(['\\', '/']);
        if (lastSep >= 0)
        {
            cleaned = cleaned[(lastSep + 1)..].Trim();
        }

        if (string.IsNullOrEmpty(cleaned) || cleaned is "." or "..")
        {
            return string.Empty;
        }

        return CustomActionConfig.TruncateCodeUnitsSafe(cleaned, MaxProcessNameLength);
    }

    public bool Equals(HistoryPreferences? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return Enabled == other.Enabled
            && MaxItems == other.MaxItems
            && MaxTotalMegabytes == other.MaxTotalMegabytes
            && SkipSensitiveWindows == other.SkipSensitiveWindows
            && HasShownFirstCaptureNotice == other.HasShownFirstCaptureNotice
            && EqualityComparer<HotkeyConfig>.Default.Equals(OpenHistoryHotkey, other.OpenHistoryHotkey)
            && SequenceEqualsOrdinalIgnoreCase(ExcludedProcessNames, other.ExcludedProcessNames);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Enabled);
        hash.Add(MaxItems);
        hash.Add(MaxTotalMegabytes);
        hash.Add(SkipSensitiveWindows);
        hash.Add(HasShownFirstCaptureNotice);
        hash.Add(OpenHistoryHotkey);
        if (ExcludedProcessNames is not null)
        {
            for (int i = 0; i < ExcludedProcessNames.Count; i++)
            {
                hash.Add(ExcludedProcessNames[i], StringComparer.OrdinalIgnoreCase);
            }
        }

        return hash.ToHashCode();
    }

    private static HotkeyConfig? NormalizeOptionalOpenHistoryHotkey(HotkeyConfig? raw)
    {
        if (raw is null)
        {
            return null;
        }

        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateHistoryHotkey(
            raw.Modifiers,
            raw.VirtualKey,
            currentCaptureHotkey: null);
        if (!validation.IsValid || validation.Binding is not { } validBinding)
        {
            return null;
        }

        return HotkeyConfig.FromHotkeyBinding(validBinding);
    }

    private static string[] NormalizeExcludedProcessNames(IReadOnlyList<string>? rawNames)
    {
        if (rawNames is null || rawNames.Count == 0)
        {
            return [];
        }

        List<string> result = new(Math.Min(rawNames.Count, MaxExcludedProcessCount));
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < rawNames.Count && result.Count < MaxExcludedProcessCount; i++)
        {
            string normalized = NormalizeProcessFileName(rawNames[i]);
            if (string.IsNullOrEmpty(normalized))
            {
                continue;
            }

            if (seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result.Count == 0 ? [] : [.. result];
    }

    private static bool SequenceEqualsOrdinalIgnoreCase(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        int leftCount = left?.Count ?? 0;
        int rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (int i = 0; i < leftCount; i++)
        {
            if (!string.Equals(left![i], right![i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
