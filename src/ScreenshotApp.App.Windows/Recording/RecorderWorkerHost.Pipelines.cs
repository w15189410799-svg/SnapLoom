using System.IO;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Core.Recording.Gif;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Recording.Audio;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class RecorderWorkerHost
{
    private async Task ExecuteRecordingSessionAsync(
        RecordingStartRequest request,
        string fullOutputPath,
        string effectiveTempDirectory,
        TextReader input,
        TextWriter output,
        CancellationToken outerToken)
    {
        if (request.Format.IsAudioOnly())
        {
            await ExecuteAudioOnlySessionAsync(request, fullOutputPath, input, output, outerToken)
                .ConfigureAwait(false);
            return;
        }

        MediaFoundationProbeResult? probe = null;
        if (request.Format == RecordingFormat.Mp4)
        {
            probe = _deps.ProbeMediaFoundation();
            if (probe.MissingMediaFeaturePack)
            {
                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateError(RecordingErrorCode.MediaFeaturePackMissing, probe.DiagnosticSummary),
                    outerToken).ConfigureAwait(false);
                return;
            }

            if (!probe.IsMp4Available)
            {
                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateError(RecordingErrorCode.EncoderInitFailed, probe.DiagnosticSummary),
                    outerToken).ConfigureAwait(false);
                return;
            }
        }

        string? outputDirectory = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        IRecordingFrameSource? frameSource = null;
        ISystemAudioCaptureSource? audioSource = null;
        SystemAudioCapturePump? audioPump = null;
        IMp4Nv12Encoder? mp4Encoder = null;
        StreamingGifEncoderSession? gifSession = null;
        CancellationTokenSource? audioStopCts = null;
        Task? audioLoopTask = null;
        string? tempMp4OutputPath = null;
        string? tempGifOutputPath = null;
        bool hasAudioTrack = false;
        string? audioDegradeNotice = null;
        bool completedSuccessfully = false;

        using SessionControlState control = new(outerToken);
        Task? controlListenerTask = null;

        try
        {
            frameSource = _deps.CreateFrameSource(request.Region, request.CaptureCursor);
            int width = frameSource.Width;
            int height = frameSource.Height;
            int stride = checked(width * 4);
            byte[] bgraBuffer = new byte[checked(stride * height)];
            byte[]? nv12Buffer = null;

            bool usedHardwareEncoder = false;
            if (request.Format == RecordingFormat.Mp4)
            {
                if (width < 2 || (width & 1) != 0 || height < 2 || (height & 1) != 0)
                {
                    throw new RecordingOperationException(
                        RecordingErrorCode.InvalidRequest,
                        $"MP4 帧源宽高必须为不小于 2 的偶数，实际为 {width}×{height}。");
                }

                nv12Buffer = new byte[Bt709Nv12Converter.GetRequiredNv12ByteLength(width, height)];
                tempMp4OutputPath = $"{fullOutputPath}.{Guid.NewGuid():N}.tmp.mp4";
                int clampedQuality = Math.Clamp(request.Mp4Quality, 1, 100);
                int audioBitrate = AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(request.AudioBitrateBytesPerSecond);

                if (request.CaptureSystemAudio)
                {
                    if (probe is not { IsAacAvailable: true })
                    {
                        audioDegradeNotice = "当前系统未检测到可用的 AAC 音频编码器，已自动切换为静音录制。";
                    }
                    else
                    {
                        try
                        {
                            audioSource = _deps.CreateAudioCaptureSource();
                        }
                        catch
                        {
                            audioDegradeNotice = "未检测到可用音频输出设备，已自动切换为静音录制。";
                        }
                    }
                }

                if (audioSource is not null)
                {
                    try
                    {
                        mp4Encoder = _deps.CreateMp4EncoderInternal(
                            tempMp4OutputPath,
                            width,
                            height,
                            request.Fps,
                            clampedQuality,
                            enableAudio: true,
                            audioBitrateBytesPerSecond: audioBitrate);
                    }
                    catch (RecordingOperationException ex) when (ex.ErrorCode == RecordingErrorCode.EncoderInitFailed)
                    {
                        audioSource.Dispose();
                        audioSource = null;
                        TryDeleteFileQuietly(tempMp4OutputPath);
                        audioDegradeNotice = "系统音频编码器初始化失败，已自动切换为静音录制。";
                        mp4Encoder = _deps.CreateMp4EncoderInternal(
                            tempMp4OutputPath,
                            width,
                            height,
                            request.Fps,
                            clampedQuality,
                            enableAudio: false,
                            audioBitrateBytesPerSecond: audioBitrate);
                    }
                }
                else
                {
                    mp4Encoder = _deps.CreateMp4EncoderInternal(
                        tempMp4OutputPath,
                        width,
                        height,
                        request.Fps,
                        clampedQuality,
                        enableAudio: false,
                        audioBitrateBytesPerSecond: audioBitrate);
                }

                usedHardwareEncoder = mp4Encoder.UsedHardwareEncoder;
                hasAudioTrack = audioSource is not null && mp4Encoder.HasAudioStream;
                if (!hasAudioTrack && audioSource is not null)
                {
                    audioSource.Dispose();
                    audioSource = null;
                }

                if (hasAudioTrack)
                {
                    IMp4Nv12Encoder capturedEncoder = mp4Encoder;
                    audioPump = new SystemAudioCapturePump(
                        _deps,
                        audioSource!,
                        (pcm, timing) => capturedEncoder.WritePcm16Audio(pcm, timing.SampleTimeHns, timing.DurationHns),
                        emitAudioLevelAsync: null,
                        emitNoticeAsync: (notice, elapsedMs, token) =>
                            TryEmitEventAsync(output, RecordingWorkerEvent.CreateAudioLevel(elapsedMs, 0f, 0f, notice)),
                        emitProgressAsync: null);
                }
            }
            else
            {
                gifSession = new StreamingGifEncoderSession(width, height, effectiveTempDirectory, loopForever: true);
            }

            frameSource.Start();
            await EmitEventAsync(
                output,
                RecordingWorkerEvent.CreateReady(usedHardwareEncoder, hasAudioTrack, audioDegradeNotice),
                outerToken).ConfigureAwait(false);

            controlListenerTask = Task.Run(
                () => ListenForControlCommandsAsync(input, control),
                CancellationToken.None);

            CaptureLoopMetrics metrics = await RunCfrCaptureLoopAsync(
                request,
                frameSource,
                mp4Encoder,
                gifSession,
                bgraBuffer,
                nv12Buffer,
                stride,
                tempMp4OutputPath,
                output,
                control,
                outerToken,
                onFirstFrameCaptured: audioPump is null
                    ? null
                    : startHns =>
                    {
                        audioStopCts = new CancellationTokenSource();
                        audioPump.StartSynchronized(startHns);
                        CancellationToken stopToken = audioStopCts.Token;
                        audioLoopTask = Task.Run(
                            async () =>
                            {
                                try
                                {
                                    await audioPump.RunLoopAsync(0L, stopToken, control.CancelToken, outerToken)
                                        .ConfigureAwait(false);
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException)
                                {
                                    control.RequestStop();
                                    throw;
                                }
                            },
                            CancellationToken.None);
                    }).ConfigureAwait(false);

            // 严格先停音频采集循环并等待收尾，再释放采集源（归零 WASAPI + D3D11/DXGI/WGC 句柄）
            await StopAndAwaitAudioLoopAsync(audioStopCts, audioLoopTask, suppressExceptions: control.IsCancelRequested)
                .ConfigureAwait(false);
            audioLoopTask = null;

            audioSource?.Dispose();
            audioSource = null;
            frameSource.Dispose();
            frameSource = null;

            if (control.IsCancelRequested)
            {
                mp4Encoder?.Dispose();
                mp4Encoder = null;
                gifSession?.Dispose();
                gifSession = null;
                TryDeleteFileQuietly(tempMp4OutputPath);
                tempMp4OutputPath = null;

                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateCancelled(metrics.ElapsedMs, metrics.CapturedFrames),
                    outerToken).ConfigureAwait(false);
                return;
            }

            if (metrics.CapturedFrames == 0)
            {
                mp4Encoder?.Dispose();
                mp4Encoder = null;
                gifSession?.Dispose();
                gifSession = null;
                TryDeleteFileQuietly(tempMp4OutputPath);
                tempMp4OutputPath = null;

                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateError(RecordingErrorCode.CaptureAccessDenied, "未捕获到任何视频帧，已中止保存。"),
                    outerToken).ConfigureAwait(false);
                return;
            }

            if (request.Format == RecordingFormat.Mp4)
            {
                if (audioPump is not null && hasAudioTrack)
                {
                    audioPump.WriteTrailingSilence(metrics.FinalVideoDurationHns, control.CancelToken);
                }

                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(50), outerToken)
                    .ConfigureAwait(false);
                mp4Encoder!.FinalizeVideo();
                mp4Encoder.Dispose();
                mp4Encoder = null;

                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(85), outerToken)
                    .ConfigureAwait(false);
                _ = Mp4FastStartRelocator.Relocate(tempMp4OutputPath!, control.CancelToken);

                File.Move(tempMp4OutputPath!, fullOutputPath, overwrite: true);
                tempMp4OutputPath = null;

                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(100), outerToken)
                    .ConfigureAwait(false);
            }
            else
            {
                tempGifOutputPath = $"{fullOutputPath}.{Guid.NewGuid():N}.gif.tmp";
                int lastPercent = -1;
                SynchronousProgress<double> progress = new(ratio =>
                {
                    int pct = Math.Clamp((int)Math.Round(ratio * 100.0), 0, 100);
                    if (pct > lastPercent)
                    {
                        lastPercent = pct;
                        EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(pct), CancellationToken.None)
                            .GetAwaiter()
                            .GetResult();
                    }
                });

                using (FileStream gifOut = new(tempGifOutputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                {
                    gifSession!.Finish(gifOut, progress, control.CancelToken);
                }

                gifSession!.Dispose();
                gifSession = null;

                File.Move(tempGifOutputPath, fullOutputPath, overwrite: true);
                tempGifOutputPath = null;
            }

            completedSuccessfully = true;
            long finalBytes = TryGetFileLength(fullOutputPath);
            await EmitEventAsync(
                output,
                RecordingWorkerEvent.CreateCompleted(
                    fullOutputPath,
                    metrics.ElapsedMs,
                    metrics.CapturedFrames,
                    metrics.DroppedFrames,
                    finalBytes,
                    usedHardwareEncoder,
                    hasAudioTrack,
                    audioDegradeNotice),
                outerToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (control.IsCancelRequested && !outerToken.IsCancellationRequested)
        {
            await StopAndAwaitAudioLoopAsync(audioStopCts, audioLoopTask, suppressExceptions: true)
                .ConfigureAwait(false);
            audioLoopTask = null;

            audioSource?.Dispose();
            frameSource?.Dispose();
            mp4Encoder?.Dispose();
            gifSession?.Dispose();
            audioSource = null;
            frameSource = null;
            mp4Encoder = null;
            gifSession = null;
            TryDeleteFileQuietly(tempMp4OutputPath);
            TryDeleteFileQuietly(tempGifOutputPath);
            tempMp4OutputPath = null;
            tempGifOutputPath = null;

            await TryEmitEventAsync(output, RecordingWorkerEvent.CreateCancelled()).ConfigureAwait(false);
        }
        finally
        {
            control.StopListening();
            await StopAndAwaitAudioLoopAsync(audioStopCts, audioLoopTask, suppressExceptions: true)
                .ConfigureAwait(false);
            audioStopCts?.Dispose();
            audioSource?.Dispose();
            frameSource?.Dispose();
            mp4Encoder?.Dispose();
            gifSession?.Dispose();

            if (!completedSuccessfully)
            {
                TryDeleteFileQuietly(tempMp4OutputPath);
                TryDeleteFileQuietly(tempGifOutputPath);
            }

            if (controlListenerTask is not null)
            {
                try
                {
                    await controlListenerTask.WaitAsync(TimeSpan.FromMilliseconds(200), CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
    }

    private static async Task StopAndAwaitAudioLoopAsync(
        CancellationTokenSource? audioStopCts,
        Task? audioLoopTask,
        bool suppressExceptions)
    {
        if (audioStopCts is not null)
        {
            try
            {
                audioStopCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (audioLoopTask is null)
        {
            return;
        }

        if (suppressExceptions)
        {
            try
            {
                await audioLoopTask.ConfigureAwait(false);
            }
            catch
            {
            }

            return;
        }

        await audioLoopTask.ConfigureAwait(false);
    }

    private const int MaxMp4CatchUpFramesPerTick = 8;

    private async Task<CaptureLoopMetrics> RunCfrCaptureLoopAsync(
        RecordingStartRequest request,
        IRecordingFrameSource frameSource,
        IMp4Nv12Encoder? mp4Encoder,
        StreamingGifEncoderSession? gifSession,
        byte[] bgraBuffer,
        byte[]? nv12Buffer,
        int stride,
        string? activeMp4OutputPath,
        TextWriter output,
        SessionControlState control,
        CancellationToken outerToken,
        Action<long>? onFirstFrameCaptured = null)
    {
        long waitStartMs = _deps.ReadMonotonicMilliseconds();
        long waitTimeoutMs = Math.Max(50L, (long)_deps.FirstFrameWaitTimeout.TotalMilliseconds);

        while (!frameSource.HasFrame && !control.IsCancelRequested && !control.IsStopRequested)
        {
            if (_deps.ReadMonotonicMilliseconds() - waitStartMs >= waitTimeoutMs)
            {
                throw new RecordingOperationException(
                    RecordingErrorCode.CaptureAccessDenied,
                    "等待 WGC 首帧超时，未捕获到屏幕画面。");
            }

            await DelayIgnoringCancellationAsync(TimeSpan.FromMilliseconds(10), control.LoopWakeToken)
                .ConfigureAwait(false);
        }

        if (control.IsCancelRequested)
        {
            return new CaptureLoopMetrics(0, 0, 0, 0);
        }

        int width = frameSource.Width;
        int height = frameSource.Height;
        int fps = request.Fps;
        double frameIntervalMs = 1000.0 / fps;
        long maxDurationMs = (long)request.MaxDurationSeconds * 1000L;
        long progressIntervalMs = Math.Max(50L, (long)_deps.ProgressReportInterval.TotalMilliseconds);

        long recordStartHns = _deps.ReadMonotonicHns();
        long recordStartMs = _deps.ReadMonotonicMilliseconds();
        if (frameSource.HasFrame)
        {
            onFirstFrameCaptured?.Invoke(recordStartHns);
        }

        long lastProgressMs = recordStartMs - progressIntervalMs;
        long capturedFrames = 0;
        long slotIndex = 0;
        long droppedFrames = 0;
        long emittedGifCs = 0;
        bool hasCachedFrame = false;
        bool emittedInitialProgress = false;

        while (!control.IsCancelRequested)
        {
            long elapsedMs = Math.Max(0L, _deps.ReadMonotonicMilliseconds() - recordStartMs);
            if (capturedFrames > 0 && (control.IsStopRequested || elapsedMs >= maxDurationMs))
            {
                break;
            }

            if (frameSource.TryCopyLatestBgraFrame(bgraBuffer, stride))
            {
                hasCachedFrame = true;
            }

            if (!hasCachedFrame)
            {
                if (control.IsStopRequested)
                {
                    break;
                }

                await DelayIgnoringCancellationAsync(TimeSpan.FromMilliseconds(10), control.LoopWakeToken)
                    .ConfigureAwait(false);
                continue;
            }

            long afterCopyMs = Math.Max(0L, _deps.ReadMonotonicMilliseconds() - recordStartMs);
            long afterEncodeMs;

            if (request.Format == RecordingFormat.Mp4)
            {
                Bt709Nv12Converter.ConvertBgraToNv12(bgraBuffer, width, height, stride, nv12Buffer!);
                WriteMp4Slot(mp4Encoder!, nv12Buffer!, slotIndex, fps);
                slotIndex++;
                capturedFrames++;

                afterEncodeMs = Math.Max(0L, _deps.ReadMonotonicMilliseconds() - recordStartMs);
                if (!control.IsCancelRequested)
                {
                    long clampedAfterMs = Math.Min(afterEncodeMs, maxDurationMs);
                    long expectedSlots = (long)Math.Floor((clampedAfterMs * (double)fps) / 1000.0);
                    long behindSlots = expectedSlots - slotIndex;
                    if (behindSlots > 0)
                    {
                        int catchUpCount = (int)Math.Min(behindSlots, MaxMp4CatchUpFramesPerTick);
                        for (int c = 0; c < catchUpCount && !control.IsCancelRequested; c++)
                        {
                            WriteMp4Slot(mp4Encoder!, nv12Buffer!, slotIndex, fps);
                            slotIndex++;
                            capturedFrames++;
                            droppedFrames++;
                        }

                        afterEncodeMs = Math.Max(0L, _deps.ReadMonotonicMilliseconds() - recordStartMs);
                    }
                }
            }
            else
            {
                slotIndex++;
                long nominalTargetCs = ((slotIndex * 100L) + (fps / 2)) / fps;
                long frameEndEstimateMs = Math.Max(afterCopyMs, elapsedMs + (long)Math.Round(frameIntervalMs));
                long wallTargetCs = (long)Math.Round(frameEndEstimateMs / 10.0);
                long targetCs = Math.Max(nominalTargetCs, wallTargetCs);
                int delayCs = (int)Math.Max(1L, targetCs - emittedGifCs);
                emittedGifCs += delayCs;

                gifSession!.AddFrame(bgraBuffer, stride, delayCs);
                capturedFrames++;

                afterEncodeMs = Math.Max(0L, _deps.ReadMonotonicMilliseconds() - recordStartMs);
                long clampedAfterMs = Math.Min(afterEncodeMs, maxDurationMs);
                long expectedSlots = (long)Math.Floor((clampedAfterMs * (double)fps) / 1000.0);
                if (expectedSlots > slotIndex)
                {
                    droppedFrames += expectedSlots - slotIndex;
                    slotIndex = expectedSlots;
                }
            }

            if (!emittedInitialProgress || afterEncodeMs - lastProgressMs >= progressIntervalMs)
            {
                emittedInitialProgress = true;
                lastProgressMs = afterEncodeMs;
                long approxBytes = request.Format == RecordingFormat.Mp4
                    ? (string.IsNullOrEmpty(activeMp4OutputPath) ? 0 : TryGetFileLength(activeMp4OutputPath))
                    : gifSession!.StoredFrameCount * (long)width * height;
                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateProgress(afterEncodeMs, capturedFrames, droppedFrames, approxBytes),
                    outerToken).ConfigureAwait(false);
            }

            if (control.IsStopRequested || control.IsCancelRequested || afterEncodeMs >= maxDurationMs)
            {
                break;
            }

            long nextTickMs = (long)Math.Round(slotIndex * frameIntervalMs);
            long waitMs = nextTickMs - afterEncodeMs;
            if (waitMs > 0)
            {
                await DelayIgnoringCancellationAsync(TimeSpan.FromMilliseconds(waitMs), control.LoopWakeToken)
                    .ConfigureAwait(false);
            }
        }

        long finalElapsedMs = Math.Max(0L, _deps.ReadMonotonicMilliseconds() - recordStartMs);
        long finalVideoDurationHns = request.Format == RecordingFormat.Mp4 && fps > 0
            ? (slotIndex * 10_000_000L) / fps
            : 0L;
        return new CaptureLoopMetrics(finalElapsedMs, capturedFrames, droppedFrames, finalVideoDurationHns);
    }

    private static void WriteMp4Slot(IMp4Nv12Encoder encoder, ReadOnlySpan<byte> nv12Buffer, long slotIndex, int fps)
    {
        long sampleTimeHns = (slotIndex * 10_000_000L) / fps;
        long nextSampleTimeHns = ((slotIndex + 1) * 10_000_000L) / fps;
        long sampleDurationHns = Math.Max(1L, nextSampleTimeHns - sampleTimeHns);
        encoder.WriteNv12Frame(nv12Buffer, sampleTimeHns, sampleDurationHns);
    }

    private async Task DelayIgnoringCancellationAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            await _deps.DelayAsync(delay, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task ListenForControlCommandsAsync(TextReader input, SessionControlState control)
    {
        try
        {
            while (!control.ListenerToken.IsCancellationRequested)
            {
                BoundedLineReadResult read = await RecordingIpcJsonProtocol
                    .ReadBoundedLineAsync(input, cancellationToken: control.ListenerToken)
                    .ConfigureAwait(false);

                if (read.ReachedEof)
                {
                    if (!control.IsStopRequested)
                    {
                        control.RequestCancel();
                    }

                    break;
                }

                if (read.ExceededLimit || string.IsNullOrWhiteSpace(read.Line))
                {
                    continue;
                }

                if (RecordingIpcJsonProtocol.TryDeserializeCommand(read.Line, out RecordingWorkerCommand? cmd, out _))
                {
                    if (cmd.Kind == RecordingCommandKind.Stop)
                    {
                        control.RequestStop();
                    }
                    else if (cmd.Kind == RecordingCommandKind.Cancel)
                    {
                        control.RequestCancel();
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
            if (!control.IsStopRequested)
            {
                control.RequestCancel();
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static long TryGetFileLength(string filePath)
    {
        try
        {
            FileInfo info = new(filePath);
            return info.Exists ? info.Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private readonly record struct CaptureLoopMetrics(
        long ElapsedMs,
        long CapturedFrames,
        long DroppedFrames,
        long FinalVideoDurationHns);

    private sealed class SynchronousProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value)
        {
            onReport(value);
        }
    }

    private sealed class SessionControlState : IDisposable
    {
        private readonly CancellationTokenSource _stopCts = new();
        private readonly CancellationTokenSource _cancelCts;
        private readonly CancellationTokenSource _loopWakeCts;
        private readonly CancellationTokenSource _listenerCts;
        private int _stopRequested;
        private int _cancelRequested;

        public SessionControlState(CancellationToken outerToken)
        {
            _cancelCts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
            _loopWakeCts = CancellationTokenSource.CreateLinkedTokenSource(_stopCts.Token, _cancelCts.Token);
            _listenerCts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
        }

        public bool IsStopRequested => Volatile.Read(ref _stopRequested) != 0;

        public bool IsCancelRequested => Volatile.Read(ref _cancelRequested) != 0 || _cancelCts.IsCancellationRequested;

        public CancellationToken StopToken => _stopCts.Token;

        public CancellationToken CancelToken => _cancelCts.Token;

        public CancellationToken LoopWakeToken => _loopWakeCts.Token;

        public CancellationToken ListenerToken => _listenerCts.Token;

        public void RequestStop()
        {
            if (Interlocked.Exchange(ref _stopRequested, 1) == 0)
            {
                SafeCancel(_stopCts);
            }
        }

        public void RequestCancel()
        {
            if (Interlocked.Exchange(ref _cancelRequested, 1) == 0)
            {
                SafeCancel(_cancelCts);
            }
        }

        public void StopListening()
        {
            SafeCancel(_listenerCts);
        }

        public void Dispose()
        {
            _listenerCts.Dispose();
            _loopWakeCts.Dispose();
            _cancelCts.Dispose();
            _stopCts.Dispose();
        }

        private static void SafeCancel(CancellationTokenSource cts)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
