using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.Platform.Windows.Ocr;

/// <summary>
/// 双轨离线 OCR 路由器：
/// - Auto（默认）：高精度离线包与 OcrWorker 就绪时优先走 OutOfProcessOcrService，
///   未装包或 Worker 启动失败/崩溃/超时时自动无缝降级回 WinRtOcrService；
/// - SystemWinRt：强制使用系统原生 Windows.Media.Ocr；
/// - HighAccuracyOnnx：仅使用高精度子进程引擎，未装包时返回清晰提示状态。
/// </summary>
public sealed class OcrEngineRouter : IOcrService, IDisposable
{
    private readonly IOcrService _systemOcrService;
    private readonly IOcrService _highAccuracyOcrService;
    private readonly bool _disposeOwnedServices;
    private readonly object _packLock = new();
    private string _fallbackActivePackId = OcrPackLocator.DefaultPackId;
    private int _mode;
    private int _disposed;

    public OcrEngineRouter(
        IOcrService systemOcrService,
        IOcrService highAccuracyOcrService,
        OcrEngineMode initialMode = OcrEngineMode.Auto,
        bool disposeOwnedServices = true)
    {
        ArgumentNullException.ThrowIfNull(systemOcrService);
        ArgumentNullException.ThrowIfNull(highAccuracyOcrService);

        _systemOcrService = systemOcrService;
        _highAccuracyOcrService = highAccuracyOcrService;
        _disposeOwnedServices = disposeOwnedServices;
        _mode = (int)ValidateMode(initialMode);
    }

    public OcrEngineMode Mode
    {
        get => (OcrEngineMode)Volatile.Read(ref _mode);
        set => Volatile.Write(ref _mode, (int)ValidateMode(value));
    }

    public string ActivePackId
    {
        get
        {
            if (_highAccuracyOcrService is OutOfProcessOcrService outOfProcess)
            {
                return outOfProcess.ActivePackId;
            }

            lock (_packLock)
            {
                return _fallbackActivePackId;
            }
        }
    }

    public bool SetActivePack(string packId)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        if (_highAccuracyOcrService is OutOfProcessOcrService outOfProcess)
        {
            return outOfProcess.SetActivePack(packId);
        }

        if (string.IsNullOrWhiteSpace(packId) || !OcrPackIdRules.IsValidPackId(packId.Trim()))
        {
            throw new ArgumentException($"Invalid OCR pack ID: '{packId}'.", nameof(packId));
        }

        string normalized = packId.Trim();
        lock (_packLock)
        {
            if (string.Equals(_fallbackActivePackId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _fallbackActivePackId = normalized;
            return true;
        }
    }

    public Task<bool> SetActivePackAsync(string packId, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.FromResult(false);
        }

        if (_highAccuracyOcrService is OutOfProcessOcrService outOfProcess)
        {
            return outOfProcess.SetActivePackAsync(packId, cancellationToken);
        }

        return Task.FromResult(SetActivePack(packId));
    }

    public bool IsHighAccuracyReady =>
        Volatile.Read(ref _disposed) == 0 && _highAccuracyOcrService.GetAvailability().IsAvailable;

    public bool IsSystemOcrChineseOnly =>
        Volatile.Read(ref _disposed) == 0 &&
        _systemOcrService is WinRtOcrService &&
        WinRtOcrService.IsOnlySimplifiedChineseInstalled();

    public Task StopActiveWorkerAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        if (_highAccuracyOcrService is OutOfProcessOcrService outOfProcess)
        {
            return outOfProcess.StopActiveWorkerAsync(cancellationToken);
        }

        return Task.CompletedTask;
    }

    public static OcrEngineRouter CreateDefault(
        OcrEngineMode initialMode = OcrEngineMode.Auto,
        OutOfProcessOcrOptions? workerOptions = null)
    {
        WinRtOcrService systemService = new();
        OutOfProcessOcrService workerService = new(workerOptions);
        return new OcrEngineRouter(systemService, workerService, initialMode, disposeOwnedServices: true);
    }

    public OcrAvailability GetAvailability()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return new OcrAvailability(false, null, "OCR router has been disposed.");
        }

        OcrEngineMode mode = Mode;
        return mode switch
        {
            OcrEngineMode.SystemWinRt => FormatAvailability("SystemWinRt", _systemOcrService.GetAvailability()),
            OcrEngineMode.HighAccuracyOnnx => FormatHighAccuracyAvailability(_highAccuracyOcrService.GetAvailability()),
            _ => ResolveAutoAvailability()
        };
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(
        OcrImageInput image,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        OcrEngineMode mode = Mode;
        switch (mode)
        {
            case OcrEngineMode.SystemWinRt:
                return await _systemOcrService.RecognizeAsync(image, cancellationToken).ConfigureAwait(false);

            case OcrEngineMode.HighAccuracyOnnx:
                OcrAvailability highAvailability = _highAccuracyOcrService.GetAvailability();
                if (!highAvailability.IsAvailable)
                {
                    return OcrRecognitionResult.NoLanguageInstalled(
                        string.IsNullOrWhiteSpace(highAvailability.Message)
                            ? "高精度离线 OCR 包尚未安装，请在托盘菜单下载高精度离线包或切换回自动/系统引擎。"
                            : highAvailability.Message);
                }

                return await _highAccuracyOcrService.RecognizeAsync(image, cancellationToken).ConfigureAwait(false);

            default:
                return await RecognizeAutoWithFallbackAsync(image, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (!_disposeOwnedServices)
        {
            return;
        }

        if (_highAccuracyOcrService is IDisposable disposableHigh)
        {
            disposableHigh.Dispose();
        }

        if (_systemOcrService is IDisposable disposableSystem)
        {
            disposableSystem.Dispose();
        }
    }

    private OcrAvailability ResolveAutoAvailability()
    {
        OcrAvailability high = _highAccuracyOcrService.GetAvailability();
        if (high.IsAvailable)
        {
            string message = string.IsNullOrWhiteSpace(high.Message)
                ? "Auto (Active: HighAccuracyOnnx)"
                : $"Auto (Active: HighAccuracyOnnx) - {high.Message}";
            return new OcrAvailability(true, high.PreferredLanguageTag, message);
        }

        OcrAvailability system = _systemOcrService.GetAvailability();
        if (system.IsAvailable)
        {
            string message = string.IsNullOrWhiteSpace(system.Message)
                ? "Auto (Active: SystemWinRt)"
                : $"Auto (Active: SystemWinRt) - {system.Message}";
            return new OcrAvailability(true, system.PreferredLanguageTag, message);
        }

        string detail = !string.IsNullOrWhiteSpace(system.Message)
            ? system.Message
            : high.Message ?? "No offline OCR engine is available.";
        return new OcrAvailability(false, null, $"Auto (Unavailable) - {detail}");
    }

    private async Task<OcrRecognitionResult> RecognizeAutoWithFallbackAsync(
        OcrImageInput image,
        CancellationToken cancellationToken)
    {
        OcrAvailability highAvailability = _highAccuracyOcrService.GetAvailability();
        if (!highAvailability.IsAvailable)
        {
            return await _systemOcrService.RecognizeAsync(image, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            OcrRecognitionResult highResult = await _highAccuracyOcrService
                .RecognizeAsync(image, cancellationToken)
                .ConfigureAwait(false);

            if (highResult.Status is OcrStatus.Success or OcrStatus.NoTextFound)
            {
                return highResult;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Worker startup/runtime failure: transparently fall back to SystemWinRt below.
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await _systemOcrService.RecognizeAsync(image, cancellationToken).ConfigureAwait(false);
    }

    private static OcrAvailability FormatAvailability(string label, OcrAvailability source)
    {
        string message = string.IsNullOrWhiteSpace(source.Message)
            ? label
            : $"{label} - {source.Message}";
        return new OcrAvailability(source.IsAvailable, source.PreferredLanguageTag, message);
    }

    private static OcrAvailability FormatHighAccuracyAvailability(OcrAvailability source)
    {
        if (source.IsAvailable)
        {
            return FormatAvailability("HighAccuracyOnnx", source);
        }

        string reason = string.IsNullOrWhiteSpace(source.Message)
            ? "高精度离线 OCR 包尚未安装。"
            : source.Message;
        return new OcrAvailability(false, null, $"HighAccuracyOnnx (Pack Missing) - {reason}");
    }

    private static OcrEngineMode ValidateMode(OcrEngineMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown OcrEngineMode value.");
        }

        return mode;
    }
}
