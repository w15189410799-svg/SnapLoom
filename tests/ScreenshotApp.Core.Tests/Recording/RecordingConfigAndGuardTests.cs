using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Pipeline;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Platform.Abstractions.Recording;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording;

public sealed class RecordingConfigAndGuardTests
{
    [Fact]
    public void RecordingPreferences_DefaultsAndBoundaryNormalization_AreEnforced()
    {
        RecordingPreferences defaults = new RecordingPreferences().Normalize();
        Assert.Equal(RecordingFormat.Mp4, defaults.DefaultFormat);
        Assert.Equal(30, defaults.Mp4Fps);
        Assert.Equal(78, defaults.Mp4Quality);
        Assert.Equal(12, defaults.GifFps);
        Assert.Equal(30, defaults.MaxGifDurationSeconds);
        Assert.Equal(300, defaults.MaxMp4DurationSeconds);
        Assert.True(defaults.CaptureCursor);
        Assert.Equal(RecordingPreferences.DefaultFileNameTemplate, defaults.FileNameTemplate);
        Assert.Null(defaults.OutputDirectory);

        RecordingPreferences extreme = new RecordingPreferences
        {
            DefaultFormat = (RecordingFormat)99,
            Mp4Fps = 120,
            Mp4Quality = 100,
            GifFps = 25,
            MaxGifDurationSeconds = 999,
            MaxMp4DurationSeconds = 99999,
            CaptureCursor = false,
            FileNameTemplate = "\r\n\u200B  ",
            OutputDirectory = @"D:\Captures\Videos\"
        }.Normalize();

        Assert.Equal(RecordingFormat.Mp4, extreme.DefaultFormat);
        Assert.Equal(60, extreme.Mp4Fps);
        Assert.Equal(95, extreme.Mp4Quality);
        Assert.Equal(15, extreme.GifFps);
        Assert.Equal(60, extreme.MaxGifDurationSeconds);
        Assert.Equal(1800, extreme.MaxMp4DurationSeconds);
        Assert.False(extreme.CaptureCursor);
        Assert.Equal(RecordingPreferences.DefaultFileNameTemplate, extreme.FileNameTemplate);
        Assert.Equal(@"D:\Captures\Videos", extreme.OutputDirectory);

        RecordingPreferences low = new RecordingPreferences
        {
            Mp4Fps = 0,
            Mp4Quality = 10,
            GifFps = 8,
            MaxGifDurationSeconds = 1,
            MaxMp4DurationSeconds = 5
        }.Normalize();

        Assert.Equal(30, low.Mp4Fps);
        Assert.Equal(55, low.Mp4Quality);
        Assert.Equal(10, low.GifFps);
        Assert.Equal(5, low.MaxGifDurationSeconds);
        Assert.Equal(30, low.MaxMp4DurationSeconds);
    }

    [Theory]
    [InlineData(@"\\.\C:\Temp")]
    [InlineData(@"\\?\D:\Recordings")]
    [InlineData(@"//./C:/Temp")]
    [InlineData(@"C:\foo:bar")]
    [InlineData(@"C:\Shots\dir:ads")]
    [InlineData(@"relative\folder")]
    [InlineData(@"C:\Bad<Path>")]
    public void RecordingPreferences_OutputDirectory_RejectsUnsafeOrRelativePaths(string unsafePath)
    {
        RecordingPreferences normalized = new RecordingPreferences
        {
            OutputDirectory = unsafePath
        }.Normalize();

        Assert.Null(normalized.OutputDirectory);
    }

    [Fact]
    public void RecordingPreferences_ResolveEffectiveOutputDirectory_FollowsFallbackPriority()
    {
        ExportPreferences exportWithDir = new() { QuickSaveDirectory = @"D:\QuickSave" };
        RecordingPreferences noOwnDir = new();

        Assert.Equal(@"D:\QuickSave", noOwnDir.ResolveEffectiveOutputDirectory(exportWithDir, @"C:\Users\Demo\Videos"));
        Assert.Equal(
            Path.Combine(@"C:\Users\Demo\Videos", "SnapLoom"),
            noOwnDir.ResolveEffectiveOutputDirectory(new ExportPreferences(), @"C:\Users\Demo\Videos"));

        RecordingPreferences withOwnDir = new() { OutputDirectory = @"E:\MyRecs" };
        Assert.Equal(@"E:\MyRecs", withOwnDir.ResolveEffectiveOutputDirectory(exportWithDir, @"C:\Users\Demo\Videos"));
    }

    [Fact]
    public void JsonAppConfigStore_LegacyConfigWithoutRecordingOrMediaScope_LoadsBackwardCompatibly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_RecCfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "pipeline": {
                    "customActions": [
                      {
                        "id": "legacy-1",
                        "name": "旧静图动作",
                        "enabled": true,
                        "executable": "python",
                        "arguments": ["run.py", "{file}"],
                        "targetScope": "Single"
                      }
                    ]
                  }
                }
                """);

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult loaded = store.Load();

            Assert.True(loaded.LoadedFromDisk);
            Assert.False(loaded.RecoveredFromCorruption);
            Assert.Equal(RecordingFormat.Mp4, loaded.Config.Recording.DefaultFormat);
            Assert.Equal(78, loaded.Config.Recording.Mp4Quality);
            Assert.Equal(12, loaded.Config.Recording.GifFps);

            CustomActionConfig action = Assert.Single(loaded.Config.Pipeline.CustomActions);
            Assert.Equal(CustomActionMediaScope.ImageOnly, action.MediaScope);
            Assert.Single(loaded.Config.Pipeline.GetEnabledActionsFor(CustomActionTargetScope.Single));
            Assert.Empty(loaded.Config.Pipeline.GetEnabledActionsForRecording());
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
    public void RecordingFileNaming_FormatsExtensionsSanitizesTraversalAndBlocksReservedDeviceNames()
    {
        DateTimeOffset ts = new(2026, 12, 13, 14, 5, 9, TimeSpan.Zero);

        string mp4Name = RecordingFileNaming.FormatFileName(
            "Clip_{yyyyMMdd}_{HHmmss}_{window}_{w}x{h}",
            RecordingFormat.Mp4,
            ts,
            1920,
            1080,
            "VS Code / main.cs");
        Assert.Equal("Clip_20261213_140509_VS Code main.cs_1920x1080.mp4", mp4Name);

        string gifName = RecordingFileNaming.FormatFileName(
            "Demo_{window}_{yyyyMMdd}",
            RecordingFormat.Gif,
            ts,
            800,
            600,
            sourceWindowTitle: null);
        Assert.Equal("Demo_20261213.gif", gifName);

        string traversalSanitized = RecordingFileNaming.FormatFileName(
            @"..\..\evil:path/rec_{HHmmss}",
            RecordingFormat.Mp4,
            ts,
            640,
            480);
        Assert.DoesNotContain("..", traversalSanitized);
        Assert.DoesNotContain('\\', traversalSanitized);
        Assert.DoesNotContain('/', traversalSanitized);
        Assert.DoesNotContain(':', traversalSanitized);
        Assert.EndsWith(".mp4", traversalSanitized, StringComparison.Ordinal);

        string reservedFallback = RecordingFileNaming.FormatFileName("CON", RecordingFormat.Gif, ts, 640, 480);
        Assert.Equal("SnapLoom_Rec_20261213_140509.gif", reservedFallback);
    }

    [Theory]
    [InlineData("{ocr}")]
    [InlineData("--file={ocr_file}")]
    [InlineData("{meta_file}")]
    public void CustomActionMediaScope_BlocksOcrActionsForRecordingAndRejectsRecordingOnlyWithOcrInValidator(string ocrArg)
    {
        CustomActionConfig recordingOnlyOcr = new()
        {
            Id = "rec-ocr",
            Name = "错误录屏OCR动作",
            Enabled = true,
            Executable = "python",
            Arguments = ["tool.py", ocrArg],
            MediaScope = CustomActionMediaScope.RecordingOnly
        };

        CustomActionConfig allScopeOcr = recordingOnlyOcr with
        {
            Id = "all-ocr",
            MediaScope = CustomActionMediaScope.All
        };

        CustomActionConfig validRecording = new()
        {
            Id = "rec-ok",
            Name = "上传录屏",
            Enabled = true,
            Executable = "python",
            Arguments = ["upload.py", "{file}", "{dir}"],
            MediaScope = CustomActionMediaScope.RecordingOnly
        };

        // 1. 静态校验：RecordingOnly + OCR 占位符直接报错；All + OCR 允许用于静图但运行时录屏强制屏蔽
        CustomActionValidationResult invalidResult = CustomActionValidator.Validate(recordingOnlyOcr);
        Assert.False(invalidResult.IsValid);
        Assert.Contains(invalidResult.Errors, e => e.Code == CustomActionValidationErrorCode.RecordingActionCannotUseOcrPlaceholder);
        Assert.True(CustomActionValidator.Validate(allScopeOcr).IsValid);
        Assert.True(CustomActionValidator.Validate(validRecording).IsValid);

        // 2. 运行时匹配守卫：凡 RequiresOcr 一律禁止用于录屏
        Assert.False(recordingOnlyOcr.MatchesRecording());
        Assert.False(allScopeOcr.MatchesRecording());
        Assert.True(validRecording.MatchesRecording());

        PipelinePreferences pipeline = new()
        {
            CustomActions = [recordingOnlyOcr, allScopeOcr, validRecording]
        };

        Assert.True(pipeline.HasEnabledActionsForRecording());
        CustomActionConfig onlyMatched = Assert.Single(pipeline.GetEnabledActionsForRecording());
        Assert.Equal("rec-ok", onlyMatched.Id);

        // 3. 静图匹配：RecordingOnly 不出现在静图列表，All 仍可匹配静图
        IReadOnlyList<CustomActionConfig> imageActions = pipeline.GetEnabledActionsFor(CustomActionTargetScope.Single);
        CustomActionConfig imageMatched = Assert.Single(imageActions);
        Assert.Equal("all-ocr", imageMatched.Id);

        // 4. Equals / GetHashCode 区分 MediaScope
        CustomActionConfig copyWithDiffScope = validRecording with { MediaScope = CustomActionMediaScope.All };
        Assert.NotEqual(validRecording, copyWithDiffScope);
    }
}
