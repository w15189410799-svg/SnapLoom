using RapidOcrNet;
using ScreenshotApp.Platform.Windows.Ocr;
using SkiaSharp;

namespace ScreenshotApp.OcrWorker;

/// <summary>
/// 将 RapidOcrNet 输出的 TextBlock 与逐词/逐字 CTC WordBox 多边形包围盒
/// 精确转换并钳位为相对原图 [0, Width] × [0, Height] 的无越界物理像素矩形。
/// </summary>
internal static class OcrResultPolygonMapper
{
    public static OcrWorkerResponseDto MapOcrResult(OcrResult? rawResult, int imageWidth, int imageHeight)
    {
        if (rawResult?.TextBlocks is null || rawResult.TextBlocks.Length == 0)
        {
            return new OcrWorkerResponseDto("NoTextFound", "zh-Hans", []);
        }

        List<OcrWorkerLineDto> lines = new(rawResult.TextBlocks.Length);
        for (int i = 0; i < rawResult.TextBlocks.Length; i++)
        {
            TextBlock block = rawResult.TextBlocks[i];
            if (block is null)
            {
                continue;
            }

            List<OcrWorkerWordDto> words = [];
            bool hasWordUnion = false;
            int minWordLeft = 0;
            int minWordTop = 0;
            int maxWordRight = 0;
            int maxWordBottom = 0;

            if (block.WordResults is not null)
            {
                for (int w = 0; w < block.WordResults.Length; w++)
                {
                    WordBox word = block.WordResults[w];
                    if (word is null || string.IsNullOrEmpty(word.Text))
                    {
                        continue;
                    }

                    if (!TryPolygonToClampedRect(word.BoxPoints, imageWidth, imageHeight, out OcrWorkerRectDto wordRect))
                    {
                        continue;
                    }

                    words.Add(new OcrWorkerWordDto(word.Text, wordRect));
                    if (!hasWordUnion)
                    {
                        minWordLeft = wordRect.X;
                        minWordTop = wordRect.Y;
                        maxWordRight = wordRect.X + wordRect.Width;
                        maxWordBottom = wordRect.Y + wordRect.Height;
                        hasWordUnion = true;
                    }
                    else
                    {
                        minWordLeft = Math.Min(minWordLeft, wordRect.X);
                        minWordTop = Math.Min(minWordTop, wordRect.Y);
                        maxWordRight = Math.Max(maxWordRight, wordRect.X + wordRect.Width);
                        maxWordBottom = Math.Max(maxWordBottom, wordRect.Y + wordRect.Height);
                    }
                }
            }

            bool hasBlockRect = TryPolygonToClampedRect(block.BoxPoints, imageWidth, imageHeight, out OcrWorkerRectDto lineRect);
            if (!hasBlockRect && hasWordUnion)
            {
                lineRect = new OcrWorkerRectDto(
                    minWordLeft,
                    minWordTop,
                    maxWordRight - minWordLeft,
                    maxWordBottom - minWordTop);
                hasBlockRect = lineRect.Width > 0 && lineRect.Height > 0;
            }

            string lineText = block.Text ?? string.Empty;
            if ((string.IsNullOrWhiteSpace(lineText) && words.Count == 0) || !hasBlockRect)
            {
                continue;
            }

            if (words.Count == 0 && !string.IsNullOrWhiteSpace(lineText))
            {
                words.Add(new OcrWorkerWordDto(lineText, lineRect));
            }

            lines.Add(new OcrWorkerLineDto(lineText, words, lineRect));
        }

        return lines.Count == 0
            ? new OcrWorkerResponseDto("NoTextFound", "zh-Hans", [])
            : new OcrWorkerResponseDto("Success", "zh-Hans", lines);
    }

    public static bool TryPolygonToClampedRect(
        SKPointI[]? points,
        int imageWidth,
        int imageHeight,
        out OcrWorkerRectDto rect)
    {
        rect = new OcrWorkerRectDto(0, 0, 0, 0);
        if (points is null || points.Length == 0 || imageWidth <= 0 || imageHeight <= 0)
        {
            return false;
        }

        int minX = points[0].X;
        int minY = points[0].Y;
        int maxX = points[0].X;
        int maxY = points[0].Y;

        for (int i = 1; i < points.Length; i++)
        {
            SKPointI p = points[i];
            if (p.X < minX)
            {
                minX = p.X;
            }

            if (p.Y < minY)
            {
                minY = p.Y;
            }

            if (p.X > maxX)
            {
                maxX = p.X;
            }

            if (p.Y > maxY)
            {
                maxY = p.Y;
            }
        }

        int left = Math.Clamp(minX, 0, imageWidth);
        int top = Math.Clamp(minY, 0, imageHeight);
        int right = Math.Clamp(maxX, 0, imageWidth);
        int bottom = Math.Clamp(maxY, 0, imageHeight);

        int width = right - left;
        int height = bottom - top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        rect = new OcrWorkerRectDto(left, top, width, height);
        return true;
    }
}
