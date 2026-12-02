using System.Text.Json;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Pipeline;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pipeline;

public sealed class CustomActionValidatorAndBuilderTests
{
    [Fact]
    public void CommandBuilder_ExpandsAllPlaceholdersWithFilesSplattingDirNormalizationAndWindowSanitization()
    {
        CustomActionConfig action = new()
        {
            Id = "full-test",
            Name = "全占位符测试",
            Executable = "python",
            Arguments =
            [
                "process.py",
                "--first",
                "{file}",
                "--dir",
                "{dir}",
                "--title",
                "{window}",
                "--ocr",
                "{ocr}",
                "--ocr-file",
                "{ocr_file}",
                "--meta",
                "{meta_file}",
                "{files}"
            ]
        };

        string dirtyTitle = "  \0\r\n" + new string('A', 300) + "\t\u0007  ";
        CustomActionContext context = new()
        {
            Files = [@"C:\Shots\Sub Dir\shot_001.png", @"C:\Shots\Sub Dir\shot_002.png"],
            Width = 1280,
            Height = 720,
            SourceWindowTitle = dirtyTitle,
            OcrText = "识别结果第一行\n第二行",
            CapturedAt = new DateTimeOffset(2026, 12, 2, 10, 20, 30, TimeSpan.Zero),
            Mode = CustomActionExecutionMode.Queue,
            OcrFilePath = @"C:\Temp\ocr_1.txt",
            MetaFilePath = @"C:\Temp\meta_1.json"
        };

        CustomActionBuildResult build = CustomActionCommandBuilder.Build(action, context);

        Assert.True(build.Succeeded, build.ErrorMessage);
        Assert.NotNull(build.Request);

        IReadOnlyList<string> args = build.Request.Arguments;
        // 原 14 项中 {files} 展开为 2 项 => 15 项
        Assert.Equal(15, args.Count);
        Assert.Equal(@"C:\Shots\Sub Dir\shot_001.png", args[2]);
        Assert.Equal(@"C:\Shots\Sub Dir", args[4]);
        Assert.Equal(CustomActionPlaceholders.MaxWindowTitleLength, args[6].Length);
        Assert.DoesNotContain('\r', args[6]);
        Assert.DoesNotContain('\n', args[6]);
        Assert.DoesNotContain('\0', args[6]);
        Assert.Equal("识别结果第一行\n第二行", args[8]);
        Assert.Equal(@"C:\Temp\ocr_1.txt", args[10]);
        Assert.Equal(@"C:\Temp\meta_1.json", args[12]);
        Assert.Equal(@"C:\Shots\Sub Dir\shot_001.png", args[13]);
        Assert.Equal(@"C:\Shots\Sub Dir\shot_002.png", args[14]);

        // 核对第 13/14 项（末尾两项为 {files} 数组展开）
        Assert.Equal(@"C:\Shots\Sub Dir\shot_001.png", args[^2]);
        Assert.Equal(@"C:\Shots\Sub Dir\shot_002.png", args[^1]);

        // 环境变量注入检查
        IReadOnlyDictionary<string, string>? env = build.Request.EnvironmentVariables;
        Assert.NotNull(env);
        Assert.Equal("1", env["PYTHONUTF8"]);
        Assert.Equal("utf-8", env["PYTHONIOENCODING"]);
        Assert.Equal(@"C:\Shots\Sub Dir\shot_001.png", env["SNAPLOOM_FILE"]);
        Assert.Equal(@"C:\Shots\Sub Dir", env["SNAPLOOM_DIR"]);
        Assert.Equal(CustomActionPlaceholders.MaxWindowTitleLength, env["SNAPLOOM_WINDOW"].Length);
        Assert.Equal("2", env["SNAPLOOM_COUNT"]);
        Assert.Equal(@"C:\Temp\ocr_1.txt", env["SNAPLOOM_OCR_FILE"]);
        Assert.Equal(@"C:\Temp\meta_1.json", env["SNAPLOOM_META_FILE"]);

        // 临时上下文文件规格检查（ocr_file + meta_file）
        Assert.Equal(2, build.Request.TempFiles.Count);
        Assert.Equal("识别结果第一行\n第二行", build.Request.TempFiles[0].Content);

        using JsonDocument metaDoc = JsonDocument.Parse(build.Request.TempFiles[1].Content);
        JsonElement root = metaDoc.RootElement;
        Assert.Equal(@"C:\Shots\Sub Dir\shot_001.png", root.GetProperty("file").GetString());
        Assert.Equal(2, root.GetProperty("files").GetArrayLength());
        Assert.Equal(1280, root.GetProperty("width").GetInt32());
        Assert.Equal(720, root.GetProperty("height").GetInt32());
        Assert.Equal(CustomActionPlaceholders.MaxWindowTitleLength, root.GetProperty("source_window").GetString()!.Length);
        Assert.Equal("识别结果第一行\n第二行", root.GetProperty("ocr_text").GetString());
        Assert.Equal("2026-12-02T10:20:30.0000000+00:00", root.GetProperty("captured_at").GetString());
        Assert.Equal("queue", root.GetProperty("mode").GetString());
    }

    [Theory]
    [InlineData(@"C:\shot.png", @"C:\")]
    [InlineData(@"C:\Temp\Sub\shot.png", @"C:\Temp\Sub")]
    [InlineData(@"D:\a\b\", @"D:\a\b")]
    public void NormalizeDirectoryPath_StripsTrailingSlashExceptDriveRoot(string input, string expected)
    {
        string actual = input.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? CustomActionPlaceholders.NormalizeDirectoryPath(input)
            : CustomActionPlaceholders.TrimTrailingSeparatorsPreservingRoot(input);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CommandBuilder_SinglePassExpansion_DoesNotReExpandTokensInsideWindowTitleOrOcrText()
    {
        CustomActionConfig action = new()
        {
            Name = "防二次展开",
            Executable = "python",
            Arguments = ["tool.py", "{window}", "{ocr}"]
        };

        CustomActionBuildResult build = CustomActionCommandBuilder.Build(action, new CustomActionContext
        {
            Files = [@"C:\secret\shot.png"],
            SourceWindowTitle = "Doc {file} {ocr}",
            OcrText = "Body {file} {dir}"
        });

        Assert.True(build.Succeeded, build.ErrorMessage);
        Assert.Equal(["tool.py", "Doc {file} {ocr}", "Body {file} {dir}"], build.Request!.Arguments);
    }

    [Theory]
    [InlineData("--list={files}")]
    [InlineData("prefix-{files}-suffix")]
    [InlineData("{files},")]
    public void Validator_RejectsEmbeddedFilesPlaceholder(string badArg)
    {
        CustomActionConfig action = new()
        {
            Name = "非法内嵌 files",
            Executable = "python",
            Arguments = ["run.py", badArg]
        };

        CustomActionValidationResult result = CustomActionValidator.Validate(action);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == CustomActionValidationErrorCode.EmbeddedFilesPlaceholderNotAllowed);
    }

    [Theory]
    [InlineData(@"C:\Scripts\upload.bat", "{window}")]
    [InlineData(@"C:\Scripts\UPLOAD.CMD", "{ocr}")]
    [InlineData(@"C:\Windows\System32\cmd.exe", "--title={WINDOW}")]
    [InlineData("cmd", "/c", "echo {OCR}")]
    [InlineData("cmd.exe.", "{window}")]
    public void Validator_BatBadButGuard_BlocksWindowAndOcrPlaceholdersForBatchAndCmd(string executable, params string[] args)
    {
        CustomActionConfig action = new()
        {
            Name = "批处理危险动作",
            Executable = executable,
            Arguments = args
        };

        CustomActionValidationResult result = CustomActionValidator.Validate(action);

        Assert.False(result.IsValid);
        CustomActionValidationError err = Assert.Single(result.Errors, e => e.Code == CustomActionValidationErrorCode.BatBadButUnsafePlaceholder);
        Assert.Contains("SNAPLOOM_WINDOW", err.Message, StringComparison.Ordinal);
        Assert.Contains("{ocr_file}", err.Message, StringComparison.Ordinal);
        Assert.Contains("{meta_file}", err.Message, StringComparison.Ordinal);
        Assert.Contains("SNAPLOOM_OCR_FILE", err.Message, StringComparison.Ordinal);
        Assert.Contains("SNAPLOOM_META_FILE", err.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CommandBuilder_BatBadButGuard_AllowsSafeLocalPathsAndBlocksInjectedMetaCharPaths()
    {
        CustomActionConfig action = new()
        {
            Name = "安全批处理",
            Executable = @"C:\Scripts\handle.cmd",
            Arguments = ["{file}", "{meta_file}"]
        };

        Assert.True(CustomActionValidator.Validate(action).IsValid);

        CustomActionBuildResult safeBuild = CustomActionCommandBuilder.Build(action, new CustomActionContext
        {
            Files = [@"C:\Users\Alice\AppData\Local\ScreenshotApp\shot_001.png"],
            MetaFilePath = @"C:\Temp\SnapLoom\meta_123.json",
            SourceWindowTitle = "Unsafe & calc.exe | dir"
        });
        Assert.True(safeBuild.Succeeded, safeBuild.ErrorMessage);
        Assert.Equal("Unsafe & calc.exe | dir", safeBuild.Request!.EnvironmentVariables!["SNAPLOOM_WINDOW"]);

        string[] dangerousPaths =
        [
            @"C:\Shots\bad&calc.png",
            @"C:\Shots\bad|pipe.png",
            @"C:\Shots\bad>redir.png",
            @"C:\Shots\bad<in.png",
            @"C:\Shots\bad^caret.png",
            @"C:\Shots\bad%TEMP%.png",
            @"C:\Shots\bad!bang!.png",
            "C:\\Shots\\bad\"quote.png"
        ];

        foreach (string badPath in dangerousPaths)
        {
            CustomActionBuildResult blocked = CustomActionCommandBuilder.Build(action, new CustomActionContext
            {
                Files = [badPath],
                MetaFilePath = @"C:\Temp\SnapLoom\meta_123.json"
            });
            Assert.False(blocked.Succeeded, $"Expected batch guard to reject path '{badPath}'.");
        }
    }

    [Theory]
    [InlineData(false, "{file}")]
    [InlineData(false, "{files}", "{dir}", "{window}")]
    [InlineData(true, "{ocr}")]
    [InlineData(true, "--text={ocr_file}")]
    [InlineData(true, "--meta", "{meta_file}")]
    public void Placeholders_RequiresOcr_OnlyTrueWhenOcrOrMetaPlaceholdersAreReferenced(bool expected, params string[] args)
    {
        CustomActionConfig action = new()
        {
            Name = "OCR 懒检测",
            Executable = "python",
            Arguments = args
        };

        Assert.Equal(expected, CustomActionPlaceholders.RequiresOcr(action));
    }
}
