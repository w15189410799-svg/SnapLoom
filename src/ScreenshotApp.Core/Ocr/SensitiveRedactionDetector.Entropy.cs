namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 纯 C# 香农熵计算与分段字符集复杂度门禁（零外部依赖）：
/// - 短凭据（6~12 位，如 a1b2c3d4）：语境词 + 含数字 + Classes >= 2 + H >= 2.4；
/// - 中长凭据（>= 13 位无显式冒号上下文值）：Classes >= 2 + H >= 3.3 且含数字或强随机混合特征。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    private const int ShortCredentialMinLength = 6;
    private const int ShortCredentialMaxLength = 12;
    private const double ShortCredentialMinEntropy = 2.4;
    private const double MediumLongCredentialMinEntropy = 3.3;
    private const double PureLetterHighEntropyOverride = 4.2;

    internal static double ComputeShannonEntropy(ReadOnlySpan<char> value)
    {
        int length = value.Length;
        if (length <= 1)
        {
            return 0.0;
        }

        Span<int> asciiCounts = stackalloc int[128];
        Dictionary<char, int>? nonAsciiCounts = null;

        for (int i = 0; i < length; i++)
        {
            char c = value[i];
            if (c < 128)
            {
                asciiCounts[c]++;
            }
            else
            {
                nonAsciiCounts ??= [];
                nonAsciiCounts[c] = nonAsciiCounts.TryGetValue(c, out int count) ? count + 1 : 1;
            }
        }

        double entropy = 0.0;
        double invLen = 1.0 / length;

        for (int i = 0; i < 128; i++)
        {
            int count = asciiCounts[i];
            if (count > 0)
            {
                double p = count * invLen;
                entropy -= p * Math.Log2(p);
            }
        }

        if (nonAsciiCounts is not null)
        {
            foreach (int count in nonAsciiCounts.Values)
            {
                double p = count * invLen;
                entropy -= p * Math.Log2(p);
            }
        }

        return entropy;
    }

    internal static int CountCharacterClasses(
        ReadOnlySpan<char> value,
        out bool hasUpper,
        out bool hasLower,
        out bool hasDigit,
        out bool hasSpecial)
    {
        hasUpper = false;
        hasLower = false;
        hasDigit = false;
        hasSpecial = false;

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c >= 'A' && c <= 'Z')
            {
                hasUpper = true;
            }
            else if (c >= 'a' && c <= 'z')
            {
                hasLower = true;
            }
            else if (c >= '0' && c <= '9')
            {
                hasDigit = true;
            }
            else if (!char.IsWhiteSpace(c) &&
                     !OcrTextFormatter.IsCjkCharacter(c) &&
                     !OcrTextFormatter.IsFullwidthCjkPunctuation(c))
            {
                hasSpecial = true;
            }
        }

        int classes = 0;
        if (hasUpper)
        {
            classes++;
        }

        if (hasLower)
        {
            classes++;
        }

        if (hasDigit)
        {
            classes++;
        }

        if (hasSpecial)
        {
            classes++;
        }

        return classes;
    }

    internal static bool MeetsContextCredentialEntropyGate(string value, bool hasExplicitSeparator)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (hasExplicitSeparator)
        {
            return value.Length >= 4;
        }

        if (value.Length < ShortCredentialMinLength)
        {
            return false;
        }

        int classes = CountCharacterClasses(
            value,
            out bool hasUpper,
            out bool hasLower,
            out bool hasDigit,
            out _);

        if (classes < 2)
        {
            return false;
        }

        double entropy = ComputeShannonEntropy(value);
        if (value.Length <= ShortCredentialMaxLength)
        {
            return hasDigit && entropy >= ShortCredentialMinEntropy;
        }

        if (entropy < MediumLongCredentialMinEntropy)
        {
            return false;
        }

        return hasDigit ||
               classes >= 3 ||
               (entropy >= PureLetterHighEntropyOverride && hasUpper && hasLower);
    }
}
