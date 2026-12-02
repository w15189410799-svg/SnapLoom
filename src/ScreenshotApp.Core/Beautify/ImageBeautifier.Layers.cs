using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;

namespace ScreenshotApp.Core.Beautify;

/// <summary>
/// 美化渲染器的分层绘制辅助（背景渐变、两层克制柔光阴影、自适应明暗三点顶栏、源图与质感内描边）。
/// </summary>
public static partial class ImageBeautifier
{
    private static readonly SKColor DarkHeaderBackground = new(0x1E, 0x24, 0x2E, 0xFF);
    private static readonly SKColor DarkHeaderDivider = new(0xFF, 0xFF, 0xFF, 0x16);
    private static readonly SKColor LightHeaderBackground = new(0xF3, 0xF4, 0xF6, 0xFF);
    private static readonly SKColor LightHeaderDivider = new(0x0F, 0x17, 0x2A, 0x16);
    private static readonly SKColor MacDotRed = new(0xFF, 0x5F, 0x56, 0xFF);
    private static readonly SKColor MacDotYellow = new(0xFF, 0xBD, 0x2E, 0xFF);
    private static readonly SKColor MacDotGreen = new(0x27, 0xC9, 0x3F, 0xFF);

    private static void DrawBackground(SKCanvas canvas, int width, int height, BeautifyBackgroundDescriptor bg)
    {
        if (bg.Stops.Count <= 1)
        {
            BeautifyRgb solid = bg.Stops.Count == 1 ? bg.Stops[0] : new BeautifyRgb(0x11, 0x18, 0x27);
            canvas.Clear(ToSkColor(solid));
            return;
        }

        SKColor[] colors = new SKColor[bg.Stops.Count];
        float[] positions = new float[bg.Stops.Count];
        for (int i = 0; i < bg.Stops.Count; i++)
        {
            colors[i] = ToSkColor(bg.Stops[i]);
            positions[i] = (float)i / (bg.Stops.Count - 1);
        }

        using SKShader shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(width, height),
            colors,
            positions,
            SKShaderTileMode.Clamp);
        using SKPaint bgPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill, Shader = shader };
        canvas.DrawRect(0, 0, width, height, bgPaint);
    }

    private static void DrawSoftShadow(
        SKCanvas canvas,
        SKRoundRect cardRoundRect,
        BeautifyShadowPreset shadow,
        double contentScale,
        int maxOuterMargin,
        bool isLightBackground)
    {
        float scale = (float)Math.Clamp(contentScale, 0.35, 1.0);
        float marginCap = Math.Max(4f, maxOuterMargin * 0.45f);
        float toneFactor = isLightBackground ? 0.72f : 1.0f;
        bool isDeep = shadow == BeautifyShadowPreset.Deep;

        float nearDy = (isDeep ? 6f : 4f) * scale;
        float nearSigma = Math.Min((isDeep ? 9f : 6f) * scale, marginCap * 0.6f);
        byte nearAlpha = (byte)Math.Clamp((int)Math.Round((isDeep ? 64f : 42f) * toneFactor), 12, 140);

        float farDy = (isDeep ? 22f : 15f) * scale;
        float farSigma = Math.Min((isDeep ? 32f : 20f) * scale, marginCap);
        byte farAlpha = (byte)Math.Clamp((int)Math.Round((isDeep ? 104f : 66f) * toneFactor), 18, 170);

        DrawShadowLayer(canvas, cardRoundRect, farDy, farSigma, new SKColor(2, 6, 23, farAlpha));
        DrawShadowLayer(canvas, cardRoundRect, nearDy, nearSigma, new SKColor(2, 6, 23, nearAlpha));
    }

    private static void DrawShadowLayer(SKCanvas canvas, SKRoundRect roundRect, float dy, float sigma, SKColor color)
    {
        using SKImageFilter filter = SKImageFilter.CreateDropShadowOnly(0f, dy, sigma, sigma, color);
        using SKPaint paint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = SKColors.Black,
            ImageFilter = filter
        };
        canvas.DrawRoundRect(roundRect, paint);
    }

    private static void DrawMacDotsHeader(SKCanvas canvas, PixelRect cardRect, int headerHeight, bool useDarkHeader)
    {
        SKRect headerRect = new(cardRect.Left, cardRect.Top, cardRect.Right, cardRect.Top + headerHeight);
        using SKPaint bgPaint = new()
        {
            IsAntialias = false,
            Style = SKPaintStyle.Fill,
            Color = useDarkHeader ? DarkHeaderBackground : LightHeaderBackground
        };
        canvas.DrawRect(headerRect, bgPaint);

        using SKPaint dividerPaint = new()
        {
            IsAntialias = false,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = useDarkHeader ? DarkHeaderDivider : LightHeaderDivider
        };
        float dividerY = cardRect.Top + headerHeight - 0.5f;
        canvas.DrawLine(cardRect.Left, dividerY, cardRect.Right, dividerY, dividerPaint);

        if (cardRect.Width < 56 || headerHeight < 10)
        {
            return;
        }

        float dotRadius = Math.Clamp(headerHeight * 0.175f, 3.0f, 5.8f);
        float startX = cardRect.Left + Math.Max(14f, headerHeight * 0.52f);
        float gap = dotRadius * 3.1f;
        float centerY = cardRect.Top + (headerHeight * 0.5f);

        using SKPaint dotPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
        dotPaint.Color = MacDotRed;
        canvas.DrawCircle(startX, centerY, dotRadius, dotPaint);
        dotPaint.Color = MacDotYellow;
        canvas.DrawCircle(startX + gap, centerY, dotRadius, dotPaint);
        dotPaint.Color = MacDotGreen;
        canvas.DrawCircle(startX + (gap * 2f), centerY, dotRadius, dotPaint);
    }

    private static void DrawSourceImage(SKCanvas canvas, CapturedImage source, PixelRect destRect, bool isScaledOutput)
    {
        SKImageInfo srcInfo = new(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using SKImage? skImage = SKImage.FromPixelCopy(srcInfo, source.GetPixelBytes(), source.Stride);
        if (skImage is null)
        {
            throw new InvalidOperationException("Failed to create SkiaSharp source image for beautify rendering.");
        }

        bool isExactOneToOne = !isScaledOutput && destRect.Width == source.Width && destRect.Height == source.Height;
        using SKPaint imagePaint = new()
        {
            IsAntialias = !isExactOneToOne,
            FilterQuality = isExactOneToOne ? SKFilterQuality.None : SKFilterQuality.High
        };
        canvas.DrawImage(skImage, ToSkRect(destRect), imagePaint);
    }

    private static void DrawCardInnerBorder(SKCanvas canvas, SKRect cardRect, float radius, bool isLightBackground)
    {
        if (cardRect.Width < 2f || cardRect.Height < 2f)
        {
            return;
        }

        SKRect strokeRect = new(cardRect.Left + 0.5f, cardRect.Top + 0.5f, cardRect.Right - 0.5f, cardRect.Bottom - 0.5f);
        using SKPaint borderPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            Color = isLightBackground ? new SKColor(0, 0, 0, 20) : new SKColor(255, 255, 255, 41)
        };

        if (radius > 0f)
        {
            float innerRadius = Math.Max(0f, radius - 0.5f);
            using SKRoundRect strokeRRect = new(strokeRect, innerRadius, innerRadius);
            canvas.DrawRoundRect(strokeRRect, borderPaint);
        }
        else
        {
            canvas.DrawRect(strokeRect, borderPaint);
        }
    }
}
