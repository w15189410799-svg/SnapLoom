using System.Text;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 纯 Core + SkiaSharp 标注烘焙渲染器：
/// 将全部 8 项标注（矩形框、箭头、马赛克、文字、直线、画笔、记号笔、橡皮擦）按提交顺序 1:1 烘焙至裁剪后的 CapturedImage 上。
/// 所有 SkiaSharp 非托管对象采用确定性 using 释放，确保零泄漏。
/// </summary>
public static partial class AnnotationRenderer
{
    public static CapturedImage Render(
        CapturedImage sourceImage,
        IReadOnlyList<AnnotationItem> annotations)
    {
        ArgumentNullException.ThrowIfNull(sourceImage);
        ArgumentNullException.ThrowIfNull(annotations);

        if (annotations.Count == 0)
        {
            return sourceImage;
        }

        PixelRect originBounds = sourceImage.SourceBounds.IsEmpty
            ? new PixelRect(0, 0, sourceImage.Width, sourceImage.Height)
            : sourceImage.SourceBounds;

        return RenderCore(sourceImage, annotations, originBounds);
    }

    /// <summary>
    /// 使用贴图本地坐标系 (0, 0, Width, Height) 将矢量标注 1:1 烘焙至原始底图，同时保留原始 SourceBounds。
    /// 无标注时直接原样返回 baseImage（零拷贝）。
    /// </summary>
    public static CapturedImage RenderLocal(
        CapturedImage baseImage,
        IReadOnlyList<AnnotationItem> localAnnotations)
    {
        ArgumentNullException.ThrowIfNull(baseImage);
        ArgumentNullException.ThrowIfNull(localAnnotations);

        if (localAnnotations.Count == 0)
        {
            return baseImage;
        }

        PixelRect localOriginBounds = new(0, 0, baseImage.Width, baseImage.Height);
        return RenderCore(baseImage, localAnnotations, localOriginBounds);
    }

    private static CapturedImage RenderCore(
        CapturedImage sourceImage,
        IReadOnlyList<AnnotationItem> annotations,
        PixelRect originBounds)
    {
        int width = sourceImage.Width;
        int height = sourceImage.Height;
        long stride64 = (long)width * 4L;
        long totalBytes64 = stride64 * height;
        if (stride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new InvalidOperationException("Annotated image pixel buffer exceeds maximum supported size.");
        }

        int originX = originBounds.Left;
        int originY = originBounds.Top;

        SKImageInfo surfaceInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(surfaceInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for annotation rendering.");
        }

        SKCanvas canvas = surface.Canvas;

        // 1:1 无插值绘入原始裁剪图（保留至渲染结束以供橡皮擦 1:1 还原底图，using 确保确定性释放）
        SKImageInfo srcInfo = new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? baseImage = SKImage.FromPixelCopy(srcInfo, sourceImage.GetPixelBytes(), sourceImage.Stride);
        if (baseImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp image from captured pixels.");
        }

        using (SKPaint exactPaint = new()
        {
            IsAntialias = false,
            FilterQuality = SKFilterQuality.None
        })
        {
            canvas.DrawImage(baseImage, 0, 0, exactPaint);
        }

        if (AnnotationExplainerMath.HasAnySpotlight(annotations))
        {
            RenderWithSpotlights(surface, canvas, sourceImage, baseImage, annotations, originBounds, width, height);
        }
        else
        {
            bool needsLoupeSafeSnapshot = AnnotationLoupeMath.HasAnyLoupe(annotations) &&
                                          HasAnyVisibleMosaic(annotations);
            using SKImage? loupeSafeSnapshot = needsLoupeSafeSnapshot
                ? BuildLoupeSafeSampleImage(sourceImage, baseImage, annotations, originBounds, width, height)
                : null;
            SKImage loupeSampleImage = loupeSafeSnapshot ?? baseImage;

            foreach (AnnotationItem item in annotations)
            {
                switch (item)
                {
                    case MosaicAnnotation mosaic:
                        DrawMosaic(canvas, sourceImage, mosaic, originBounds);
                        break;

                    case MosaicRectAnnotation mosaicRect:
                        DrawMosaicRect(canvas, sourceImage, mosaicRect, originBounds);
                        break;

                    case EraserAnnotation eraser:
                        DrawEraser(canvas, baseImage, eraser, originX, originY);
                        break;

                    case EraserRectAnnotation eraserRect:
                        DrawEraserRect(canvas, baseImage, eraserRect, originX, originY);
                        break;

                    default:
                        DrawSingleForegroundItem(canvas, item, loupeSampleImage, originX, originY, width, height);
                        break;
                }
            }
        }

        canvas.Flush();

        using SKPixmap? pixmap = surface.PeekPixels();
        if (pixmap is null)
        {
            throw new InvalidOperationException("Failed to read annotated pixels from SkiaSharp surface.");
        }

        int stride = (int)stride64;
        byte[] outputPixels = new byte[(int)totalBytes64];
        ReadOnlySpan<byte> srcSpan = pixmap.GetPixelSpan();
        int srcRowBytes = pixmap.RowBytes;

        for (int row = 0; row < height; row++)
        {
            srcSpan.Slice(row * srcRowBytes, stride)
                .CopyTo(outputPixels.AsSpan(row * stride, stride));
        }

        for (int alphaIdx = 3; alphaIdx < outputPixels.Length; alphaIdx += 4)
        {
            outputPixels[alphaIdx] = 255;
        }

        return new CapturedImage(sourceImage.SourceBounds, width, height, stride, outputPixels);
    }

    /// <summary>
    /// 马赛克始终直接采样原始截屏底图（裁剪在选区边界内），保证与覆盖层实时预览的边缘采样及叠加语义 1:1 严格一致。
    /// </summary>
    private static void DrawMosaic(
        SKCanvas canvas,
        CapturedImage sourceImage,
        MosaicAnnotation mosaic,
        PixelRect originBounds,
        PixelRect? mosaicSelectionBounds = null,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler = null)
    {
        PixelRect effectiveSelectionBounds = mosaicSelectionBounds ?? originBounds;
        IReadOnlyList<MosaicCell> cells = AnnotationGeometryMath.ComputeMosaicCells(
            mosaic.Points,
            mosaic.BrushRadius,
            mosaic.BlockSize,
            effectiveSelectionBounds);
        DrawMosaicCells(canvas, sourceImage, cells, originBounds, mosaicColorSampler);
    }

    private static void DrawText(SKCanvas canvas, TextAnnotation textAnnotation, int originX, int originY)
    {
        if (string.IsNullOrEmpty(textAnnotation.Text))
        {
            return;
        }

        float fontSize = MathF.Max(10f, textAnnotation.FontSize);
        float lineHeight = AnnotationStyleMetrics.GetLineHeight(fontSize);
        float startX = textAnnotation.Anchor.X - originX;
        float startY = textAnnotation.Anchor.Y - originY;

        SKTypeface? ownedTypeface = TryCreateTextTypeface(textAnnotation.FontFamily);
        SKTypeface primaryTypeface = ownedTypeface ?? SKTypeface.Default;

        try
        {
            using SKPaint primaryPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = ToSkColor(textAnnotation.Color),
                Typeface = primaryTypeface,
                TextSize = fontSize,
                SubpixelText = true,
                LcdRenderText = false
            };

            using SKPaint shadowPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = new SKColor(0, 0, 0, 110),
                Typeface = primaryTypeface,
                TextSize = fontSize,
                SubpixelText = true,
                LcdRenderText = false
            };

            primaryPaint.GetFontMetrics(out SKFontMetrics metrics);
            float ascentOffset = -metrics.Ascent;

            string[] lines = textAnnotation.Text.Split('\n');
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex];
                if (line.Length == 0)
                {
                    continue;
                }

                float baselineY = startY + ascentOffset + (lineIndex * lineHeight);
                DrawLineWithGlyphFallback(canvas, line, startX + 1f, baselineY + 1f, shadowPaint, primaryTypeface);
                DrawLineWithGlyphFallback(canvas, line, startX, baselineY, primaryPaint, primaryTypeface);
            }
        }
        finally
        {
            if (ownedTypeface is not null && !ReferenceEquals(ownedTypeface, SKTypeface.Default))
            {
                ownedTypeface.Dispose();
            }
        }
    }

    private static void DrawLineWithGlyphFallback(
        SKCanvas canvas,
        string line,
        float startX,
        float baselineY,
        SKPaint paint,
        SKTypeface primaryTypeface)
    {
        if (primaryTypeface.ContainsGlyphs(line))
        {
            paint.Typeface = primaryTypeface;
            canvas.DrawText(line, startX, baselineY, paint);
            return;
        }

        float cursorX = startX;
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
            canvas.DrawText(runText, cursorX, baselineY, paint);
            cursorX += paint.MeasureText(runText);
        }

        try
        {
            foreach (Rune rune in line.EnumerateRunes())
            {
                bool primarySupports = primaryTypeface.ContainsGlyph(rune.Value);
                if (primarySupports)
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
    }

    private const string MissingFontSentinelFamily = "__SnapLoom_Missing_Font_Sentinel_7E4B__";
    private static readonly Lazy<string?> MissingFontFallbackFamilyName = new(ResolveMissingFontFallbackFamilyName);

    private static string? ResolveMissingFontFallbackFamilyName()
    {
        using SKTypeface? sentinel = SKFontManager.Default.MatchFamily(MissingFontSentinelFamily, SKFontStyle.Normal);
        return string.IsNullOrWhiteSpace(sentinel?.FamilyName) ? null : sentinel.FamilyName;
    }

    internal static SKTypeface? TryCreateTextTypeface(string? requestedFamily, SKFontStyle? fontStyle = null)
    {
        SKFontStyle resolvedStyle = fontStyle ?? SKFontStyle.Normal;
        string? sentinelFallback = MissingFontFallbackFamilyName.Value;
        string[] candidates =
        [
            requestedFamily ?? string.Empty,
            "Microsoft YaHei UI",
            "Microsoft YaHei",
            "SimHei",
            "Segoe UI"
        ];

        foreach (string family in candidates)
        {
            if (string.IsNullOrWhiteSpace(family))
            {
                continue;
            }

            SKTypeface? typeface = SKFontManager.Default.MatchFamily(family, resolvedStyle);
            if (IsAcceptableTypefaceMatch(typeface, family, sentinelFallback))
            {
                return typeface;
            }

            if (typeface is not null && !ReferenceEquals(typeface, SKTypeface.Default))
            {
                typeface.Dispose();
            }
        }

        return SKTypeface.FromFamilyName(null, resolvedStyle);
    }

    private static bool IsAcceptableTypefaceMatch(
        SKTypeface? typeface,
        string requestedFamily,
        string? sentinelFallbackFamily)
    {
        if (typeface is null || string.IsNullOrWhiteSpace(typeface.FamilyName))
        {
            return false;
        }

        if (string.Equals(typeface.FamilyName, requestedFamily, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (sentinelFallbackFamily is null)
        {
            return true;
        }

        return !string.Equals(typeface.FamilyName, sentinelFallbackFamily, StringComparison.OrdinalIgnoreCase);
    }

    private static SKColor ToSkColor(AnnotationColor color)
    {
        return new SKColor(color.R, color.G, color.B, color.A);
    }
}
