using System.IO;
using System.Windows.Threading;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Recording;

namespace ScreenshotApp.App.Windows.Tests.Recording;

internal static class RecordingUiTestHelpers
{
    public static readonly MonitorInfo Primary150 = new(
        @"\\.\DISPLAY1",
        new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040),
        144,
        144,
        IsPrimary: true);

    public static readonly MonitorInfo RightSecondary100 = new(
        @"\\.\DISPLAY2",
        new PixelRect(1920, 0, 1920, 1080),
        new PixelRect(1920, 0, 1920, 1040),
        96,
        96,
        IsPrimary: false);

    public static MediaFoundationProbeResult HealthyMediaProbe => new(
        IsMp4Available: true,
        HasHardwareH264Encoder: true,
        HasSoftwareH264Encoder: true,
        MissingMediaFeaturePack: false,
        DiagnosticSummary: "Media Foundation H.264 可用（测试桩）。",
        IsAacAvailable: true);

    public static MediaFoundationProbeResult HealthyMediaProbeWithoutAac => new(
        IsMp4Available: true,
        HasHardwareH264Encoder: true,
        HasSoftwareH264Encoder: true,
        MissingMediaFeaturePack: false,
        DiagnosticSummary: "Media Foundation H.264 可用，但未检测到 AAC 编码器（测试桩）。",
        IsAacAvailable: false);

    public static MediaFoundationProbeResult MissingMediaPackProbe => new(
        IsMp4Available: false,
        HasHardwareH264Encoder: false,
        HasSoftwareH264Encoder: false,
        MissingMediaFeaturePack: true,
        DiagnosticSummary: "未检测到 mfplat.dll，缺少 Windows Media Feature Pack。");

    public static void RunOnStaThread(Action<Dispatcher> testBody)
    {
        Exception? captured = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                testBody(dispatcher);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    public static void PumpDispatcher(Dispatcher dispatcher)
    {
        DispatcherFrame frame = new();
        _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    public static string CreateTempTestDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), "SnapLoom_Tests", $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    public static void DeleteDirQuietly(string path)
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
        }
    }
}

internal sealed class FakeRecordingSessionClient : IRecordingSessionClient
{
    private readonly TaskCompletionSource<RecordingWorkerEvent> _terminalTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event Action<RecordingWorkerEvent>? EventReceived;
    public event Action<RecordingWorkerEvent>? Ready;
    public event Action<RecordingWorkerEvent>? Progress;
    public event Action<RecordingWorkerEvent>? AudioLevel;
    public event Action<RecordingWorkerEvent>? EncodingProgress;
    public event Action<RecordingWorkerEvent>? Completed;
    public event Action<RecordingWorkerEvent>? Cancelled;
    public event Action<RecordingWorkerEvent>? Error;

    public Task<RecordingWorkerEvent> CompletionTask => _terminalTcs.Task;

    public RecordingStartRequest? LastStartRequest { get; private set; }

    public int StartCalls { get; private set; }

    public int StopCalls { get; private set; }

    public int CancelCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public bool AutoCompleteOnStop { get; set; } = true;

    public bool CreateFakeOutputFileOnComplete { get; set; } = true;

    public bool ThrowOnStart { get; set; }

    public bool AutoEmitReadyOnStart { get; set; } = true;

    public bool? ReadyHasAudioTrackOverride { get; set; }

    public string? ReadyAudioNoticeOverride { get; set; }

    public Task StartAsync(RecordingStartRequest request, CancellationToken cancellationToken = default)
    {
        StartCalls++;
        LastStartRequest = request;
        if (ThrowOnStart)
        {
            throw new InvalidOperationException("Simulated worker start failure.");
        }

        if (!string.IsNullOrWhiteSpace(request.OutputFilePath))
        {
            string? dir = Path.GetDirectoryName(request.OutputFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // 模拟录制中的半成品输出文件，便于验证取消/异常清理。
            File.WriteAllBytes(request.OutputFilePath, [0x00, 0x01, 0x02, 0x03]);
        }

        if (!string.IsNullOrWhiteSpace(request.TempDirectory))
        {
            Directory.CreateDirectory(request.TempDirectory);
            File.WriteAllBytes(Path.Combine(request.TempDirectory, "frames.tmp"), [0xAA, 0xBB]);
        }

        if (AutoEmitReadyOnStart)
        {
            Emit(RecordingWorkerEvent.CreateReady(
                usedHardwareEncoder: true,
                hasAudioTrack: ReadyHasAudioTrackOverride ?? request.CaptureSystemAudio,
                audioNotice: ReadyAudioNoticeOverride));
        }

        return Task.CompletedTask;
    }

    public Task<RecordingWorkerEvent> StopAsync(CancellationToken cancellationToken = default)
    {
        StopCalls++;
        if (AutoCompleteOnStop && LastStartRequest is not null)
        {
            EmitEncodingProgress(50);
            EmitEncodingProgress(100);
            EmitCompleted(elapsedMs: 3200, bytes: 1024 * 64);
        }

        return _terminalTcs.Task;
    }

    public Task<RecordingWorkerEvent> CancelAsync(CancellationToken cancellationToken = default)
    {
        CancelCalls++;
        EmitCancelled();
        return _terminalTcs.Task;
    }

    public void EmitProgress(long elapsedMs, long frames = 30, long dropped = 0, long bytes = 4096)
    {
        Emit(RecordingWorkerEvent.CreateProgress(elapsedMs, frames, dropped, bytes));
    }

    public void EmitAudioLevel(long elapsedMs, float rms, float peak, string? audioNotice = null)
    {
        Emit(RecordingWorkerEvent.CreateAudioLevel(elapsedMs, rms, peak, audioNotice));
    }

    public void EmitEncodingProgress(int percent)
    {
        Emit(RecordingWorkerEvent.CreateEncodingProgress(percent));
    }

    public void EmitCompleted(long elapsedMs = 2500, long bytes = 4096, bool usedHardware = true)
    {
        string outputPath = LastStartRequest?.OutputFilePath ?? string.Empty;
        if (CreateFakeOutputFileOnComplete && !string.IsNullOrWhiteSpace(outputPath))
        {
            byte[] payload = new byte[Math.Max(16, (int)Math.Min(bytes, 4096))];
            File.WriteAllBytes(outputPath, payload);
        }

        Emit(RecordingWorkerEvent.CreateCompleted(outputPath, elapsedMs, 60, 0, bytes, usedHardware));
    }

    public void EmitCancelled()
    {
        Emit(RecordingWorkerEvent.CreateCancelled());
    }

    public void EmitError(RecordingErrorCode code, string message)
    {
        Emit(RecordingWorkerEvent.CreateError(code, message));
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        DisposeCalls++;
        _ = _terminalTcs.TrySetResult(RecordingWorkerEvent.CreateCancelled());
    }

    private void Emit(RecordingWorkerEvent evt)
    {
        switch (evt.Kind)
        {
            case RecordingEventKind.Ready:
                Ready?.Invoke(evt);
                break;
            case RecordingEventKind.Progress:
                Progress?.Invoke(evt);
                break;
            case RecordingEventKind.AudioLevel:
                AudioLevel?.Invoke(evt);
                break;
            case RecordingEventKind.EncodingProgress:
                EncodingProgress?.Invoke(evt);
                break;
            case RecordingEventKind.Completed:
                _ = _terminalTcs.TrySetResult(evt);
                Completed?.Invoke(evt);
                break;
            case RecordingEventKind.Cancelled:
                _ = _terminalTcs.TrySetResult(evt);
                Cancelled?.Invoke(evt);
                break;
            case RecordingEventKind.Error:
                _ = _terminalTcs.TrySetResult(evt);
                Error?.Invoke(evt);
                break;
        }

        EventReceived?.Invoke(evt);
    }
}

internal sealed class RecordingFakeClipboardService : IClipboardService
{
    public int SetImagePngCalls { get; private set; }
    public int SetImageCalls { get; private set; }
    public int SetFileDropListCalls { get; private set; }
    public int SetTextCalls { get; private set; }
    public IReadOnlyList<string>? LastFileDropList { get; private set; }
    public string? LastText { get; private set; }
    public bool NextFileDropResult { get; set; } = true;

    public bool SetImagePng(ReadOnlySpan<byte> pngBytes)
    {
        SetImagePngCalls++;
        return true;
    }

    public bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes)
    {
        SetImageCalls++;
        return true;
    }

    public bool SetFileDropList(IReadOnlyList<string> filePaths)
    {
        SetFileDropListCalls++;
        LastFileDropList = [.. filePaths];
        return NextFileDropResult;
    }

    public bool SetText(string text)
    {
        SetTextCalls++;
        LastText = text;
        return true;
    }

    public bool TryGetImage(out ClipboardImageData? imageData)
    {
        imageData = null;
        return false;
    }
}
