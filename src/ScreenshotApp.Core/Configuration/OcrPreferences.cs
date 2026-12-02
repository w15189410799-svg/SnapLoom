using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 离线 OCR 引擎模式、当前激活语言包 ID 与子进程空闲超时持久化偏好（纯 net8.0 强类型不可变 record）。
/// </summary>
public sealed record OcrPreferences
{
    public const int DefaultWorkerIdleTimeoutSeconds = 45;
    public const int MinWorkerIdleTimeoutSeconds = 10;
    public const int MaxWorkerIdleTimeoutSeconds = 600;

    public OcrEngineMode EngineMode { get; init; } = OcrEngineMode.Auto;

    public int WorkerIdleTimeoutSeconds { get; init; } = DefaultWorkerIdleTimeoutSeconds;

    public string ActivePackId { get; init; } = OcrPackManifest.DefaultPackId;

    public TimeSpan GetWorkerIdleTimeout()
    {
        return TimeSpan.FromSeconds(NormalizeWorkerIdleTimeoutSeconds(WorkerIdleTimeoutSeconds));
    }

    public OcrPreferences Normalize()
    {
        return new OcrPreferences
        {
            EngineMode = Enum.IsDefined(EngineMode) ? EngineMode : OcrEngineMode.Auto,
            WorkerIdleTimeoutSeconds = NormalizeWorkerIdleTimeoutSeconds(WorkerIdleTimeoutSeconds),
            ActivePackId = NormalizeActivePackId(ActivePackId)
        };
    }

    public static string NormalizeActivePackId(string? packId)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            return OcrPackManifest.DefaultPackId;
        }

        string trimmed = packId.Trim();
        return OcrPackIdRules.IsValidPackId(trimmed)
            ? trimmed
            : OcrPackManifest.DefaultPackId;
    }

    public static int NormalizeWorkerIdleTimeoutSeconds(int seconds)
    {
        if (seconds < MinWorkerIdleTimeoutSeconds || seconds > MaxWorkerIdleTimeoutSeconds)
        {
            return DefaultWorkerIdleTimeoutSeconds;
        }

        return seconds;
    }
}
