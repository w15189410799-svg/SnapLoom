using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Pipeline;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pipeline;

public sealed class PipelineConfigurationTests
{
    [Fact]
    public void CustomActionConfig_Normalize_ClampsFieldsSanitizesTextAndPreservesSpacesInArgs()
    {
        string overlongName = new('名', 60);
        CustomActionConfig raw = new()
        {
            Id = "   \r\n  ",
            Name = $"  {overlongName}\r\n\0  ",
            Enabled = true,
            Executable = "  python.exe\r\n  ",
            Arguments = ["  keep spaces  ", "arg\0with\0null", null!, "{file}"],
            WorkingDirectory = "   ",
            TargetScope = (CustomActionTargetScope)999,
            OutputEncoding = (CustomActionOutputEncoding)888,
            TimeoutSeconds = 999
        };

        CustomActionConfig normalized = raw.Normalize();

        Assert.False(string.IsNullOrWhiteSpace(normalized.Id));
        Assert.Equal(CustomActionConfig.MaxNameLength, normalized.Name.Length);
        Assert.Equal("python.exe", normalized.Executable);
        Assert.Equal(["  keep spaces  ", "argwithnull", "{file}"], normalized.Arguments);
        Assert.Null(normalized.WorkingDirectory);
        Assert.Equal(CustomActionTargetScope.Both, normalized.TargetScope);
        Assert.Equal(CustomActionOutputEncoding.Utf8, normalized.OutputEncoding);
        Assert.Equal(CustomActionConfig.MaxTimeoutSeconds, normalized.TimeoutSeconds);

        CustomActionConfig tooShortTimeout = (normalized with { TimeoutSeconds = 1 }).Normalize();
        Assert.Equal(CustomActionConfig.MinTimeoutSeconds, tooShortTimeout.TimeoutSeconds);
    }

    [Fact]
    public void PipelinePreferences_Normalize_DeduplicatesIdsAndFiltersScopes()
    {
        PipelinePreferences prefs = new()
        {
            CustomActions =
            [
                new CustomActionConfig
                {
                    Id = "dup-id",
                    Name = "Single Only",
                    Enabled = true,
                    Executable = "python",
                    Arguments = ["{file}"],
                    TargetScope = CustomActionTargetScope.Single
                },
                new CustomActionConfig
                {
                    Id = "dup-id",
                    Name = "Queue Only",
                    Enabled = true,
                    Executable = "python",
                    Arguments = ["{files}"],
                    TargetScope = CustomActionTargetScope.Queue
                },
                new CustomActionConfig
                {
                    Id = "disabled-both",
                    Name = "Disabled Action",
                    Enabled = false,
                    Executable = "python",
                    Arguments = ["{file}"],
                    TargetScope = CustomActionTargetScope.Both
                }
            ]
        };

        PipelinePreferences normalized = prefs.Normalize();

        Assert.Equal(3, normalized.CustomActions.Count);
        Assert.NotEqual(normalized.CustomActions[0].Id, normalized.CustomActions[1].Id);
        Assert.Single(normalized.GetEnabledActionsFor(CustomActionTargetScope.Single));
        Assert.Equal("Single Only", normalized.GetEnabledActionsFor(CustomActionTargetScope.Single)[0].Name);
        Assert.Single(normalized.GetEnabledActionsFor(CustomActionTargetScope.Queue));
        Assert.Equal("Queue Only", normalized.GetEnabledActionsFor(CustomActionTargetScope.Queue)[0].Name);
        Assert.Equal(2, normalized.GetEnabledActionsFor(CustomActionTargetScope.Both).Count);
    }

    [Fact]
    public void JsonAppConfigStore_LegacyConfigWithoutPipelineField_LoadsDefaultEmptyPipeline()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_PipelineCfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            File.WriteAllText(
                configPath,
                """
                {
                  "schemaVersion": 1,
                  "idleDestroyTimeoutSeconds": 300
                }
                """);

            JsonAppConfigStore store = new(configPath);
            AppConfigLoadResult result = store.Load();

            Assert.True(result.LoadedFromDisk);
            Assert.False(result.RecoveredFromCorruption);
            Assert.NotNull(result.Config.Pipeline);
            Assert.Empty(result.Config.Pipeline.CustomActions);
            Assert.False(result.Config.Pipeline.HasEnabledActionsFor(CustomActionTargetScope.Single));
            Assert.False(result.Config.Pipeline.HasEnabledActionsFor(CustomActionTargetScope.Queue));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void JsonAppConfigStore_RoundTripsPipelineCustomActions()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_PipelineRoundTrip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            AppConfig config = AppConfig.CreateDefault() with
            {
                Pipeline = new PipelinePreferences
                {
                    CustomActions =
                    [
                        new CustomActionConfig
                        {
                            Id = "act-1",
                            Name = "上传图床",
                            Enabled = true,
                            Executable = "picgo",
                            Arguments = ["upload", "{files}"],
                            WorkingDirectory = @"C:\Tools",
                            TargetScope = CustomActionTargetScope.Both,
                            CopyStdoutToClipboard = true,
                            TrimTrailingNewlines = false,
                            OutputEncoding = CustomActionOutputEncoding.SystemDefault,
                            TimeoutSeconds = 45
                        }
                    ]
                }
            };

            store.Save(config);
            AppConfigLoadResult reloaded = store.Load();

            Assert.True(reloaded.LoadedFromDisk);
            Assert.Equal(config.Normalize(), reloaded.Config);
            CustomActionConfig action = Assert.Single(reloaded.Config.Pipeline.CustomActions);
            Assert.Equal("act-1", action.Id);
            Assert.Equal(["upload", "{files}"], action.Arguments);
            Assert.Equal(CustomActionOutputEncoding.SystemDefault, action.OutputEncoding);
            Assert.False(action.TrimTrailingNewlines);
            Assert.Equal(45, action.TimeoutSeconds);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void CustomActionTemplates_AllBuiltInTemplatesAreValidAndNeverUsePowerShellCommandFlag()
    {
        IReadOnlyList<CustomActionTemplate> templates = CustomActionTemplates.GetBuiltInTemplates();
        Assert.NotEmpty(templates);

        foreach (CustomActionTemplate template in templates)
        {
            CustomActionConfig config = template.CreateConfig();
            CustomActionValidationResult validation = CustomActionValidator.Validate(config);
            Assert.True(validation.IsValid, $"Template '{template.TemplateId}' failed validation: {validation.FirstErrorMessage}");

            if (config.Executable.Contains("pwsh", StringComparison.OrdinalIgnoreCase) ||
                config.Executable.Contains("powershell", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Contains("-NoProfile", config.Arguments, StringComparer.OrdinalIgnoreCase);
                Assert.Contains("-File", config.Arguments, StringComparer.OrdinalIgnoreCase);
                Assert.DoesNotContain(
                    config.Arguments,
                    static arg => string.Equals(arg, "-Command", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(arg, "-c", StringComparison.OrdinalIgnoreCase));
            }
        }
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
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
