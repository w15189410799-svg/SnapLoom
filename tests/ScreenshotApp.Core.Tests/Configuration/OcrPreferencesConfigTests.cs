using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Configuration;

public sealed class OcrPreferencesConfigTests
{
    [Fact]
    public void DefaultsAndNormalize_EnforceValidModeAndWorkerIdleTimeoutRange()
    {
        OcrPreferences defaults = new();
        Assert.Equal(OcrEngineMode.Auto, defaults.EngineMode);
        Assert.Equal(OcrPreferences.DefaultWorkerIdleTimeoutSeconds, defaults.WorkerIdleTimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(45), defaults.GetWorkerIdleTimeout());

        OcrPreferences minBoundary = new OcrPreferences
        {
            EngineMode = OcrEngineMode.SystemWinRt,
            WorkerIdleTimeoutSeconds = OcrPreferences.MinWorkerIdleTimeoutSeconds
        }.Normalize();
        Assert.Equal(OcrEngineMode.SystemWinRt, minBoundary.EngineMode);
        Assert.Equal(10, minBoundary.WorkerIdleTimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(10), minBoundary.GetWorkerIdleTimeout());

        OcrPreferences maxBoundary = new OcrPreferences
        {
            EngineMode = OcrEngineMode.HighAccuracyOnnx,
            WorkerIdleTimeoutSeconds = OcrPreferences.MaxWorkerIdleTimeoutSeconds
        }.Normalize();
        Assert.Equal(OcrEngineMode.HighAccuracyOnnx, maxBoundary.EngineMode);
        Assert.Equal(600, maxBoundary.WorkerIdleTimeoutSeconds);
        Assert.Equal(TimeSpan.FromSeconds(600), maxBoundary.GetWorkerIdleTimeout());

        OcrPreferences belowMin = new OcrPreferences
        {
            EngineMode = (OcrEngineMode)99,
            WorkerIdleTimeoutSeconds = 9
        }.Normalize();
        Assert.Equal(OcrEngineMode.Auto, belowMin.EngineMode);
        Assert.Equal(45, belowMin.WorkerIdleTimeoutSeconds);

        OcrPreferences aboveMax = new OcrPreferences
        {
            EngineMode = (OcrEngineMode)(-1),
            WorkerIdleTimeoutSeconds = 601
        }.Normalize();
        Assert.Equal(OcrEngineMode.Auto, aboveMax.EngineMode);
        Assert.Equal(45, aboveMax.WorkerIdleTimeoutSeconds);
    }

    [Fact]
    public void SaveAndLoad_OcrPreferences_RoundTripsAndHandlesLegacyMissingOrNullOcrNode()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_OcrCfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            AppConfig custom = AppConfig.CreateDefault() with
            {
                Ocr = new OcrPreferences
                {
                    EngineMode = OcrEngineMode.HighAccuracyOnnx,
                    WorkerIdleTimeoutSeconds = 120
                }
            };

            Assert.True(store.TrySave(custom, out string? error));
            Assert.Null(error);

            string rawJson = File.ReadAllText(configPath);
            Assert.Contains("\"ocr\"", rawJson, StringComparison.Ordinal);
            Assert.Contains("\"HighAccuracyOnnx\"", rawJson, StringComparison.Ordinal);
            Assert.Contains("120", rawJson, StringComparison.Ordinal);

            AppConfigLoadResult roundTripped = store.Load();
            Assert.True(roundTripped.LoadedFromDisk);
            Assert.False(roundTripped.RecoveredFromCorruption);
            Assert.Equal(OcrEngineMode.HighAccuracyOnnx, roundTripped.Config.Ocr.EngineMode);
            Assert.Equal(120, roundTripped.Config.Ocr.WorkerIdleTimeoutSeconds);
            Assert.Equal(TimeSpan.FromSeconds(120), roundTripped.Config.Ocr.GetWorkerIdleTimeout());

            // 旧版 config.json 缺失 ocr 字段必须平滑加载且不触发 corrupt 备份。
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "idleDestroyTimeoutSeconds": 300
                }
                """);
            AppConfigLoadResult missingOcr = store.Load();
            Assert.True(missingOcr.LoadedFromDisk);
            Assert.False(missingOcr.RecoveredFromCorruption);
            Assert.Empty(Directory.GetFiles(tempDir, "*.bak"));
            Assert.Equal(OcrEngineMode.Auto, missingOcr.Config.Ocr.EngineMode);
            Assert.Equal(45, missingOcr.Config.Ocr.WorkerIdleTimeoutSeconds);

            // 旧版/手写 config.json 中 ocr: null 同样必须平滑回退默认值。
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "ocr": null
                }
                """);
            AppConfigLoadResult nullOcr = store.Load();
            Assert.True(nullOcr.LoadedFromDisk);
            Assert.False(nullOcr.RecoveredFromCorruption);
            Assert.Empty(Directory.GetFiles(tempDir, "*.bak"));
            Assert.Equal(OcrEngineMode.Auto, nullOcr.Config.Ocr.EngineMode);
            Assert.Equal(45, nullOcr.Config.Ocr.WorkerIdleTimeoutSeconds);

            // 越界超时字段加载时自动归一化回 45 秒。
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "ocr": {
                    "engineMode": "SystemWinRt",
                    "workerIdleTimeoutSeconds": 5
                  }
                }
                """);
            AppConfigLoadResult clampedOcr = store.Load();
            Assert.True(clampedOcr.LoadedFromDisk);
            Assert.False(clampedOcr.RecoveredFromCorruption);
            Assert.Equal(OcrEngineMode.SystemWinRt, clampedOcr.Config.Ocr.EngineMode);
            Assert.Equal(45, clampedOcr.Config.Ocr.WorkerIdleTimeoutSeconds);
            Assert.Equal("v6-tiny", clampedOcr.Config.Ocr.ActivePackId);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void ActivePackId_NormalizesInvalidValuesAndRoundTripsThroughConfigStore()
    {
        Assert.Equal("v6-tiny", new OcrPreferences().ActivePackId);
        Assert.Equal("v5-mobile", OcrPreferences.NormalizeActivePackId("v5-mobile"));
        Assert.Equal("ko_custom-01", OcrPreferences.NormalizeActivePackId("  ko_custom-01  "));
        Assert.Equal("v6-tiny", OcrPreferences.NormalizeActivePackId(null));
        Assert.Equal("v6-tiny", OcrPreferences.NormalizeActivePackId("   "));
        Assert.Equal("v6-tiny", OcrPreferences.NormalizeActivePackId("V5-Mobile"));
        Assert.Equal("v6-tiny", OcrPreferences.NormalizeActivePackId("../v5-mobile"));
        Assert.Equal("v6-tiny", OcrPreferences.NormalizeActivePackId("a\\b"));
        Assert.Equal("v6-tiny", OcrPreferences.NormalizeActivePackId(new string('x', 49)));

        string tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_OcrPackIdCfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            AppConfig custom = AppConfig.CreateDefault() with
            {
                Ocr = new OcrPreferences
                {
                    EngineMode = OcrEngineMode.Auto,
                    ActivePackId = "v5-mobile"
                }
            };
            Assert.True(store.TrySave(custom, out string? error));
            Assert.Null(error);
            Assert.Contains("\"activePackId\"", File.ReadAllText(configPath), StringComparison.Ordinal);

            AppConfigLoadResult loaded = store.Load();
            Assert.Equal("v5-mobile", loaded.Config.Ocr.ActivePackId);

            // 非法 activePackId 写入磁盘后加载自动归一化回 v6-tiny 且不触发 corrupt 备份。
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "ocr": {
                    "engineMode": "Auto",
                    "activePackId": "../escape/pack"
                  }
                }
                """);
            AppConfigLoadResult sanitized = store.Load();
            Assert.True(sanitized.LoadedFromDisk);
            Assert.False(sanitized.RecoveredFromCorruption);
            Assert.Equal("v6-tiny", sanitized.Config.Ocr.ActivePackId);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }
}
