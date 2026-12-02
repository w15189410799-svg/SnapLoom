using System.Text;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Beautify;

public sealed class ImageBeautifierTests
{
    [Fact]
    public void Render_AllEightBackgroundPresets_SucceedWithOpaqueAlphaAndExpectedColors()
    {
        CapturedImage source = CreateSolidImage(160, 120, r: 220, g: 50, b: 60);
        Assert.Equal(8, BeautifyBackgroundCatalog.All.Count);

        foreach (BeautifyBackgroundDescriptor preset in BeautifyBackgroundCatalog.All)
        {
            BeautifyOptions options = BeautifyOptions.Default with
            {
                Background = preset.Preset,
                Padding = BeautifyPaddingPreset.Balanced,
                Shadow = BeautifyShadowPreset.Soft
            };

            BeautifyLayoutResult layout = BeautifyLayoutMath.ComputeLayout(source.Width, source.Height, options);
            CapturedImage output = ImageBeautifier.Render(source, options);

            Assert.Equal(layout.CanvasWidth, output.Width);
            Assert.Equal(layout.CanvasHeight, output.Height);
            AssertAllPixelsOpaque(output);

            // 验证左上角背景接近首色标，中心区域精准呈现源图颜色。
            (byte topB, byte topG, byte topR, byte topA) = ReadPixel(output, 1, 1);
            Assert.Equal(255, topA);
            BeautifyRgb expectedStart = preset.Stops[0];
            Assert.InRange(Math.Abs(topR - expectedStart.R), 0, 8);
            Assert.InRange(Math.Abs(topG - expectedStart.G), 0, 8);
            Assert.InRange(Math.Abs(topB - expectedStart.B), 0, 8);

            int cx = layout.ImageRect.Left + (layout.ImageRect.Width / 2);
            int cy = layout.ImageRect.Top + (layout.ImageRect.Height / 2);
            (byte cB, byte cG, byte cR, byte cA) = ReadPixel(output, cx, cy);
            Assert.Equal((60, 50, 220, 255), (cB, cG, cR, cA));
        }
    }

    [Fact]
    public void Render_RoundedCorners_RevealBackgroundOutsideCardCorner()
    {
        CapturedImage source = CreateSolidImage(160, 120, r: 240, g: 30, b: 30);
        BeautifyOptions options = new()
        {
            Background = BeautifyBackgroundPreset.PureWhite,
            Padding = BeautifyPaddingPreset.Compact,
            CornerRadius = BeautifyCornerRadiusPreset.Large,
            Shadow = BeautifyShadowPreset.None,
            AspectRatio = BeautifyAspectRatio.Auto,
            WindowChrome = BeautifyWindowChromeStyle.None
        };

        BeautifyLayoutResult layout = BeautifyLayoutMath.ComputeLayout(source.Width, source.Height, options);
        CapturedImage output = ImageBeautifier.Render(source, options);

        // CardRect 左上角顶点 (Left+1, Top+1) 处于 24px 大圆角外侧，应露出纯白背景而非红色源图。
        (byte cornerB, byte cornerG, byte cornerR, _) = ReadPixel(output, layout.CardRect.Left + 1, layout.CardRect.Top + 1);
        Assert.InRange(cornerR, 245, 255);
        Assert.InRange(cornerG, 245, 255);
        Assert.InRange(cornerB, 245, 255);

        // 卡片中心仍为源图纯红。
        (byte midB, byte midG, byte midR, _) = ReadPixel(output, layout.ImageRect.Left + 80, layout.ImageRect.Top + 60);
        Assert.Equal((30, 30, 240), (midB, midG, midR));
    }

    [Fact]
    public void Render_MacDotsChrome_AdaptsHeaderToneToSourceTopEdgeBrightness()
    {
        BeautifyOptions options = BeautifyOptions.Default with
        {
            Background = BeautifyBackgroundPreset.PureCharcoal,
            Padding = BeautifyPaddingPreset.Compact,
            CornerRadius = BeautifyCornerRadiusPreset.Sharp,
            Shadow = BeautifyShadowPreset.None,
            WindowChrome = BeautifyWindowChromeStyle.MacDots
        };

        CapturedImage darkSource = CreateSolidImage(240, 160, r: 18, g: 22, b: 30);
        CapturedImage lightSource = CreateSolidImage(240, 160, r: 248, g: 250, b: 252);
        BeautifyLayoutResult layout = BeautifyLayoutMath.ComputeLayout(240, 160, options);

        CapturedImage darkOut = ImageBeautifier.Render(darkSource, options);
        CapturedImage lightOut = ImageBeautifier.Render(lightSource, options);

        int sampleX = layout.CardRect.Left + (layout.CardRect.Width / 2);
        int sampleY = layout.CardRect.Top + (layout.ChromeHeaderHeight / 2);

        (byte dB, byte dG, byte dR, _) = ReadPixel(darkOut, sampleX, sampleY);
        (byte lB, byte lG, byte lR, _) = ReadPixel(lightOut, sampleX, sampleY);

        // 暗源图配 #1E242E 深顶栏，亮源图配 #F3F4F6 浅顶栏。
        Assert.InRange(dR, 24, 36);
        Assert.InRange(dG, 30, 42);
        Assert.InRange(dB, 40, 52);

        Assert.InRange(lR, 238, 248);
        Assert.InRange(lG, 239, 249);
        Assert.InRange(lB, 241, 251);

        // 校验左侧红点存在（顶栏左侧偏红像素）。
        int dotX = layout.CardRect.Left + (int)Math.Round(Math.Max(14f, layout.ChromeHeaderHeight * 0.52f));
        (byte dotB, byte dotG, byte dotR, _) = ReadPixel(darkOut, dotX, sampleY);
        Assert.True(dotR > 220 && dotR > dotG + 100 && dotR > dotB + 100);
    }

    [Fact]
    public void RenderPreview_LargeSourceImage_DownsamplesWithinPreviewCap()
    {
        CapturedImage large = CreateSolidImage(2400, 1600, r: 40, g: 120, b: 200);
        BeautifyOptions options = BeautifyOptions.Default with
        {
            Padding = BeautifyPaddingPreset.Compact,
            AspectRatio = BeautifyAspectRatio.Auto
        };

        CapturedImage preview = ImageBeautifier.RenderPreview(large, options, maxPreviewEdge: 600);

        Assert.InRange(Math.Max(preview.Width, preview.Height), 1, 600);
        AssertAllPixelsOpaque(preview);
    }

    [Theory]
    [InlineData(3840, 2160, BeautifyPaddingPreset.Balanced, BeautifyAspectRatio.Auto, 600)]
    [InlineData(1200, 1200, BeautifyPaddingPreset.Spacious, BeautifyAspectRatio.Ratio16x9, 1200)]
    [InlineData(1200, 12000, BeautifyPaddingPreset.Balanced, BeautifyAspectRatio.Ratio16x9, 600)]
    public void RenderPreview_4KLongAndFixedAspectRatio_StrictlyCapsEdgeAndMatchesFullExportProportions(
        int sourceWidth,
        int sourceHeight,
        BeautifyPaddingPreset padding,
        BeautifyAspectRatio aspectRatio,
        int maxPreviewEdge)
    {
        CapturedImage source = CreateSolidImage(sourceWidth, sourceHeight, r: 235, g: 30, b: 30);
        BeautifyOptions options = new()
        {
            Background = BeautifyBackgroundPreset.PureWhite,
            Padding = padding,
            CornerRadius = BeautifyCornerRadiusPreset.Sharp,
            Shadow = BeautifyShadowPreset.None,
            AspectRatio = aspectRatio,
            WindowChrome = BeautifyWindowChromeStyle.None
        };

        BeautifyLayoutResult fullLayout = BeautifyLayoutMath.ComputeLayout(sourceWidth, sourceHeight, options);
        CapturedImage preview = ImageBeautifier.RenderPreview(source, options, maxPreviewEdge);

        Assert.InRange(Math.Max(preview.Width, preview.Height), 1, maxPreviewEdge);
        AssertAllPixelsOpaque(preview);

        double fullRatio = (double)fullLayout.CanvasWidth / fullLayout.CanvasHeight;
        double previewRatio = (double)preview.Width / preview.Height;
        Assert.InRange(Math.Abs(previewRatio - fullRatio), 0.0, 0.015);

        (int redWidth, int redHeight) = MeasureRedContentSpan(preview);
        double expectedWidthFraction = (double)fullLayout.ImageRect.Width / fullLayout.CanvasWidth;
        double expectedHeightFraction = (double)fullLayout.ImageRect.Height / fullLayout.CanvasHeight;
        double actualWidthFraction = (double)redWidth / preview.Width;
        double actualHeightFraction = (double)redHeight / preview.Height;

        Assert.InRange(Math.Abs(actualWidthFraction - expectedWidthFraction), 0.0, 0.02);
        Assert.InRange(Math.Abs(actualHeightFraction - expectedHeightFraction), 0.0, 0.02);
    }

    [Fact]
    public void AppConfig_BeautifyOptions_RoundTripsJsonAndDefaultsMissingLegacyField()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoomBeautifyCfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");

            // 模拟旧版 config.json（无 beautify 字段），验证向后兼容默认初始化且 SchemaVersion 保持 1。
            const string legacyJson = """
            {
              "schemaVersion": 1,
              "idleDestroyTimeoutSeconds": 180
            }
            """;
            File.WriteAllText(configPath, legacyJson, Encoding.UTF8);

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult legacyLoad = store.Load();
            Assert.True(legacyLoad.LoadedFromDisk);
            Assert.False(legacyLoad.RecoveredFromCorruption);
            Assert.Equal(1, legacyLoad.Config.SchemaVersion);
            Assert.Equal(BeautifyOptions.Default, legacyLoad.Config.Beautify);

            // 保存自定义 Beautify 偏好并重新读取校验往返一致。
            BeautifyOptions custom = new()
            {
                Background = BeautifyBackgroundPreset.SunsetCoral,
                Padding = BeautifyPaddingPreset.Spacious,
                CornerRadius = BeautifyCornerRadiusPreset.Large,
                Shadow = BeautifyShadowPreset.Deep,
                AspectRatio = BeautifyAspectRatio.Ratio16x9,
                WindowChrome = BeautifyWindowChromeStyle.MacDots
            };

            store.Save(legacyLoad.Config with { Beautify = custom });
            AppConfigLoadResult reloaded = store.Load();
            Assert.True(reloaded.LoadedFromDisk);
            Assert.Equal(custom, reloaded.Config.Beautify);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static CapturedImage CreateSolidImage(int width, int height, byte r, byte g, byte b)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private static (byte B, byte G, byte R, byte A) ReadPixel(CapturedImage image, int x, int y)
    {
        ReadOnlySpan<byte> bytes = image.GetPixelBytes();
        int idx = (y * image.Stride) + (x * 4);
        return (bytes[idx], bytes[idx + 1], bytes[idx + 2], bytes[idx + 3]);
    }

    private static (int Width, int Height) MeasureRedContentSpan(CapturedImage image)
    {
        ReadOnlySpan<byte> bytes = image.GetPixelBytes();
        int minX = image.Width;
        int maxX = -1;
        int minY = image.Height;
        int maxY = -1;

        for (int y = 0; y < image.Height; y++)
        {
            int rowStart = y * image.Stride;
            for (int x = 0; x < image.Width; x++)
            {
                int idx = rowStart + (x * 4);
                byte b = bytes[idx];
                byte g = bytes[idx + 1];
                byte r = bytes[idx + 2];
                if (r > 180 && g < 100 && b < 100)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        Assert.True(maxX >= minX && maxY >= minY, "Expected red card content to be visible in preview output.");
        return (maxX - minX + 1, maxY - minY + 1);
    }

    private static void AssertAllPixelsOpaque(CapturedImage image)
    {
        ReadOnlySpan<byte> bytes = image.GetPixelBytes();
        for (int y = 0; y < image.Height; y++)
        {
            int rowStart = y * image.Stride;
            for (int x = 0; x < image.Width; x++)
            {
                Assert.Equal(255, bytes[rowStart + (x * 4) + 3]);
            }
        }
    }
}
