using System.Diagnostics;
using System.Globalization;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// OutOfProcessOcrService 运行选项。
/// </summary>
public sealed record OutOfProcessOcrOptions
{
    public static TimeSpan DefaultRequestTimeout { get; } = TimeSpan.FromSeconds(15);

    public static TimeSpan DefaultStartupConnectTimeout { get; } = TimeSpan.FromSeconds(5);

    public static TimeSpan DefaultWorkerIdleTimeout { get; } = TimeSpan.FromSeconds(45);

    public string WorkerExecutablePath { get; init; } = GetDefaultWorkerExecutablePath();

    public OcrPackLocator PackLocator { get; init; } = new();

    public string ActivePackId { get; init; } = OcrPackLocator.DefaultPackId;

    public TimeSpan RequestTimeout { get; init; } = DefaultRequestTimeout;

    public TimeSpan StartupConnectTimeout { get; init; } = DefaultStartupConnectTimeout;

    public TimeSpan WorkerIdleTimeout { get; init; } = DefaultWorkerIdleTimeout;

    internal IReadOnlyList<string>? ExtraWorkerArguments { get; init; }

    internal bool SkipPackCheckForTesting { get; init; }

    public static string GetDefaultWorkerExecutablePath()
    {
        return Path.Combine(AppContext.BaseDirectory, "ocr-worker", "ScreenshotApp.OcrWorker.exe");
    }

    internal void Validate(string paramName)
    {
        if (RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, RequestTimeout, "RequestTimeout must be positive.");
        }

        if (StartupConnectTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, StartupConnectTimeout, "StartupConnectTimeout must be positive.");
        }

        if (WorkerIdleTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, WorkerIdleTimeout, "WorkerIdleTimeout must be positive.");
        }
    }

    internal ProcessStartInfo BuildWorkerStartInfo(string pipeName, string? activePackId = null)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = WorkerExecutablePath,
            WorkingDirectory = Path.GetDirectoryName(WorkerExecutablePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false
        };

        startInfo.ArgumentList.Add($"--pipe={pipeName}");
        if (!SkipPackCheckForTesting)
        {
            string effectivePackId = string.IsNullOrWhiteSpace(activePackId) ? ActivePackId : activePackId.Trim();
            OcrPackStatus status = PackLocator.InspectPack(effectivePackId);
            if (!string.IsNullOrWhiteSpace(status.PackDirectory))
            {
                startInfo.ArgumentList.Add($"--pack-dir={status.PackDirectory}");
            }

            string runtimeDir = !string.IsNullOrWhiteSpace(status.RuntimeDirectory)
                ? status.RuntimeDirectory
                : status.PackDirectory;
            if (!string.IsNullOrWhiteSpace(runtimeDir))
            {
                startInfo.ArgumentList.Add($"--runtime-dir={runtimeDir}");
            }

            startInfo.ArgumentList.Add($"--preset={status.ModelPreset}");

            string detFile = Path.GetFileName(status.DetModelPath);
            if (!string.IsNullOrWhiteSpace(detFile))
            {
                startInfo.ArgumentList.Add($"--det={detFile}");
            }

            string recFile = Path.GetFileName(status.RecModelPath);
            if (!string.IsNullOrWhiteSpace(recFile))
            {
                startInfo.ArgumentList.Add($"--rec={recFile}");
            }

            string dictFile = Path.GetFileName(status.DictPath);
            if (!string.IsNullOrWhiteSpace(dictFile))
            {
                startInfo.ArgumentList.Add($"--dict={dictFile}");
            }

            string clsFile = Path.GetFileName(status.ClsModelPath);
            if (!string.IsNullOrWhiteSpace(clsFile))
            {
                startInfo.ArgumentList.Add($"--cls={clsFile}");
            }
        }

        startInfo.ArgumentList.Add(
            $"--idle-seconds={WorkerIdleTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}");

        if (ExtraWorkerArguments is not null)
        {
            for (int i = 0; i < ExtraWorkerArguments.Count; i++)
            {
                startInfo.ArgumentList.Add(ExtraWorkerArguments[i]);
            }
        }

        return startInfo;
    }

    internal bool TryValidatePrerequisites(out OcrStatus failureStatus, out string? reason)
    {
        return TryValidatePrerequisites(ActivePackId, out failureStatus, out reason, out _);
    }

    internal bool TryValidatePrerequisites(
        string? activePackId,
        out OcrStatus failureStatus,
        out string? reason,
        out OcrPackStatus? resolvedPackStatus)
    {
        resolvedPackStatus = null;
        if (!File.Exists(WorkerExecutablePath))
        {
            failureStatus = OcrStatus.Failed;
            reason = $"OCR worker executable not found: '{WorkerExecutablePath}'.";
            return false;
        }

        if (!SkipPackCheckForTesting)
        {
            string effectivePackId = string.IsNullOrWhiteSpace(activePackId) ? ActivePackId : activePackId.Trim();
            OcrPackStatus packStatus = PackLocator.InspectPack(effectivePackId);
            if (!packStatus.IsReady)
            {
                failureStatus = OcrStatus.NoLanguageInstalled;
                reason = packStatus.DiagnosticMessage;
                return false;
            }

            resolvedPackStatus = packStatus;
        }

        failureStatus = OcrStatus.Success;
        reason = null;
        return true;
    }
}
