using System.Globalization;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Collage;

/// <summary>
/// 基于 SkiaSharp 的纯 Core 智能拼图渲染器：
/// - 支持纵向拼接、横向对比、2 列网格三种极简布局；
/// - 1:1 未缩放子图采用零模糊精准采样，超限自动等比缩放时采用高质量采样；
/// - 可选绘制矢量圆形/胶囊步骤角标（1, 2, 3...，不依赖易缺字的 Unicode 圆圈数字字形）；
/// - 全部 SkiaSharp 非托管对象采用确定性 using 释放。
/// </summary>
public static class SmartCollageRenderer
{
    public static CollageRenderResult Render(
        IReadOnlyList<CapturedImage> images,
        CollageOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(images);

        if (images.Count == 0)
        {
            throw new ArgumentException("At least one image is required to render a collage.", nameof(images));
        }

        CollageTileSize[] sizes = new CollageTileSize[images.Count];
        for (int i = 0; i < images.Count; i++)
        {
            CapturedImage image = images[i] ?? throw new ArgumentException($"Image at index {i} must not be null.", nameof(images));
            sizes[i] = new CollageTileSize(image.Width, image.Height);
        }

        CollageOptions effective = options ?? new CollageOptions();
        CollageLayoutPlan plan = CollageLayoutCalculator.ComputeLayout(sizes, effective);

        long stride64 = (long)plan.CanvasWidth * 4L;
        long totalBytes64 = stride64 * plan.CanvasHeight;
        if (stride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            throw new InvalidOperationException("Collage pixel buffer exceeds maximum supported size.");
        }

        SKImageInfo surfaceInfo = new(plan.CanvasWidth, plan.CanvasHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface? surface = SKSurface.Create(surfaceInfo);
        if (surface is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp surface for collage rendering.");
        }

        SKCanvas canvas = surface.Canvas;
        SKColor bgColor = ToOpaqueSkColor(effective.BackgroundColor);
        canvas.Clear(bgColor);

        using SKPaint exactPaint = new()
        {
            IsAntialias = false,
            FilterQuality = SKFilterQuality.None
        };

        using SKPaint scaledPaint = new()
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.High
        };

        using SKPaint borderPaint = new()
        {
            IsAntialias = false,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = ToSkColor(effective.BorderColor)
        };

        if (effective.DrawTileBorder)
        {
            // 先绘制全部子图外缘 1px 边框再叠绘原图，确保 Spacing=0 紧贴拼接时绝不侵蚀相邻子图边缘像素。
            foreach (CollageTilePlacement placement in plan.Placements)
            {
                PixelRect dest = placement.ImageBounds;
                SKRect borderRect = new(dest.Left - 0.5f, dest.Top - 0.5f, dest.Right + 0.5f, dest.Bottom + 0.5f);
                canvas.DrawRect(borderRect, borderPaint);
            }
        }

        for (int i = 0; i < images.Count; i++)
        {
            CapturedImage source = images[i];
            CollageTilePlacement placement = plan.Placements[i];
            PixelRect dest = placement.ImageBounds;

            SKImageInfo srcInfo = new(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using SKImage? skImage = SKImage.FromPixelCopy(srcInfo, source.GetPixelBytes(), source.Stride);
            if (skImage is null)
            {
                throw new InvalidOperationException($"Failed to create SkiaSharp image for tile {i + 1}.");
            }

            bool isExactOneToOne = dest.Width == source.Width && dest.Height == source.Height;
            SKRect destRect = new(dest.Left, dest.Top, dest.Right, dest.Bottom);
            canvas.DrawImage(skImage, destRect, isExactOneToOne ? exactPaint : scaledPaint);
        }

        if (effective.ShowStepBadges)
        {
            DrawStepBadges(canvas, plan.Placements, effective);
        }

        canvas.Flush();

        using SKPixmap? pixmap = surface.PeekPixels();
        if (pixmap is null)
        {
            throw new InvalidOperationException("Failed to read pixels from collage SkiaSharp surface.");
        }

        int stride = (int)stride64;
        byte[] outputPixels = new byte[(int)totalBytes64];
        ReadOnlySpan<byte> srcSpan = pixmap.GetPixelSpan();
        int srcRowBytes = pixmap.RowBytes;

        for (int row = 0; row < plan.CanvasHeight; row++)
        {
            srcSpan.Slice(row * srcRowBytes, stride)
                .CopyTo(outputPixels.AsSpan(row * stride, stride));
        }

        for (int alphaIdx = 3; alphaIdx < outputPixels.Length; alphaIdx += 4)
        {
            outputPixels[alphaIdx] = 255;
        }

        CapturedImage resultImage = new(
            new PixelRect(0, 0, plan.CanvasWidth, plan.CanvasHeight),
            plan.CanvasWidth,
            plan.CanvasHeight,
            stride,
            outputPixels);

        byte[] pngBytes = ImageCodec.EncodePng(resultImage);
        return new CollageRenderResult(resultImage, pngBytes, plan);
    }

    private static void DrawStepBadges(
        SKCanvas canvas,
        IReadOnlyList<CollageTilePlacement> placements,
        CollageOptions options)
    {
        SKTypeface? ownedTypeface = TryCreateBadgeTypeface();
        SKTypeface activeTypeface = ownedTypeface ?? SKTypeface.Default;

        try
        {
            using SKPaint shadowPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = new SKColor(0, 0, 0, 72)
            };

            using SKPaint fillPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = ToSkColor(options.BadgeBackgroundColor)
            };

            using SKPaint ringPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                Color = ToSkColor(options.BadgeBorderColor)
            };

            using SKPaint textPaint = new()
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = ToSkColor(options.BadgeTextColor),
                Typeface = activeTypeface,
                TextAlign = SKTextAlign.Center,
                FakeBoldText = true
            };

            foreach (CollageTilePlacement placement in placements)
            {
                PixelRect badge = placement.BadgeBounds;
                if (badge.IsEmpty)
                {
                    continue;
                }

                float cornerRadius = badge.Height / 2f;
                float strokeWidth = Math.Clamp(badge.Height * 0.08f, 1.25f, 2.5f);
                ringPaint.StrokeWidth = strokeWidth;

                SKRect badgeRect = new(badge.Left, badge.Top, badge.Right, badge.Bottom);
                SKRect shadowRect = new(badge.Left, badge.Top + 1.5f, badge.Right, badge.Bottom + 1.5f);
                canvas.DrawRoundRect(shadowRect, cornerRadius, cornerRadius, shadowPaint);
                canvas.DrawRoundRect(badgeRect, cornerRadius, cornerRadius, fillPaint);

                float halfStroke = strokeWidth / 2f;
                SKRect ringRect = new(
                    badgeRect.Left + halfStroke,
                    badgeRect.Top + halfStroke,
                    badgeRect.Right - halfStroke,
                    badgeRect.Bottom - halfStroke);
                float ringRadius = Math.Max(0f, cornerRadius - halfStroke);
                canvas.DrawRoundRect(ringRect, ringRadius, ringRadius, ringPaint);

                string label = placement.StepNumber.ToString(CultureInfo.InvariantCulture);
                textPaint.TextSize = Math.Max(7f, badge.Height * 0.56f);
                float measuredWidth = textPaint.MeasureText(label);
                float maxTextWidth = Math.Max(4f, badge.Width - (strokeWidth * 2f) - 4f);
                if (measuredWidth > maxTextWidth && measuredWidth > 0f)
                {
                    textPaint.TextSize = Math.Max(6f, textPaint.TextSize * (maxTextWidth / measuredWidth));
                }

                textPaint.GetFontMetrics(out SKFontMetrics metrics);
                float centerX = badgeRect.MidX;
                float baselineY = badgeRect.MidY - ((metrics.Ascent + metrics.Descent) / 2f);
                canvas.DrawText(label, centerX, baselineY, textPaint);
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

    private static SKTypeface? TryCreateBadgeTypeface()
    {
        SKTypeface? segoe = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
        if (segoe is not null)
        {
            return segoe;
        }

        return SKTypeface.FromFamilyName(null, SKFontStyle.Bold);
    }

    private static SKColor ToSkColor(CollageColor color)
    {
        return new SKColor(color.R, color.G, color.B, color.A);
    }

    private static SKColor ToOpaqueSkColor(CollageColor color)
    {
        return new SKColor(color.R, color.G, color.B, 255);
    }
}
