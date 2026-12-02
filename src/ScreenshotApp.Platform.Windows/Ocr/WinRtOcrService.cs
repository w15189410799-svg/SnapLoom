using System.Runtime.InteropServices.WindowsRuntime;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.System.UserProfile;
using WinRtOcrEngine = Windows.Media.Ocr.OcrEngine;
using WinRtOcrLine = Windows.Media.Ocr.OcrLine;
using WinRtOcrResult = Windows.Media.Ocr.OcrResult;
using WinRtOcrWord = Windows.Media.Ocr.OcrWord;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 基于 Windows 10/11 原生 Windows.Media.Ocr 的按需懒加载本地离线 OCR 服务：
/// - 构造时不初始化 OcrEngine，零启动开销与零静默常驻内存；
/// - 优先用户首选语言，自动回退 zh-Hans* -> zh-* -> en-* -> 首个可用语言包；
/// - 内置小选区温和放大、超限等比缩小与精确坐标反算，全程确定性释放 SoftwareBitmap 且 LiveDIBs = 0。
/// </summary>
public sealed class WinRtOcrService : IOcrService
{
    private readonly object _engineLock = new();
    private WinRtOcrEngine? _engine;
    private string? _languageTag;
    private bool _engineInitialized;

    /// <summary>
    /// 供测试验证按需懒加载：构造与 GetAvailability 后仍应保持 false，仅首次 RecognizeAsync 触发创建。
    /// </summary>
    internal bool IsEngineInitialized => Volatile.Read(ref _engineInitialized);

    public OcrAvailability GetAvailability()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return new OcrAvailability(false, null, "Windows 10 1809 or later is required for native offline OCR.");
        }

        try
        {
            IReadOnlyList<Language> available = WinRtOcrEngine.AvailableRecognizerLanguages;
            if (available is null || available.Count == 0)
            {
                return new OcrAvailability(false, null, "No Windows OCR language pack is installed.");
            }

            string? preferredTag = ResolvePreferredAvailableLanguageTag(available);
            return new OcrAvailability(true, preferredTag);
        }
        catch (Exception ex)
        {
            return new OcrAvailability(false, null, ex.Message);
        }
    }

    /// <summary>
    /// 检测系统是否仅安装了简体中文（zh-Hans*）Windows OCR 语言包（零引擎初始化开销）。
    /// </summary>
    public static bool IsOnlySimplifiedChineseInstalled()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return false;
        }

        try
        {
            IReadOnlyList<Language> available = WinRtOcrEngine.AvailableRecognizerLanguages;
            if (available is null || available.Count == 0)
            {
                return false;
            }

            string[] tags = new string[available.Count];
            for (int i = 0; i < available.Count; i++)
            {
                tags[i] = available[i].LanguageTag;
            }

            return IsOnlySimplifiedChineseLanguageTags(tags);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsOnlySimplifiedChineseLanguageTags(IReadOnlyList<string>? availableLanguageTags)
    {
        if (availableLanguageTags is null || availableLanguageTags.Count == 0)
        {
            return false;
        }

        bool hasAnyNonEmpty = false;
        for (int i = 0; i < availableLanguageTags.Count; i++)
        {
            string? tag = availableLanguageTags[i];
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            hasAnyNonEmpty = true;
            if (!tag.Trim().StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return hasAnyNonEmpty;
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(
        OcrImageInput image,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        cancellationToken.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return OcrRecognitionResult.UnsupportedPlatform(
                "Windows 10 1809 or later is required for native offline OCR.");
        }

        return await Task.Run(
            () => RecognizeCoreAsync(image, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<OcrRecognitionResult> RecognizeCoreAsync(
        OcrImageInput image,
        CancellationToken cancellationToken)
    {
        string? languageTag = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!TryGetOrCreateEngine(out WinRtOcrEngine? engine, out languageTag) || engine is null)
            {
                return OcrRecognitionResult.NoLanguageInstalled(
                    "No Windows OCR language pack is installed.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            int maxDimension = (int)Math.Clamp(WinRtOcrEngine.MaxImageDimension, 1u, int.MaxValue);
            OcrPreparedImage prepared = OcrImageScaler.PrepareGray8ForOcr(image, maxDimension, cancellationToken);
            OcrScalePlan scalePlan = prepared.Plan;
            byte[] grayPixels = prepared.GrayPixels;

            cancellationToken.ThrowIfCancellationRequested();

            WinRtOcrResult winRtResult;
            using (SoftwareBitmap softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                grayPixels.AsBuffer(),
                BitmapPixelFormat.Gray8,
                scalePlan.OutputWidth,
                scalePlan.OutputHeight))
            {
                winRtResult = await engine
                    .RecognizeAsync(softwareBitmap)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
            }

            List<OcrLine> mappedLines = MapResultLines(winRtResult, scalePlan);
            if (mappedLines.Count == 0)
            {
                return OcrRecognitionResult.NoTextFound(languageTag);
            }

            return OcrRecognitionResult.Success(languageTag, mappedLines);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OcrRecognitionResult.Failed(ex.Message, languageTag);
        }
    }

    internal static string? SelectFallbackLanguageTag(IReadOnlyList<string> availableLanguageTags)
    {
        if (availableLanguageTags is null || availableLanguageTags.Count == 0)
        {
            return null;
        }

        for (int i = 0; i < availableLanguageTags.Count; i++)
        {
            if (availableLanguageTags[i].StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
            {
                return availableLanguageTags[i];
            }
        }

        for (int i = 0; i < availableLanguageTags.Count; i++)
        {
            string tag = availableLanguageTags[i];
            if (tag.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
            {
                return tag;
            }
        }

        for (int i = 0; i < availableLanguageTags.Count; i++)
        {
            string tag = availableLanguageTags[i];
            if (tag.Equals("en", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
            {
                return tag;
            }
        }

        return availableLanguageTags[0];
    }

    private bool TryGetOrCreateEngine(out WinRtOcrEngine? engine, out string? languageTag)
    {
        if (Volatile.Read(ref _engineInitialized) && _engine is not null)
        {
            engine = _engine;
            languageTag = _languageTag;
            return true;
        }

        lock (_engineLock)
        {
            if (_engine is not null)
            {
                engine = _engine;
                languageTag = _languageTag;
                return true;
            }

            WinRtOcrEngine? created = TryCreateEngineWithFallback();
            if (created is null)
            {
                engine = null;
                languageTag = null;
                return false;
            }

            _engine = created;
            _languageTag = created.RecognizerLanguage?.LanguageTag;
            Volatile.Write(ref _engineInitialized, true);

            engine = _engine;
            languageTag = _languageTag;
            return true;
        }
    }

    private static WinRtOcrEngine? TryCreateEngineWithFallback()
    {
        WinRtOcrEngine? fromProfile = WinRtOcrEngine.TryCreateFromUserProfileLanguages();
        if (fromProfile is not null)
        {
            return fromProfile;
        }

        IReadOnlyList<Language> available = WinRtOcrEngine.AvailableRecognizerLanguages;
        if (available is null || available.Count == 0)
        {
            return null;
        }

        string[] tags = new string[available.Count];
        for (int i = 0; i < available.Count; i++)
        {
            tags[i] = available[i].LanguageTag;
        }

        string? preferredTag = SelectFallbackLanguageTag(tags);
        if (!string.IsNullOrEmpty(preferredTag))
        {
            for (int i = 0; i < available.Count; i++)
            {
                if (available[i].LanguageTag.Equals(preferredTag, StringComparison.OrdinalIgnoreCase))
                {
                    WinRtOcrEngine? preferredEngine = WinRtOcrEngine.TryCreateFromLanguage(available[i]);
                    if (preferredEngine is not null)
                    {
                        return preferredEngine;
                    }
                }
            }
        }

        for (int i = 0; i < available.Count; i++)
        {
            WinRtOcrEngine? fallbackEngine = WinRtOcrEngine.TryCreateFromLanguage(available[i]);
            if (fallbackEngine is not null)
            {
                return fallbackEngine;
            }
        }

        return null;
    }

    private static string? ResolvePreferredAvailableLanguageTag(IReadOnlyList<Language> available)
    {
        IReadOnlyList<string>? profileLanguages = GlobalizationPreferences.Languages;
        if (profileLanguages is not null)
        {
            for (int i = 0; i < profileLanguages.Count; i++)
            {
                try
                {
                    Language candidate = new(profileLanguages[i]);
                    if (WinRtOcrEngine.IsLanguageSupported(candidate))
                    {
                        return candidate.LanguageTag;
                    }
                }
                catch (ArgumentException)
                {
                    // Skip malformed language tags from user profile.
                }
            }
        }

        string[] tags = new string[available.Count];
        for (int i = 0; i < available.Count; i++)
        {
            tags[i] = available[i].LanguageTag;
        }

        return SelectFallbackLanguageTag(tags);
    }

    private static List<OcrLine> MapResultLines(WinRtOcrResult winRtResult, OcrScalePlan scalePlan)
    {
        if (winRtResult.Lines is null || winRtResult.Lines.Count == 0)
        {
            return [];
        }

        List<OcrLine> lines = new(winRtResult.Lines.Count);
        for (int i = 0; i < winRtResult.Lines.Count; i++)
        {
            WinRtOcrLine winRtLine = winRtResult.Lines[i];
            IReadOnlyList<WinRtOcrWord> winRtWords = winRtLine.Words;
            List<OcrWord> words = new(winRtWords.Count);

            bool hasBounds = false;
            int minLeft = 0;
            int minTop = 0;
            int maxRight = 0;
            int maxBottom = 0;

            for (int w = 0; w < winRtWords.Count; w++)
            {
                WinRtOcrWord word = winRtWords[w];
                PixelRect mapped = OcrImageScaler.MapRectToOriginal(
                    word.BoundingRect.X,
                    word.BoundingRect.Y,
                    word.BoundingRect.Width,
                    word.BoundingRect.Height,
                    scalePlan);

                words.Add(new OcrWord(word.Text, mapped));
                if (!mapped.IsEmpty)
                {
                    if (!hasBounds)
                    {
                        minLeft = mapped.Left;
                        minTop = mapped.Top;
                        maxRight = mapped.Right;
                        maxBottom = mapped.Bottom;
                        hasBounds = true;
                    }
                    else
                    {
                        minLeft = Math.Min(minLeft, mapped.Left);
                        minTop = Math.Min(minTop, mapped.Top);
                        maxRight = Math.Max(maxRight, mapped.Right);
                        maxBottom = Math.Max(maxBottom, mapped.Bottom);
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(winRtLine.Text) && words.Count == 0)
            {
                continue;
            }

            PixelRect lineBounds = hasBounds && maxRight > minLeft && maxBottom > minTop
                ? new PixelRect(minLeft, minTop, maxRight - minLeft, maxBottom - minTop)
                : PixelRect.Empty;

            lines.Add(new OcrLine(winRtLine.Text, words, lineBounds));
        }

        return lines;
    }
}
