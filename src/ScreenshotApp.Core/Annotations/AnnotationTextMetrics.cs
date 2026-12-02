using System.Text;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 纯 Core + SkiaSharp 文字标注物理像素包围盒测量工具：
/// 与 AnnotationRenderer.DrawText 复用相同的字体回退与行高公式，用于活跃文字虚线框、命中测试与平移边界钳位。
/// 所有 SkiaSharp 非托管对象均采用确定性 Dispose 释放。
/// </summary>
public static class AnnotationTextMetrics
{
    public static PixelRect MeasureTextBounds(TextAnnotation textAnnotation)
    {
        ArgumentNullException.ThrowIfNull(textAnnotation);

        float fontSize = MathF.Max(10f, textAnnotation.FontSize);
        float lineHeight = AnnotationStyleMetrics.GetLineHeight(fontSize);

        if (string.IsNullOrEmpty(textAnnotation.Text))
        {
            return new PixelRect(
                textAnnotation.Anchor.X,
                textAnnotation.Anchor.Y,
                Math.Max(12, (int)MathF.Ceiling(fontSize)),
                Math.Max(12, (int)MathF.Ceiling(lineHeight)));
        }

        string[] lines = textAnnotation.Text.Split('\n');
        float maxLineWidth = 0f;

        SKTypeface? ownedTypeface = AnnotationRenderer.TryCreateTextTypeface(textAnnotation.FontFamily);
        SKTypeface primaryTypeface = ownedTypeface ?? SKTypeface.Default;

        try
        {
            using SKPaint paint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Typeface = primaryTypeface,
                TextSize = fontSize,
                SubpixelText = true,
                LcdRenderText = false
            };

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0)
                {
                    continue;
                }

                float width = MeasureLineWithGlyphFallback(line, paint, primaryTypeface);
                if (width > maxLineWidth)
                {
                    maxLineWidth = width;
                }
            }
        }
        finally
        {
            if (ownedTypeface is not null && !ReferenceEquals(ownedTypeface, SKTypeface.Default))
            {
                ownedTypeface.Dispose();
            }
        }

        int measuredWidth = Math.Max(
            Math.Max(12, (int)MathF.Ceiling(fontSize * 0.6f)),
            (int)MathF.Ceiling(maxLineWidth) + 2);
        int measuredHeight = Math.Max(
            Math.Max(12, (int)MathF.Ceiling(lineHeight)),
            (int)MathF.Ceiling(lines.Length * lineHeight));

        return new PixelRect(
            textAnnotation.Anchor.X,
            textAnnotation.Anchor.Y,
            measuredWidth,
            measuredHeight);
    }

    public static PixelPoint ClampTextAnchor(TextAnnotation textAnnotation, PixelRect clipBounds)
    {
        ArgumentNullException.ThrowIfNull(textAnnotation);

        if (clipBounds.IsEmpty)
        {
            return textAnnotation.Anchor;
        }

        PixelRect measured = MeasureTextBounds(textAnnotation);
        int maxLeft = Math.Max(clipBounds.Left, clipBounds.Right - measured.Width);
        int maxTop = Math.Max(clipBounds.Top, clipBounds.Bottom - measured.Height);

        int clampedX = Math.Clamp(textAnnotation.Anchor.X, clipBounds.Left, maxLeft);
        int clampedY = Math.Clamp(textAnnotation.Anchor.Y, clipBounds.Top, maxTop);
        return new PixelPoint(clampedX, clampedY);
    }

    private static float MeasureLineWithGlyphFallback(string line, SKPaint paint, SKTypeface primaryTypeface)
    {
        if (primaryTypeface.ContainsGlyphs(line))
        {
            paint.Typeface = primaryTypeface;
            return paint.MeasureText(line);
        }

        float totalWidth = 0f;
        StringBuilder runBuffer = new();
        SKTypeface? currentRunFallback = null;

        void FlushRun()
        {
            if (runBuffer.Length == 0)
            {
                return;
            }

            string runText = runBuffer.ToString();
            runBuffer.Clear();

            paint.Typeface = currentRunFallback ?? primaryTypeface;
            totalWidth += paint.MeasureText(runText);
        }

        try
        {
            foreach (Rune rune in line.EnumerateRunes())
            {
                if (primaryTypeface.ContainsGlyph(rune.Value))
                {
                    if (currentRunFallback is not null)
                    {
                        FlushRun();
                        currentRunFallback.Dispose();
                        currentRunFallback = null;
                    }

                    runBuffer.Append(rune.ToString());
                }
                else
                {
                    FlushRun();
                    currentRunFallback?.Dispose();
                    currentRunFallback = SKFontManager.Default.MatchCharacter(rune.Value);
                    runBuffer.Append(rune.ToString());
                    FlushRun();
                    currentRunFallback?.Dispose();
                    currentRunFallback = null;
                }
            }

            FlushRun();
        }
        finally
        {
            currentRunFallback?.Dispose();
            paint.Typeface = primaryTypeface;
        }

        return totalWidth;
    }
}
