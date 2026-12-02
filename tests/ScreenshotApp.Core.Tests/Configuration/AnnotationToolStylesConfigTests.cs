using System.Text.Json;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using Xunit;

namespace ScreenshotApp.Core.Tests.Configuration;

public sealed class AnnotationToolStylesConfigTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsAllSevenToolStyles_AndOmitsColorHexForColorlessTools()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            AnnotationToolStyleSet customSet = new()
            {
                Shape = new AnnotationToolStyle(AnnotationColor.Blue, AnnotationSizePreset.Large),
                Line = new AnnotationToolStyle(AnnotationColor.Green, AnnotationSizePreset.Small),
                Pen = new AnnotationToolStyle(AnnotationColor.White, AnnotationSizePreset.Medium),
                Highlighter = new AnnotationToolStyle(AnnotationColor.Red, AnnotationSizePreset.Large),
                MosaicSizePreset = AnnotationSizePreset.Small,
                Text = new AnnotationToolStyle(AnnotationColor.Black, AnnotationSizePreset.Large),
                EraserSizePreset = AnnotationSizePreset.Large
            };

            AppConfig config = AppConfig.CreateDefault() with
            {
                Annotation = new AnnotationPreferences
                {
                    ToolStyles = AnnotationToolStylesPreferences.FromToolStyleSet(customSet)
                }
            };

            Assert.True(store.TrySave(config, out string? error));
            Assert.Null(error);

            // 校验 JSON 结构：mosaic / eraser 绝不序列化无意义的 colorHex
            string rawJson = File.ReadAllText(configPath);
            using (JsonDocument doc = JsonDocument.Parse(rawJson))
            {
                JsonElement toolStyles = doc.RootElement.GetProperty("annotation").GetProperty("toolStyles");
                JsonElement mosaic = toolStyles.GetProperty("mosaic");
                JsonElement eraser = toolStyles.GetProperty("eraser");
                Assert.False(mosaic.TryGetProperty("colorHex", out _));
                Assert.False(eraser.TryGetProperty("colorHex", out _));
                Assert.Equal("Small", mosaic.GetProperty("sizePreset").GetString());
                Assert.Equal("Large", eraser.GetProperty("sizePreset").GetString());
            }

            AppConfigLoadResult loaded = store.Load();
            Assert.True(loaded.LoadedFromDisk);
            Assert.False(loaded.RecoveredFromCorruption);
            Assert.Equal(customSet, loaded.Config.Annotation.GetEffectiveToolStyles().ToToolStyleSet());
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_LegacyConfigWithoutToolStylesOrNull_MigratesSmoothlyWithHighlighterDefault()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string[] legacyPayloads =
            [
                """
                {
                  "schemaVersion": 1,
                  "annotation": {
                    "colorHex": "#22C55E",
                    "sizePreset": "Small",
                    "pickerColorFormat": "Rgb"
                  }
                }
                """,
                """
                {
                  "schemaVersion": 1,
                  "annotation": {
                    "colorHex": "#22C55E",
                    "sizePreset": "Small",
                    "toolStyles": null
                  }
                }
                """
            ];

            foreach (string json in legacyPayloads)
            {
                string configPath = Path.Combine(tempDir, $"legacy_{Guid.NewGuid():N}.json");
                File.WriteAllText(configPath, json);

                JsonAppConfigStore store = new(configPath);
                AppConfigLoadResult result = store.Load();

                Assert.True(result.LoadedFromDisk);
                Assert.False(result.RecoveredFromCorruption);
                Assert.Null(result.WarningMessage);
                Assert.Empty(Directory.GetFiles(tempDir, "*.bak"));

                AnnotationToolStylesPreferences styles = result.Config.Annotation.GetEffectiveToolStyles();
                // 通用工具平滑继承旧顶层 colorHex / sizePreset
                Assert.Equal(AnnotationColor.Green, styles.GetColor(AnnotationToolGroup.Shape));
                Assert.Equal(AnnotationSizePreset.Small, styles.GetSizePreset(AnnotationToolGroup.Shape));
                Assert.Equal(AnnotationColor.Green, styles.GetColor(AnnotationToolGroup.Line));
                Assert.Equal(AnnotationSizePreset.Small, styles.GetSizePreset(AnnotationToolGroup.Line));
                Assert.Equal(AnnotationColor.Green, styles.GetColor(AnnotationToolGroup.Pen));
                Assert.Equal(AnnotationSizePreset.Small, styles.GetSizePreset(AnnotationToolGroup.Pen));
                Assert.Equal(AnnotationColor.Green, styles.GetColor(AnnotationToolGroup.Text));
                Assert.Equal(AnnotationSizePreset.Small, styles.GetSizePreset(AnnotationToolGroup.Text));
                Assert.Equal(AnnotationSizePreset.Small, styles.GetSizePreset(AnnotationToolGroup.Mosaic));
                Assert.Equal(AnnotationSizePreset.Small, styles.GetSizePreset(AnnotationToolGroup.Eraser));

                // 记号笔自动初始化为专属开箱默认值 Amber + Large
                Assert.Equal(AnnotationColor.Amber, styles.GetColor(AnnotationToolGroup.Highlighter));
                Assert.Equal(AnnotationSizePreset.Large, styles.GetSizePreset(AnnotationToolGroup.Highlighter));
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_PartialOrInvalidToolStyles_NormalizesPerToolWithoutCorruptingValidEntries()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "partial_bad.json");
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "annotation": {
                    "colorHex": "#22C55E",
                    "sizePreset": "Small",
                    "toolStyles": {
                      "shape": { "colorHex": "#00a8ff", "sizePreset": "Large" },
                      "highlighter": { "colorHex": "not-a-hex", "sizePreset": "GiantInvalid" },
                      "pen": { "colorHex": "#8022c55e" },
                      "mosaic": null,
                      "eraser": { "sizePreset": 999 }
                    }
                  }
                }
                """);

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult result = store.Load();

            Assert.True(result.LoadedFromDisk);
            Assert.False(result.RecoveredFromCorruption);
            Assert.Empty(Directory.GetFiles(tempDir, "*.bak"));

            AnnotationToolStylesPreferences styles = result.Config.Annotation.GetEffectiveToolStyles();

            // 已有 toolStyles 时以 toolStyles 为准，合法项保留
            Assert.Equal(AnnotationColor.Blue, styles.GetColor(AnnotationToolGroup.Shape));
            Assert.Equal(AnnotationSizePreset.Large, styles.GetSizePreset(AnnotationToolGroup.Shape));
            Assert.Equal("#00A8FF", styles.Shape.ColorHex);

            // 非法值与非法枚举精准回退至 Highlighter 专属默认 Amber + Large
            Assert.Equal(AnnotationColor.Amber, styles.GetColor(AnnotationToolGroup.Highlighter));
            Assert.Equal(AnnotationSizePreset.Large, styles.GetSizePreset(AnnotationToolGroup.Highlighter));

            // 8 位 ARGB 兼容解析 + 缺失 sizePreset 回退 Pen 专属默认 Medium
            Assert.Equal(AnnotationColor.Green, styles.GetColor(AnnotationToolGroup.Pen));
            Assert.Equal(AnnotationSizePreset.Medium, styles.GetSizePreset(AnnotationToolGroup.Pen));

            // 缺失的 line / text 与 null/越界的 mosaic / eraser 各自回退专属默认，不继承顶层旧字段
            Assert.Equal(AnnotationColor.Red, styles.GetColor(AnnotationToolGroup.Line));
            Assert.Equal(AnnotationSizePreset.Medium, styles.GetSizePreset(AnnotationToolGroup.Line));
            Assert.Equal(AnnotationColor.Red, styles.GetColor(AnnotationToolGroup.Text));
            Assert.Equal(AnnotationSizePreset.Medium, styles.GetSizePreset(AnnotationToolGroup.Text));
            Assert.Equal(AnnotationSizePreset.Medium, styles.GetSizePreset(AnnotationToolGroup.Mosaic));
            Assert.Equal(AnnotationSizePreset.Medium, styles.GetSizePreset(AnnotationToolGroup.Eraser));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static string CreateTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ScreenshotApp_ToolStyleCfgTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup race.
        }
    }
}
