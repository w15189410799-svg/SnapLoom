using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 将 OcrWorker JSON 响应映射为 OcrRecognitionResult，并对行/词物理像素框执行纵深钳位防御。
/// </summary>
internal static class OcrWorkerResultMapper
{
    public static OcrRecognitionResult MapResponseToResult(
        OcrWorkerResponseDto dto,
        int imageWidth,
        int imageHeight)
    {
        string? languageTag = string.IsNullOrWhiteSpace(dto.LanguageTag) ? "zh-Hans" : dto.LanguageTag;
        if (!Enum.TryParse(dto.Status, ignoreCase: true, out OcrStatus status))
        {
            return OcrRecognitionResult.Failed($"Unknown OCR worker status: '{dto.Status}'.", languageTag);
        }

        if (status != OcrStatus.Success)
        {
            return new OcrRecognitionResult(status, languageTag, [], dto.Message);
        }

        if (dto.Lines is null || dto.Lines.Count == 0)
        {
            return OcrRecognitionResult.NoTextFound(languageTag, dto.Message);
        }

        List<OcrLine> lines = new(dto.Lines.Count);
        for (int i = 0; i < dto.Lines.Count; i++)
        {
            OcrWorkerLineDto srcLine = dto.Lines[i];
            if (srcLine is null)
            {
                continue;
            }

            List<OcrWord> words = [];
            if (srcLine.Words is not null)
            {
                for (int w = 0; w < srcLine.Words.Count; w++)
                {
                    OcrWorkerWordDto srcWord = srcLine.Words[w];
                    if (srcWord is null || string.IsNullOrEmpty(srcWord.Text))
                    {
                        continue;
                    }

                    PixelRect wordRect = ClampRect(srcWord.Bounds, imageWidth, imageHeight);
                    if (!wordRect.IsEmpty)
                    {
                        words.Add(new OcrWord(srcWord.Text, wordRect));
                    }
                }
            }

            PixelRect lineRect = ClampRect(srcLine.Bounds, imageWidth, imageHeight);
            if (lineRect.IsEmpty && words.Count > 0)
            {
                lineRect = UnionRects(words);
            }

            if (lineRect.IsEmpty || (string.IsNullOrWhiteSpace(srcLine.Text) && words.Count == 0))
            {
                continue;
            }

            lines.Add(new OcrLine(srcLine.Text ?? string.Empty, words, lineRect));
        }

        return lines.Count == 0
            ? OcrRecognitionResult.NoTextFound(languageTag, dto.Message)
            : OcrRecognitionResult.Success(languageTag, lines, dto.Message);
    }

    private static PixelRect ClampRect(OcrWorkerRectDto? rect, int imageWidth, int imageHeight)
    {
        if (rect is null || rect.Width <= 0 || rect.Height <= 0)
        {
            return PixelRect.Empty;
        }

        int left = Math.Clamp(rect.X, 0, imageWidth);
        int top = Math.Clamp(rect.Y, 0, imageHeight);
        int right = Math.Clamp(rect.X + rect.Width, 0, imageWidth);
        int bottom = Math.Clamp(rect.Y + rect.Height, 0, imageHeight);
        int width = right - left;
        int height = bottom - top;
        return width > 0 && height > 0 ? new PixelRect(left, top, width, height) : PixelRect.Empty;
    }

    private static PixelRect UnionRects(IReadOnlyList<OcrWord> words)
    {
        int left = words[0].Bounds.Left;
        int top = words[0].Bounds.Top;
        int right = words[0].Bounds.Right;
        int bottom = words[0].Bounds.Bottom;

        for (int i = 1; i < words.Count; i++)
        {
            PixelRect r = words[i].Bounds;
            left = Math.Min(left, r.Left);
            top = Math.Min(top, r.Top);
            right = Math.Max(right, r.Right);
            bottom = Math.Max(bottom, r.Bottom);
        }

        return right > left && bottom > top
            ? new PixelRect(left, top, right - left, bottom - top)
            : PixelRect.Empty;
    }
}
