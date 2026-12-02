using System.Diagnostics;
using System.Text;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Processes;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Processes;

public sealed class Win32CustomActionRunnerTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string PowerShellExe = ResolvePowerShellExecutable();

    [Fact]
    public async Task RunAsync_PassesArgumentsWithSpacesAndMetaCharsSafely_DecodesUtf8AndCleansTempFiles()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string scriptPath = Path.Combine(tempDir, "echo_args.ps1");
            string metaPath = Path.Combine(tempDir, "meta_ctx.json");
            File.WriteAllText(
                scriptPath,
                """
                param([string]$a1, [string]$a2, [string]$metaFile)
                [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
                Write-Output "ARG1=$a1"
                Write-Output "ARG2=$a2"
                Write-Output "ENV_WIN=$env:SNAPLOOM_WINDOW"
                Write-Output "ENV_PY=$env:PYTHONUTF8"
                $meta = Get-Content -LiteralPath $metaFile -Raw -Encoding UTF8
                Write-Output "META=$meta"
                """,
                Utf8NoBom);

            string trickyArg = "hello world & calc | dir > out ^ %TEMP% !bang! \"quoted\" 中文测试";
            string spaceArg = @"C:\My Shots\Folder With Spaces\图片 01.png";

            using Win32CustomActionRunner runner = new();
            CustomActionExecutionResult result = await runner.RunAsync(new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, trickyArg, spaceArg, metaPath],
                EnvironmentVariables = new Dictionary<string, string>
                {
                    ["SNAPLOOM_WINDOW"] = "中文窗口标题 - SnapLoom"
                },
                OutputEncoding = CustomActionOutputEncoding.Utf8,
                Timeout = TimeSpan.FromSeconds(15),
                TempFiles = [new CustomActionTempFileSpec(metaPath, "{\"mode\":\"single\",\"ok\":true}")]
            });

            Assert.Equal(CustomActionExecutionStatus.Succeeded, result.Status);
            Assert.Equal(0, result.ExitCode);
            Assert.Contains($"ARG1={trickyArg}", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains($"ARG2={spaceArg}", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("ENV_WIN=中文窗口标题 - SnapLoom", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("ENV_PY=1", result.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("META={\"mode\":\"single\",\"ok\":true}", result.StandardOutput, StringComparison.Ordinal);
            Assert.False(result.StandardOutputTruncated);
            Assert.False(File.Exists(metaPath));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task RunAsync_LargeConcurrentStdoutAndStderr_DrainsWithout4KbDeadlockAndEnforcesCaps()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string scriptPath = Path.Combine(tempDir, "flood.ps1");
            File.WriteAllText(
                scriptPath,
                """
                $outLine = 'A' * 1024
                $errLine = 'E' * 1024
                for ($i = 0; $i -lt 96; $i++) {
                    [Console]::Out.WriteLine($outLine)
                    if ($i -lt 24) { [Console]::Error.WriteLine($errLine) }
                }
                """,
                Utf8NoBom);

            using Win32CustomActionRunner runner = new(
                maxConcurrency: 2,
                maxStdoutBytes: 32 * 1024,
                maxStderrBytes: 8 * 1024);

            CustomActionExecutionResult result = await runner.RunAsync(new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath],
                Timeout = TimeSpan.FromSeconds(15)
            });

            Assert.Equal(CustomActionExecutionStatus.Succeeded, result.Status);
            Assert.Equal(0, result.ExitCode);
            Assert.True(result.StandardOutputTruncated);
            Assert.True(result.StandardErrorTruncated);
            Assert.True(Encoding.UTF8.GetByteCount(result.StandardOutput) <= 32 * 1024);
            Assert.True(Encoding.UTF8.GetByteCount(result.StandardError) <= 8 * 1024);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task RunAsync_Timeout_TerminatesChildAndGrandchildViaJobObjectAndCleansTempFiles()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string scriptPath = Path.Combine(tempDir, "spawn_grandchild.ps1");
            string pidFile = Path.Combine(tempDir, "grandchild.pid");
            string ocrTempFile = Path.Combine(tempDir, "ocr_ctx.txt");

            File.WriteAllText(
                scriptPath,
                """
                param([string]$pidFile)
                $child = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-NonInteractive','-Command','Start-Sleep -Seconds 30') -WindowStyle Hidden -PassThru
                [System.IO.File]::WriteAllText($pidFile, $child.Id.ToString())
                [Console]::Error.WriteLine("still running before timeout")
                Start-Sleep -Seconds 30
                """,
                Utf8NoBom);

            using Win32CustomActionRunner runner = new();
            CustomActionExecutionResult result = await runner.RunAsync(new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, pidFile],
                Timeout = TimeSpan.FromMilliseconds(2200),
                TempFiles = [new CustomActionTempFileSpec(ocrTempFile, "sample ocr")]
            });

            Assert.Equal(CustomActionExecutionStatus.TimedOut, result.Status);
            Assert.False(File.Exists(ocrTempFile));

            if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out int grandchildPid))
            {
                bool terminated = WaitUntilProcessExits(grandchildPid, TimeSpan.FromSeconds(4));
                Assert.True(terminated, $"Expected grandchild PID {grandchildPid} to be terminated by Job Object.");
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task RunAsync_EnforcesConcurrencyLimitOfTwoAndReportsBusyImmediately()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string scriptPath = Path.Combine(tempDir, "wait_signal.ps1");
            string releaseFile = Path.Combine(tempDir, "release.flag");
            string ready1 = Path.Combine(tempDir, "ready1.flag");
            string ready2 = Path.Combine(tempDir, "ready2.flag");

            File.WriteAllText(
                scriptPath,
                """
                param([string]$readyFile, [string]$releaseFile)
                [System.IO.File]::WriteAllText($readyFile, '1')
                $deadline = [DateTime]::UtcNow.AddSeconds(12)
                while (-not (Test-Path -LiteralPath $releaseFile) -and [DateTime]::UtcNow -lt $deadline) {
                    Start-Sleep -Milliseconds 50
                }
                Write-Output 'DONE'
                """,
                Utf8NoBom);

            using Win32CustomActionRunner runner = new(maxConcurrency: 2);

            Task<CustomActionExecutionResult> run1 = runner.RunAsync(new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, ready1, releaseFile],
                Timeout = TimeSpan.FromSeconds(15)
            });
            Task<CustomActionExecutionResult> run2 = runner.RunAsync(new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, ready2, releaseFile],
                Timeout = TimeSpan.FromSeconds(15)
            });

            await WaitForFileAsync(ready1, TimeSpan.FromSeconds(8));
            await WaitForFileAsync(ready2, TimeSpan.FromSeconds(8));

            CustomActionExecutionResult third = await runner.RunAsync(new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-NonInteractive", "-Command", "Write-Output 'THIRD'"],
                Timeout = TimeSpan.FromSeconds(5)
            });

            Assert.Equal(CustomActionExecutionStatus.ConcurrencyLimitReached, third.Status);

            File.WriteAllText(releaseFile, "go");
            CustomActionExecutionResult[] completed = await Task.WhenAll(run1, run2);
            Assert.All(completed, r => Assert.Equal(CustomActionExecutionStatus.Succeeded, r.Status));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task RunAsync_MissingExecutableAndNonZeroExit_AreClassifiedAccurately()
    {
        using Win32CustomActionRunner runner = new();

        CustomActionExecutionResult missing = await runner.RunAsync(new CustomActionExecutionRequest
        {
            Executable = $"nonexistent_snaploom_tool_{Guid.NewGuid():N}.exe",
            Arguments = [],
            Timeout = TimeSpan.FromSeconds(5)
        });
        Assert.Equal(CustomActionExecutionStatus.ExecutableNotFound, missing.Status);

        string tempDir = CreateTempDirectory();
        try
        {
            string scriptPath = Path.Combine(tempDir, "fail.ps1");
            File.WriteAllText(
                scriptPath,
                """
                [Console]::Error.WriteLine('First error line detail')
                [Console]::Error.WriteLine('Second error line')
                exit 42
                """,
                Utf8NoBom);

            CustomActionExecutionResult failed = await runner.RunAsync(new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath],
                Timeout = TimeSpan.FromSeconds(15)
            });

            Assert.Equal(CustomActionExecutionStatus.NonZeroExit, failed.Status);
            Assert.Equal(42, failed.ExitCode);
            Assert.Contains("First error line detail", failed.StandardError, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task RunAsync_PreCancelledToken_ReturnsCancelledWithoutThrowing()
    {
        using Win32CustomActionRunner runner = new();
        using CancellationTokenSource cts = new();
        cts.Cancel();

        CustomActionExecutionResult result = await runner.RunAsync(
            new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-Command", "Write-Output 'SHOULD_NOT_RUN'"],
                Timeout = TimeSpan.FromSeconds(5)
            },
            cts.Token);

        Assert.Equal(CustomActionExecutionStatus.Cancelled, result.Status);
    }

    [Fact]
    public async Task RunAsync_ConcurrentDisposeDuringExecutionOrStartup_ReturnsCancelledAndNeverStartFailed()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string scriptPath = Path.Combine(tempDir, "sleep_ready.ps1");
            string readyFile = Path.Combine(tempDir, "ready.flag");
            File.WriteAllText(
                scriptPath,
                """
                param([string]$readyFile)
                [System.IO.File]::WriteAllText($readyFile, '1')
                Start-Sleep -Seconds 30
                """,
                Utf8NoBom);

            // 场景 1：进程进入运行态后并发调用 Dispose() -> 强杀并返回 Cancelled
            Win32CustomActionRunner activeRunner = new();
            Task<CustomActionExecutionResult> runningTask = activeRunner.RunAsync(new CustomActionExecutionRequest
            {
                Executable = PowerShellExe,
                Arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, readyFile],
                Timeout = TimeSpan.FromSeconds(20)
            });

            await WaitForFileAsync(readyFile, TimeSpan.FromSeconds(8));
            activeRunner.Dispose();

            CustomActionExecutionResult activeResult = await runningTask;
            Assert.Equal(CustomActionExecutionStatus.Cancelled, activeResult.Status);

            // 场景 2：启动阶段与 Dispose() 贴身竞争 -> 绝不因 ObjectDisposedException 误报为 StartFailed
            for (int attempt = 0; attempt < 6; attempt++)
            {
                Win32CustomActionRunner raceRunner = new();
                Task<CustomActionExecutionResult> raceTask = Task.Run(() => raceRunner.RunAsync(new CustomActionExecutionRequest
                {
                    Executable = PowerShellExe,
                    Arguments = ["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 10"],
                    Timeout = TimeSpan.FromSeconds(15)
                }));

                await Task.Delay(attempt * 15);
                raceRunner.Dispose();

                CustomActionExecutionResult raceResult = await raceTask;
                Assert.NotEqual(CustomActionExecutionStatus.StartFailed, raceResult.Status);
                Assert.Equal(CustomActionExecutionStatus.Cancelled, raceResult.Status);
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Win32WindowHelper_TryGetWindowTitle_HandlesZeroHandleSafely()
    {
        Assert.False(Win32WindowHelper.TryGetWindowTitle(nint.Zero, out string title));
        Assert.Equal(string.Empty, title);
    }

    private static string ResolvePowerShellExecutable()
    {
        string systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string winPs = Path.Combine(systemDir, "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(winPs) ? winPs : "powershell.exe";
    }

    private static async Task WaitForFileAsync(string path, TimeSpan timeout)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (File.Exists(path))
            {
                return;
            }

            await Task.Delay(30);
        }

        Assert.Fail($"Timed out waiting for signal file '{path}'.");
    }

    private static bool WaitUntilProcessExits(int pid, TimeSpan timeout)
    {
        try
        {
            using Process proc = Process.GetProcessById(pid);
            return proc.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"SnapLoom_RunnerTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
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
