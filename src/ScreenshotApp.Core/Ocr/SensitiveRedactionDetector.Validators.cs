using System.Globalization;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 敏感信息检测的细粒度校验器与严格误报抑制逻辑（厂商密钥长度校验、占位符/代码类型过滤、IPv4 排除集、GB 11643-1999 身份证校验码）。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private static readonly int[] IdCardWeights =
    [
        7, 9, 10, 5, 8, 4, 2, 1, 6, 3, 7, 9, 10, 5, 8, 4, 2
    ];

    private static readonly char[] IdCardCheckChars =
    [
        '1', '0', 'X', '9', '8', '7', '6', '5', '4', '3', '2'
    ];

    private static readonly HashSet<int> ValidChinaProvinceCodes =
    [
        11, 12, 13, 14, 15,
        21, 22, 23,
        31, 32, 33, 34, 35, 36, 37,
        41, 42, 43, 44, 45, 46,
        50, 51, 52, 53, 54,
        61, 62, 63, 64, 65,
        71, 81, 82, 91
    ];

    private static readonly HashSet<string> NonEmailFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "gif", "svg", "webp", "bmp", "ico", "pdf",
        "js", "ts", "tsx", "jsx", "css", "scss", "less",
        "json", "xml", "yaml", "yml", "toml", "ini", "txt",
        "cs", "java", "cpp", "hpp", "exe", "dll",
        "tar", "gz", "mp4", "mp3", "wav",
        "woff", "woff2", "ttf", "eot",
        "csproj", "sln", "lock", "bak", "tmp"
    };

    private static bool IsValidVendorSecret(string prefix, string suffix)
    {
        if (string.IsNullOrEmpty(suffix) || IsObviousPlaceholder(suffix))
        {
            return false;
        }

        return prefix switch
        {
            "sk-proj-" or "sk-ant-" or "sk-svcacct-" or "sk-or-v1-" => suffix.Length >= 10,
            "sk-" => suffix.Length >= 16,
            "sk_live_" or "rk_live_" => suffix.Length >= 14,
            "ghp_" or "gho_" or "ghu_" or "ghs_" or "ghr_" => suffix.Length >= 16 && IsAsciiAlphanumericOnly(suffix),
            "github_pat_" => suffix.Length >= 16,
            "glpat-" => suffix.Length >= 16,
            "AKIA" or "ASIA" => suffix.Length == 16 && IsUppercaseAlphanumericOnly(suffix),
            "AIza" => suffix.Length >= 20,
            "LTAI" => suffix.Length >= 16 && IsAsciiAlphanumericOnly(suffix),
            "AKID" => suffix.Length >= 24 && IsAsciiAlphanumericOnly(suffix),
            "xoxb-" or "xoxa-" or "xoxp-" or "xoxr-" or "xoxs-" => suffix.Length >= 10,
            "hf_" => suffix.Length >= 16 && IsAsciiAlphanumericOnly(suffix),
            _ => false
        };
    }

    private static bool IsValidEmailCandidate(string local, string domain, string tld)
    {
        if (local.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (NonEmailFileExtensions.Contains(tld))
        {
            return false;
        }

        if (domain.StartsWith("2x.", StringComparison.OrdinalIgnoreCase) ||
            domain.StartsWith("3x.", StringComparison.OrdinalIgnoreCase) ||
            domain.StartsWith("4x.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool TryParseStrictOctet(string text, out byte value)
    {
        if (text.Length > 1 && text[0] == '0')
        {
            value = 0;
            return false;
        }

        return byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsExcludedIpAddress(byte o1, byte o2, byte o3, byte o4)
    {
        return (o1 == 127 && o2 == 0 && o3 == 0 && o4 == 1) ||
               (o1 == 0 && o2 == 0 && o3 == 0 && o4 == 0) ||
               (o1 == 255 && o2 == 255 && o3 == 255 && o4 == 255) ||
               (o1 == 255 && o2 == 255 && o3 == 255 && o4 == 0);
    }

    internal static bool IsValidChinaIdCard(string id)
    {
        if (id.Length != 18)
        {
            return false;
        }

        if (!int.TryParse(id.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int provinceCode) ||
            !ValidChinaProvinceCodes.Contains(provinceCode))
        {
            return false;
        }

        if (!int.TryParse(id.AsSpan(6, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int year) ||
            !int.TryParse(id.AsSpan(10, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int month) ||
            !int.TryParse(id.AsSpan(12, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int day))
        {
            return false;
        }

        int maxYear = Math.Max(2026, DateTime.UtcNow.Year);
        if (year < 1900 || year > maxYear || month < 1 || month > 12)
        {
            return false;
        }

        if (day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        int sum = 0;
        for (int i = 0; i < 17; i++)
        {
            char digit = id[i];
            if (!char.IsAsciiDigit(digit))
            {
                return false;
            }

            sum += (digit - '0') * IdCardWeights[i];
        }

        char expectedCheck = IdCardCheckChars[sum % 11];
        return char.ToUpperInvariant(id[17]) == expectedCheck;
    }

    private static bool IsAsciiAlphanumericOnly(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiLetterOrDigit(text[i]))
            {
                return false;
            }
        }

        return text.Length > 0;
    }

    private static bool IsUppercaseAlphanumericOnly(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!char.IsAsciiDigit(c) && !(c >= 'A' && c <= 'Z'))
            {
                return false;
            }
        }

        return text.Length > 0;
    }
}
