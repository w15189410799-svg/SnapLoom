using System.IO;
using System.Text;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Imaging;

public sealed class ExportPreferencesAndEncoderTests
{
    [Fact]
    public void ExportPreferences_DefaultsAndNormalize_ClampQualityFormatTemplateAndDirectory()
    {
        ExportPreferences defaults = new ExportPreferences().Normalize();
        Assert.Equal(ExportImageFormat.Png, defaults.DefaultFormat);
        Assert.Equal(90, defaults.LossyQuality);
        Assert.Equal("SnapLoom_{yyyyMMdd}_{HHmmss}", defaults.FileNameTemplate);
        Assert.Null(defaults.QuickSaveDirectory);
        Assert.False(defaults.AutoSaveOnCopy);

        string overlongTemplate = new('A', 200);
        ExportPreferences raw = new()
        {
            DefaultFormat = (ExportImageFormat)999,
            LossyQuality = 12,
            FileNameTemplate = "   \t  ",
            QuickSaveDirectory = "   ",
            AutoSaveOnCopy = true
        };
        ExportPreferences normalizedLow = raw.Normalize();
        Assert.Equal(ExportImageFormat.Png, normalizedLow.DefaultFormat);
        Assert.Equal(50, normalizedLow.LossyQuality);
        Assert.Equal(ExportPreferences.DefaultFileNameTemplate, normalizedLow.FileNameTemplate);
        Assert.Null(normalizedLow.QuickSaveDirectory);
        Assert.True(normalizedLow.AutoSaveOnCopy);

        ExportPreferences normalizedHigh = new ExportPreferences
        {
            DefaultFormat = ExportImageFormat.Webp,
            LossyQuality = 140,
            FileNameTemplate = "\u200B" + overlongTemplate + "\r\n",
            QuickSaveDirectory = @"  D:\Captures\SnapLoom  "
        }.Normalize();

        Assert.Equal(ExportImageFormat.Webp, normalizedHigh.DefaultFormat);
        Assert.Equal(100, normalizedHigh.LossyQuality);
        Assert.Equal(ExportPreferences.MaxFileNameTemplateLength, normalizedHigh.FileNameTemplate.Length);
        Assert.Equal(@"D:\Captures\SnapLoom", normalizedHigh.QuickSaveDirectory);
    }

    [Fact]
    public void ExportPreferences_QuickSaveDirectory_RejectsRelativeOrInvalidPathsAndCanonicalizesAbsolutePaths()
    {
        string[] invalidOrRelative =
        [
            "calc.exe",
            "exports",
            @".\exports",
            @"..\outside",
            @"\rooted_without_drive",
            @"C:drive_relative",
            @"C:\Captures\bad<dir>",
            @"C:\Captures\bad|dir",
            @"C:\Captures\bad*dir",
            @"C:\Captures\bad?dir",
            "C:\\Captures\\bad\"dir",
            @"C:\Captures\ads:stream",
            @"\\.\COM1",
            @"\\?\C:\Captures"
        ];

        foreach (string raw in invalidOrRelative)
        {
            ExportPreferences normalized = new ExportPreferences { QuickSaveDirectory = raw }.Normalize();
            Assert.Null(normalized.QuickSaveDirectory);
        }

        Assert.Equal(
            @"D:\Captures\SnapLoom",
            new ExportPreferences { QuickSaveDirectory = @"  D:\Captures\SnapLoom\  " }.Normalize().QuickSaveDirectory);
        Assert.Equal(
            @"D:\Captures\SnapLoom",
            new ExportPreferences { QuickSaveDirectory = "D:/Captures/Sub/../SnapLoom" }.Normalize().QuickSaveDirectory);
        Assert.Equal(
            @"D:\",
            new ExportPreferences { QuickSaveDirectory = @"D:\" }.Normalize().QuickSaveDirectory);
        Assert.Equal(
            @"\\server\share\Captures",
            new ExportPreferences { QuickSaveDirectory = @"\\server\share\Captures\" }.Normalize().QuickSaveDirectory);
    }

    [Fact]
    public void JsonAppConfigStore_LegacyConfigWithoutExportSection_LoadsWithDefaultsAndPersistsRoundTrip()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_ExportCfg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            const string legacyJson = """
            {
              "schemaVersion": 1,
              "idleDestroyTimeoutSeconds": 300
            }
            """;
            File.WriteAllText(configPath, legacyJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult loaded = store.Load();
            Assert.True(loaded.LoadedFromDisk);
            Assert.False(loaded.RecoveredFromCorruption);
            Assert.Equal(ExportImageFormat.Png, loaded.Config.Export.DefaultFormat);
            Assert.Equal(90, loaded.Config.Export.LossyQuality);
            Assert.Equal(ExportPreferences.DefaultFileNameTemplate, loaded.Config.Export.FileNameTemplate);
            Assert.Null(loaded.Config.Export.QuickSaveDirectory);
            Assert.False(loaded.Config.Export.AutoSaveOnCopy);

            AppConfig updated = loaded.Config with
            {
                Export = new ExportPreferences
                {
                    DefaultFormat = ExportImageFormat.Webp,
                    LossyQuality = 85,
                    FileNameTemplate = "Shot_{yyyyMMdd}_{window}",
                    QuickSaveDirectory = tempDir,
                    AutoSaveOnCopy = true
                }
            };
            store.Save(updated);

            AppConfigLoadResult reloaded = store.Load();
            Assert.Equal(ExportImageFormat.Webp, reloaded.Config.Export.DefaultFormat);
            Assert.Equal(85, reloaded.Config.Export.LossyQuality);
            Assert.Equal("Shot_{yyyyMMdd}_{window}", reloaded.Config.Export.FileNameTemplate);
            Assert.Equal(tempDir, reloaded.Config.Export.QuickSaveDirectory);
            Assert.True(reloaded.Config.Export.AutoSaveOnCopy);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ImageExporter_EncodesPngJpegAndLossyWebpWithValidMagicBytesAndClampsWebp100To95()
    {
        CapturedImage sample = CreateGradientImage(48, 32);

        byte[] png = ImageExporter.Encode(sample, ExportImageFormat.Png, lossyQuality: 80);
        Assert.True(png.Length > 8);
        Assert.Equal((byte)0x89, png[0]);
        Assert.Equal((byte)0x50, png[1]);
        Assert.Equal((byte)0x4E, png[2]);
        Assert.Equal((byte)0x47, png[3]);

        byte[] jpeg = ImageExporter.Encode(sample, ExportImageFormat.Jpeg, lossyQuality: 88);
        Assert.True(jpeg.Length > 4);
        Assert.Equal((byte)0xFF, jpeg[0]);
        Assert.Equal((byte)0xD8, jpeg[1]);
        Assert.Equal((byte)0xFF, jpeg[2]);

        Assert.Equal(95, ImageExporter.ClampQuality(ExportImageFormat.Webp, 100));
        Assert.Equal(50, ImageExporter.ClampQuality(ExportImageFormat.Webp, 10));
        Assert.Equal(100, ImageExporter.ClampQuality(ExportImageFormat.Jpeg, 100));

        byte[] webp95 = ImageExporter.Encode(sample, ExportImageFormat.Webp, lossyQuality: 95);
        byte[] webp100 = ImageExporter.Encode(sample, ExportImageFormat.Webp, lossyQuality: 100);
        Assert.True(webp100.Length > 12);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(webp100, 0, 4));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(webp100, 8, 4));
        Assert.Equal(webp95, webp100);

        CapturedImage? decodedWebp = ImageCodec.DecodeImage(webp100);
        Assert.NotNull(decodedWebp);
        Assert.Equal(48, decodedWebp!.Width);
        Assert.Equal(32, decodedWebp.Height);
    }

    [Fact]
    public void ImageExporter_ExtensionAndDialogFormatResolution_PrioritizesExplicitPathExtension()
    {
        Assert.Equal(".png", ImageExporter.GetDefaultExtension(ExportImageFormat.Png));
        Assert.Equal(".jpg", ImageExporter.GetDefaultExtension(ExportImageFormat.Jpeg));
        Assert.Equal(".webp", ImageExporter.GetDefaultExtension(ExportImageFormat.Webp));

        Assert.Equal(ExportImageFormat.Jpeg, ImageExporter.ResolveFormatFromPath(@"C:\a\shot.jpeg", ExportImageFormat.Png));
        Assert.Equal(ExportImageFormat.Jpeg, ImageExporter.ResolveFormatFromPath(@"C:\a\shot.JPG", ExportImageFormat.Png));
        Assert.Equal(ExportImageFormat.Webp, ImageExporter.ResolveFormatFromPath(@"C:\a\shot.webp", ExportImageFormat.Png));
        Assert.Equal(ExportImageFormat.Png, ImageExporter.ResolveFormatFromPath(@"C:\a\shot.png", ExportImageFormat.Webp));
        Assert.Equal(ExportImageFormat.Webp, ImageExporter.ResolveFormatFromPath(@"C:\a\shot.bmp", ExportImageFormat.Webp));

        // 用户在 PNG FilterIndex=1 弹窗里手动改为 .webp 或 .jpg 时，严格以最终扩展名为准
        Assert.Equal(ExportImageFormat.Webp, ImageExporter.ResolveFormatFromDialog(@"C:\a\manual.webp", filterIndex: 1, ExportImageFormat.Png));
        Assert.Equal(ExportImageFormat.Jpeg, ImageExporter.ResolveFormatFromDialog(@"C:\a\manual.jpg", filterIndex: 1, ExportImageFormat.Png));
        Assert.Equal(ExportImageFormat.Webp, ImageExporter.ResolveFormatFromDialog(@"C:\a\noext", filterIndex: 3, ExportImageFormat.Png));
    }

    [Fact]
    public void ExportPreferences_IndependentJpegAndWebpQuality_FallbackFromLegacyAndClampIndependently()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_ExportQuality_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. 旧版 config.json 仅含 lossyQuality=98：JPEG 回退 98，WebP 平滑回退并钳位 95
            string configPath = Path.Combine(tempDir, "config.json");
            const string legacyLossyJson = """
            {
              "schemaVersion": 1,
              "export": {
                "defaultFormat": "Webp",
                "lossyQuality": 98
              }
            }
            """;
            File.WriteAllText(configPath, legacyLossyJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult loaded = store.Load();
            Assert.True(loaded.LoadedFromDisk);
            Assert.Null(loaded.Config.Export.JpegQuality);
            Assert.Null(loaded.Config.Export.WebpQuality);
            Assert.Equal(98, loaded.Config.Export.GetEffectiveJpegQuality());
            Assert.Equal(95, loaded.Config.Export.GetEffectiveWebpQuality());
            Assert.Equal(100, loaded.Config.Export.GetEffectiveQuality(ExportImageFormat.Png));

            // 2. 独立保存 JpegQuality=96 与 WebpQuality=76（且越界 WebpQuality=100 自动钳位 95）
            ExportPreferences clamped = new ExportPreferences
            {
                LossyQuality = 90,
                JpegQuality = 115,
                WebpQuality = 100
            }.Normalize();
            Assert.Equal(100, clamped.JpegQuality);
            Assert.Equal(95, clamped.WebpQuality);

            AppConfig updated = loaded.Config with
            {
                Export = loaded.Config.Export with
                {
                    DefaultFormat = ExportImageFormat.Jpeg,
                    JpegQuality = 96,
                    WebpQuality = 76
                }
            };
            store.Save(updated);

            AppConfigLoadResult reloaded = store.Load();
            Assert.Equal(96, reloaded.Config.Export.JpegQuality);
            Assert.Equal(76, reloaded.Config.Export.WebpQuality);
            Assert.Equal(96, reloaded.Config.Export.GetEffectiveJpegQuality());
            Assert.Equal(76, reloaded.Config.Export.GetEffectiveWebpQuality());
            Assert.Equal(96, reloaded.Config.Export.GetEffectiveQuality(ExportImageFormat.Jpeg));
            Assert.Equal(76, reloaded.Config.Export.GetEffectiveQuality(ExportImageFormat.Webp));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ExportPreferences_DefaultSaveToQuickSaveDirectory_DefaultsFalseAndRoundTripsSafely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_DefaultQuickSave_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            ExportPreferences defaults = new ExportPreferences().Normalize();
            Assert.False(defaults.DefaultSaveToQuickSaveDirectory);

            ExportPreferences enabled = (defaults with { DefaultSaveToQuickSaveDirectory = true }).Normalize();
            Assert.True(enabled.DefaultSaveToQuickSaveDirectory);

            // 旧版 config.json 不含 defaultSaveToQuickSaveDirectory 字段时平滑默认为 false
            string configPath = Path.Combine(tempDir, "config.json");
            const string legacyJson = """
            {
              "schemaVersion": 1,
              "export": {
                "defaultFormat": "Png",
                "autoSaveOnCopy": false
              }
            }
            """;
            File.WriteAllText(configPath, legacyJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult loaded = store.Load();
            Assert.True(loaded.LoadedFromDisk);
            Assert.False(loaded.RecoveredFromCorruption);
            Assert.False(loaded.Config.Export.DefaultSaveToQuickSaveDirectory);

            store.Save(loaded.Config with
            {
                Export = loaded.Config.Export with { DefaultSaveToQuickSaveDirectory = true }
            });
            AppConfigLoadResult reloaded = store.Load();
            Assert.True(reloaded.Config.Export.DefaultSaveToQuickSaveDirectory);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static CapturedImage CreateGradientImage(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * stride) + (x * 4);
                pixels[i] = (byte)((x * 5) % 256);
                pixels[i + 1] = (byte)((y * 7) % 256);
                pixels[i + 2] = (byte)(((x + y) * 3) % 256);
                pixels[i + 3] = 255;
            }
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }
}
