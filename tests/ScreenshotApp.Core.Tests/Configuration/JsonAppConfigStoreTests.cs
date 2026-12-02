using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Configuration;

public sealed class JsonAppConfigStoreTests
{
    [Fact]
    public void Load_WhenFileDoesNotExist_ReturnsDefaultConfig()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "nested", "config.json");
            JsonAppConfigStore store = new(configPath);

            AppConfigLoadResult result = store.Load();

            Assert.False(result.LoadedFromDisk);
            Assert.False(result.RecoveredFromCorruption);
            Assert.Null(result.WarningMessage);
            Assert.Equal(HotkeyBinding.DefaultF1, result.Config.CaptureHotkey.ToHotkeyBinding());
            Assert.Equal(AppConfig.DefaultIdleDestroyTimeoutSeconds, result.Config.IdleDestroyTimeoutSeconds);
            Assert.Null(result.Config.LastSaveDirectory);
            Assert.Equal(CollageLayout.Vertical, result.Config.Queue.CollageLayout);
            Assert.True(result.Config.Queue.ShowCollageStepBadges);
            Assert.Equal(AiPathFormatMode.NewLineList, result.Config.Queue.PathFormatMode);
            Assert.False(result.Config.Queue.ClearQueueAfterDelivery);
            Assert.Equal(AnnotationColor.Red, result.Config.Annotation.GetColor());
            Assert.Equal(AnnotationSizePreset.Medium, result.Config.Annotation.SizePreset);
            Assert.Equal(ColorFormatMode.Hex, result.Config.Annotation.PickerColorFormat);
            Assert.Equal(AnnotationShapeKind.Rectangle, result.Config.Annotation.ShapeKind);
            Assert.Equal(AnnotationShapeFillMode.Stroke, result.Config.Annotation.ShapeFillMode);
            Assert.Equal(AnnotationLineKind.Arrow, result.Config.Annotation.LineKind);
            Assert.Equal(AnnotationRegionDrawMode.Brush, result.Config.Annotation.MosaicDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Brush, result.Config.Annotation.HighlighterDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Brush, result.Config.Annotation.EraserDrawMode);
            Assert.Equal(AutoScrollSpeedPreset.Normal, result.Config.Scrolling.SpeedPreset);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllPreferences_WithoutLeavingTempFiles()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            AppConfig original = new()
            {
                CaptureHotkey = HotkeyConfig.FromHotkeyBinding(HotkeyBinding.CtrlShiftA),
                IdleDestroyTimeoutSeconds = 600,
                LastSaveDirectory = @"D:\Captures\Daily",
                Queue = new QueuePreferences
                {
                    CollageLayout = CollageLayout.GridTwoColumn,
                    ShowCollageStepBadges = false,
                    PathFormatMode = AiPathFormatMode.AtMention,
                    ClearQueueAfterDelivery = true
                },
                Annotation = new AnnotationPreferences
                {
                    ColorHex = AnnotationPreferences.FormatColorHex(AnnotationColor.Blue),
                    SizePreset = AnnotationSizePreset.Large,
                    PickerColorFormat = ColorFormatMode.Rgb,
                    ShapeKind = AnnotationShapeKind.RoundedRectangle,
                    ShapeFillMode = AnnotationShapeFillMode.Fill,
                    LineKind = AnnotationLineKind.Line,
                    MosaicDrawMode = AnnotationRegionDrawMode.Rectangle,
                    HighlighterDrawMode = AnnotationRegionDrawMode.Rectangle,
                    EraserDrawMode = AnnotationRegionDrawMode.Rectangle
                },
                Scrolling = new ScrollingPreferences
                {
                    SpeedPreset = AutoScrollSpeedPreset.Slow
                }
            };

            Assert.True(store.TrySave(original, out string? error));
            Assert.Null(error);
            Assert.True(File.Exists(configPath));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            string rawJson = File.ReadAllText(configPath);
            Assert.Contains("\"GridTwoColumn\"", rawJson, StringComparison.Ordinal);
            Assert.Contains("\"AtMention\"", rawJson, StringComparison.Ordinal);
            Assert.Contains("\"#00A8FF\"", rawJson, StringComparison.Ordinal);
            Assert.Contains("\"RoundedRectangle\"", rawJson, StringComparison.Ordinal);
            Assert.Contains("\"Fill\"", rawJson, StringComparison.Ordinal);
            Assert.Contains("\"Slow\"", rawJson, StringComparison.Ordinal);

            AppConfigLoadResult loaded = store.Load();
            Assert.True(loaded.LoadedFromDisk);
            Assert.False(loaded.RecoveredFromCorruption);
            Assert.Equal(HotkeyBinding.CtrlShiftA, loaded.Config.CaptureHotkey.ToHotkeyBinding());
            Assert.Equal(600, loaded.Config.IdleDestroyTimeoutSeconds);
            Assert.Equal(TimeSpan.FromMinutes(10), loaded.Config.GetIdleDestroyTimeout());
            Assert.Equal(@"D:\Captures\Daily", loaded.Config.LastSaveDirectory);
            Assert.Equal(CollageLayout.GridTwoColumn, loaded.Config.Queue.CollageLayout);
            Assert.False(loaded.Config.Queue.ShowCollageStepBadges);
            Assert.Equal(AiPathFormatMode.AtMention, loaded.Config.Queue.PathFormatMode);
            Assert.True(loaded.Config.Queue.ClearQueueAfterDelivery);
            Assert.Equal(AnnotationColor.Blue, loaded.Config.Annotation.GetColor());
            Assert.Equal(AnnotationSizePreset.Large, loaded.Config.Annotation.SizePreset);
            Assert.Equal(ColorFormatMode.Rgb, loaded.Config.Annotation.PickerColorFormat);
            Assert.Equal(AnnotationShapeKind.RoundedRectangle, loaded.Config.Annotation.ShapeKind);
            Assert.Equal(AnnotationShapeFillMode.Fill, loaded.Config.Annotation.ShapeFillMode);
            Assert.Equal(AnnotationLineKind.Line, loaded.Config.Annotation.LineKind);
            Assert.Equal(AnnotationRegionDrawMode.Rectangle, loaded.Config.Annotation.MosaicDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Rectangle, loaded.Config.Annotation.HighlighterDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Rectangle, loaded.Config.Annotation.EraserDrawMode);
            Assert.Equal(AutoScrollSpeedPreset.Slow, loaded.Config.Scrolling.SpeedPreset);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Normalize_SanitizesOutOfRangeAndInvalidValues()
    {
        AppConfig dirty = new()
        {
            SchemaVersion = 999,
            CaptureHotkey = new HotkeyConfig
            {
                Modifiers = HotkeyModifiers.Alt,
                VirtualKey = HotkeyBinding.VirtualKeyA,
                DisplayName = "   "
            },
            IdleDestroyTimeoutSeconds = 3,
            LastSaveDirectory = "   ",
            Queue = new QueuePreferences
            {
                CollageLayout = (CollageLayout)99,
                ShowCollageStepBadges = false,
                PathFormatMode = (AiPathFormatMode)42,
                ClearQueueAfterDelivery = true
            },
            Annotation = new AnnotationPreferences
            {
                ColorHex = "#8022c55e",
                SizePreset = (AnnotationSizePreset)77,
                PickerColorFormat = (ColorFormatMode)88,
                ShapeKind = (AnnotationShapeKind)91,
                ShapeFillMode = (AnnotationShapeFillMode)92,
                LineKind = (AnnotationLineKind)93,
                MosaicDrawMode = (AnnotationRegionDrawMode)94,
                HighlighterDrawMode = (AnnotationRegionDrawMode)95,
                EraserDrawMode = (AnnotationRegionDrawMode)96
            },
            Scrolling = new ScrollingPreferences
            {
                SpeedPreset = (AutoScrollSpeedPreset)97
            }
        };

        AppConfig clean = dirty.Normalize();

        Assert.Equal(AppConfig.CurrentSchemaVersion, clean.SchemaVersion);
        Assert.Equal(HotkeyBinding.AltA, clean.CaptureHotkey.ToHotkeyBinding());
        Assert.Equal(AppConfig.DefaultIdleDestroyTimeoutSeconds, clean.IdleDestroyTimeoutSeconds);
        Assert.Null(clean.LastSaveDirectory);
        Assert.Equal(CollageLayout.Vertical, clean.Queue.CollageLayout);
        Assert.False(clean.Queue.ShowCollageStepBadges);
        Assert.Equal(AiPathFormatMode.NewLineList, clean.Queue.PathFormatMode);
        Assert.True(clean.Queue.ClearQueueAfterDelivery);
        Assert.Equal(AnnotationColor.Green, clean.Annotation.GetColor());
        Assert.Equal("#22C55E", clean.Annotation.ColorHex);
        Assert.Equal(AnnotationSizePreset.Medium, clean.Annotation.SizePreset);
        Assert.Equal(ColorFormatMode.Hex, clean.Annotation.PickerColorFormat);
        Assert.Equal(AnnotationShapeKind.Rectangle, clean.Annotation.ShapeKind);
        Assert.Equal(AnnotationShapeFillMode.Stroke, clean.Annotation.ShapeFillMode);
        Assert.Equal(AnnotationLineKind.Arrow, clean.Annotation.LineKind);
        Assert.Equal(AnnotationRegionDrawMode.Brush, clean.Annotation.MosaicDrawMode);
        Assert.Equal(AnnotationRegionDrawMode.Brush, clean.Annotation.HighlighterDrawMode);
        Assert.Equal(AnnotationRegionDrawMode.Brush, clean.Annotation.EraserDrawMode);
        Assert.Equal(AutoScrollSpeedPreset.Normal, clean.Scrolling.SpeedPreset);

        // 无效热键与无效色值均应安全回退默认值
        AppConfig invalidHotkeyAndColor = new()
        {
            CaptureHotkey = new HotkeyConfig { Modifiers = (HotkeyModifiers)0xFF, VirtualKey = 0, DisplayName = "Bad" },
            IdleDestroyTimeoutSeconds = AppConfig.MaxIdleDestroyTimeoutSeconds + 1,
            Annotation = new AnnotationPreferences { ColorHex = "not-a-color" }
        };

        AppConfig fallback = invalidHotkeyAndColor.Normalize();
        Assert.Equal(HotkeyBinding.DefaultF1, fallback.CaptureHotkey.ToHotkeyBinding());
        Assert.Equal(AppConfig.DefaultIdleDestroyTimeoutSeconds, fallback.IdleDestroyTimeoutSeconds);
        Assert.Equal(AnnotationColor.Red, fallback.Annotation.GetColor());
    }

    [Fact]
    public void Load_WhenJsonIsCorruptOrEmpty_BacksUpFileAndFallsBackToDefaults()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(configPath, "{ invalid json !!!");

            FixedTimeProvider clock = new(new DateTimeOffset(2026, 11, 26, 8, 30, 15, TimeSpan.Zero));
            JsonAppConfigStore store = new(configPath, clock);

            AppConfigLoadResult corruptResult = store.Load();
            Assert.False(corruptResult.LoadedFromDisk);
            Assert.True(corruptResult.RecoveredFromCorruption);
            Assert.False(string.IsNullOrWhiteSpace(corruptResult.WarningMessage));
            Assert.Equal(HotkeyBinding.DefaultF1, corruptResult.Config.CaptureHotkey.ToHotkeyBinding());

            string expectedBackup = $"{configPath}.corrupt.20261126_083015.bak";
            Assert.False(File.Exists(configPath));
            Assert.True(File.Exists(expectedBackup));
            Assert.Equal("{ invalid json !!!", File.ReadAllText(expectedBackup));

            // 损坏文件已被隔离迁移，二次加载不得重复报警或堆积新的 .bak 文件
            clock.SetUtcNow(new DateTimeOffset(2026, 11, 26, 8, 30, 30, TimeSpan.Zero));
            AppConfigLoadResult secondLoad = store.Load();
            Assert.False(secondLoad.LoadedFromDisk);
            Assert.False(secondLoad.RecoveredFromCorruption);
            Assert.Null(secondLoad.WarningMessage);
            Assert.Single(Directory.GetFiles(tempDir, "*.bak"));

            // 空白文件同样触发隔离备份，且二次加载不再重复恢复
            File.WriteAllText(configPath, "   \r\n  ");
            clock.SetUtcNow(new DateTimeOffset(2026, 11, 26, 8, 31, 0, TimeSpan.Zero));

            AppConfigLoadResult emptyResult = store.Load();
            Assert.True(emptyResult.RecoveredFromCorruption);
            Assert.False(File.Exists(configPath));
            Assert.True(File.Exists($"{configPath}.corrupt.20261126_083100.bak"));

            clock.SetUtcNow(new DateTimeOffset(2026, 11, 26, 8, 31, 10, TimeSpan.Zero));
            AppConfigLoadResult afterEmptyLoad = store.Load();
            Assert.False(afterEmptyLoad.RecoveredFromCorruption);
            Assert.Equal(2, Directory.GetFiles(tempDir, "*.bak").Length);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_WhenCustomHotkeyOmitsDisplayName_DerivesDisplayNameFromModifiersAndVirtualKey()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(
                configPath,
                """
                {
                  "captureHotkey": {
                    "modifiers": "Alt",
                    "virtualKey": 81
                  }
                }
                """);

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult result = store.Load();

            Assert.True(result.LoadedFromDisk);
            Assert.False(result.RecoveredFromCorruption);

            HotkeyBinding binding = result.Config.CaptureHotkey.ToHotkeyBinding();
            Assert.Equal(HotkeyModifiers.Alt, binding.Modifiers);
            Assert.Equal(81, binding.VirtualKey);
            Assert.Equal("Alt+Q", binding.DisplayName);

            // 默认构造的 HotkeyConfig 经 Normalize / ToHotkeyBinding 仍正确解析为 F1
            Assert.Equal(HotkeyBinding.DefaultF1, new HotkeyConfig().ToHotkeyBinding());
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_LegacyConfigJsonWithoutGroupedToolModeFields_LoadsCleanlyWithDefaultModes()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "idleDestroyTimeoutSeconds": 300,
                  "annotation": {
                    "colorHex": "#22C55E",
                    "sizePreset": "Large",
                    "pickerColorFormat": "Rgb"
                  }
                }
                """);

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult result = store.Load();

            Assert.True(result.LoadedFromDisk);
            Assert.False(result.RecoveredFromCorruption);
            Assert.Null(result.WarningMessage);
            Assert.Equal(AnnotationColor.Green, result.Config.Annotation.GetColor());
            Assert.Equal(AnnotationSizePreset.Large, result.Config.Annotation.SizePreset);
            Assert.Equal(ColorFormatMode.Rgb, result.Config.Annotation.PickerColorFormat);
            Assert.Equal(AnnotationShapeKind.Rectangle, result.Config.Annotation.ShapeKind);
            Assert.Equal(AnnotationShapeFillMode.Stroke, result.Config.Annotation.ShapeFillMode);
            Assert.Equal(AnnotationLineKind.Arrow, result.Config.Annotation.LineKind);
            Assert.Equal(AnnotationRegionDrawMode.Brush, result.Config.Annotation.MosaicDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Brush, result.Config.Annotation.HighlighterDrawMode);
            Assert.Equal(AnnotationRegionDrawMode.Brush, result.Config.Annotation.EraserDrawMode);
            Assert.Equal(AutoScrollSpeedPreset.Normal, result.Config.Scrolling.SpeedPreset);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_LegacyConfigJsonWithNullScrollingNode_FallsBackToNormalSafely()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "idleDestroyTimeoutSeconds": 180,
                  "scrolling": null
                }
                """);

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult result = store.Load();

            Assert.True(result.LoadedFromDisk);
            Assert.False(result.RecoveredFromCorruption);
            Assert.Null(result.WarningMessage);
            Assert.Equal(180, result.Config.IdleDestroyTimeoutSeconds);
            Assert.Equal(AutoScrollSpeedPreset.Normal, result.Config.Scrolling.SpeedPreset);
            Assert.True(result.Config.Privacy.HasAnyEnabled);
            Assert.True(result.Config.Privacy.DetectApiKeyOrToken);
            Assert.True(result.Config.Privacy.DetectEmail);
            Assert.True(result.Config.Privacy.DetectPhoneNumber);
            Assert.True(result.Config.Privacy.DetectIpAddress);
            Assert.True(result.Config.Privacy.DetectIdCard);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void SaveAndLoad_PrivacyPreferences_RoundTripsAndHandlesLegacyMissingOrNullPrivacyNode()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            PrivacyPreferences custom = new()
            {
                DetectApiKeyOrToken = true,
                DetectEmail = false,
                DetectPhoneNumber = true,
                DetectIpAddress = false,
                DetectIdCard = false
            };
            Assert.True(custom.HasAnyEnabled);
            Assert.True(store.TrySave(AppConfig.CreateDefault() with { Privacy = custom }, out string? error));
            Assert.Null(error);

            string rawJson = File.ReadAllText(configPath);
            Assert.Contains("\"privacy\"", rawJson, StringComparison.Ordinal);
            Assert.DoesNotContain("hasAnyEnabled", rawJson, StringComparison.OrdinalIgnoreCase);

            AppConfigLoadResult roundTripped = store.Load();
            Assert.True(roundTripped.LoadedFromDisk);
            Assert.False(roundTripped.RecoveredFromCorruption);
            Assert.Equal(custom, roundTripped.Config.Privacy);

            var redactionOptions = roundTripped.Config.Privacy.ToRedactionOptions();
            Assert.True(redactionOptions.DetectApiKeyOrToken);
            Assert.False(redactionOptions.DetectEmail);
            Assert.True(redactionOptions.DetectPhoneNumber);
            Assert.False(redactionOptions.DetectIpAddress);
            Assert.False(redactionOptions.DetectIdCard);

            PrivacyPreferences allOff = new()
            {
                DetectApiKeyOrToken = false,
                DetectEmail = false,
                DetectPhoneNumber = false,
                DetectIpAddress = false,
                DetectIdCard = false
            };
            Assert.False(allOff.HasAnyEnabled);
            store.Save(AppConfig.CreateDefault() with { Privacy = allOff });
            AppConfigLoadResult allOffLoaded = store.Load();
            Assert.False(allOffLoaded.Config.Privacy.HasAnyEnabled);
            Assert.Equal(allOff, allOffLoaded.Config.Privacy);

            // 旧版配置缺失 privacy 或 privacy: null 均平滑回退默认全开启，严禁触发 corrupt 备份
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "idleDestroyTimeoutSeconds": 240,
                  "privacy": null
                }
                """);
            AppConfigLoadResult nullPrivacyLoaded = store.Load();
            Assert.True(nullPrivacyLoaded.LoadedFromDisk);
            Assert.False(nullPrivacyLoaded.RecoveredFromCorruption);
            Assert.Null(nullPrivacyLoaded.WarningMessage);
            Assert.Empty(Directory.GetFiles(tempDir, "*.bak"));
            Assert.Equal(new PrivacyPreferences(), nullPrivacyLoaded.Config.Privacy);

            // 部分字段配置仅覆盖指定项，未声明字段回退 true
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "privacy": {
                    "detectIpAddress": false
                  }
                }
                """);
            AppConfigLoadResult partialLoaded = store.Load();
            Assert.True(partialLoaded.LoadedFromDisk);
            Assert.False(partialLoaded.RecoveredFromCorruption);
            Assert.True(partialLoaded.Config.Privacy.DetectApiKeyOrToken);
            Assert.True(partialLoaded.Config.Privacy.DetectEmail);
            Assert.True(partialLoaded.Config.Privacy.DetectPhoneNumber);
            Assert.False(partialLoaded.Config.Privacy.DetectIpAddress);
            Assert.True(partialLoaded.Config.Privacy.DetectIdCard);
            Assert.False(partialLoaded.Config.Privacy.DetectAccountAndServerFields);

            // 开启严格账号/运维模式时正确持久化并纳入 HasAnyEnabled
            PrivacyPreferences strictOnly = new()
            {
                DetectApiKeyOrToken = false,
                DetectEmail = false,
                DetectPhoneNumber = false,
                DetectIpAddress = false,
                DetectIdCard = false,
                DetectAccountAndServerFields = true
            };
            Assert.True(strictOnly.HasAnyEnabled);
            Assert.True(strictOnly.ToRedactionOptions().DetectAccountAndServerFields);
            store.Save(AppConfig.CreateDefault() with { Privacy = strictOnly });
            AppConfigLoadResult strictLoaded = store.Load();
            Assert.True(strictLoaded.Config.Privacy.DetectAccountAndServerFields);
            Assert.True(strictLoaded.Config.Privacy.HasAnyEnabled);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Save_OverwritesExistingConfigAtomically()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            store.Save(AppConfig.CreateDefault() with { IdleDestroyTimeoutSeconds = 60 });
            store.Save(AppConfig.CreateDefault() with
            {
                IdleDestroyTimeoutSeconds = 600,
                CaptureHotkey = HotkeyConfig.FromHotkeyBinding(HotkeyBinding.PrintScreen)
            });

            AppConfigLoadResult result = store.Load();
            Assert.True(result.LoadedFromDisk);
            Assert.Equal(600, result.Config.IdleDestroyTimeoutSeconds);
            Assert.Equal(HotkeyBinding.PrintScreen, result.Config.CaptureHotkey.ToHotkeyBinding());
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static string CreateTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ScreenshotApp_ConfigTests_" + Guid.NewGuid().ToString("N"));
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

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;
    }
}
