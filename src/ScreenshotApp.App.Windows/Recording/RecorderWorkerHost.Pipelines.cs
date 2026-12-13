using System.IO;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Core.Recording.Gif;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;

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
        if (request.Format == RecordingFormat.Mp4)
        {
            MediaFoundationProbeResult probe = _deps.ProbeMediaFoundation();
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
        IMp4Nv12Encoder? mp4Encoder = null;
        StreamingGifEncoderSession? gifSession = null;
        string? tempGifOutputPath = null;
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
                mp4Encoder = _deps.CreateMp4Encoder(
                    fullOutputPath,
                    width,
                    height,
                    request.Fps,
                    Math.Clamp(request.Mp4Quality, 1, 100));
                usedHardwareEncoder = mp4Encoder.UsedHardwareEncoder;
            }
            else
            {
                gifSession = new StreamingGifEncoderSession(width, height, effectiveTempDirectory, loopForever: true);
            }

            frameSource.Start();
            await EmitEventAsync(output, RecordingWorkerEvent.CreateReady(usedHardwareEncoder), outerToken)
                .ConfigureAwait(false);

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
                fullOutputPath,
                output,
                control,
                outerToken).ConfigureAwait(false);

            // 先释放采集源（立刻归零 D3D11/DXGI/WGC 句柄）
            frameSource.Dispose();
            frameSource = null;

            if (control.IsCancelRequested)
            {
                mp4Encoder?.Dispose();
                mp4Encoder = null;
                gifSession?.Dispose();
                gifSession = null;
                TryDeleteFileQuietly(fullOutputPath);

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
                TryDeleteFileQuietly(fullOutputPath);

                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateError(RecordingErrorCode.CaptureAccessDenied, "未捕获到任何视频帧，已中止保存。"),
                    outerToken).ConfigureAwait(false);
                return;
            }

            if (request.Format == RecordingFormat.Mp4)
            {
                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(50), outerToken)
                    .ConfigureAwait(false);
                mp4Encoder!.FinalizeVideo();
                mp4Encoder.Dispose();
                mp4Encoder = null;

                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(85), outerToken)
                    .ConfigureAwait(false);
                _ = Mp4FastStartRelocator.Relocate(fullOutputPath, control.CancelToken);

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
                    usedHardwareEncoder),
                outerToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (control.IsCancelRequested && !outerToken.IsCancellationRequested)
        {
            frameSource?.Dispose();
            mp4Encoder?.Dispose();
            gifSession?.Dispose();
            frameSource = null;
            mp4Encoder = null;
            gifSession = null;
            TryDeleteFileQuietly(tempGifOutputPath);
            TryDeleteFileQuietly(fullOutputPath);

            await TryEmitEventAsync(output, RecordingWorkerEvent.CreateCancelled()).ConfigureAwait(false);
        }
        finally
        {
            control.StopListening();
            frameSource?.Dispose();
            mp4Encoder?.Dispose();
            gifSession?.Dispose();

            if (!completedSuccessfully)
            {
                TryDeleteFileQuietly(tempGifOutputPath);
                TryDeleteFileQuietly(fullOutputPath);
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

    private async Task<CaptureLoopMetrics> RunCfrCaptureLoopAsync(
        RecordingStartRequest request,
        IRecordingFrameSource frameSource,
        IMp4Nv12Encoder? mp4Encoder,
        StreamingGifEncoderSession? gifSession,
        byte[] bgraBuffer,
        byte[]? nv12Buffer,
        int stride,
        string fullOutputPath,
        TextWriter output,
        SessionControlState control,
        CancellationToken outerToken)
    {
        long waitStartMs = _deps.GetMonotonicMilliseconds();
        long waitTimeoutMs = Math.Max(50L, (long)_deps.FirstFrameWaitTimeout.TotalMilliseconds);

        while (!frameSource.HasFrame && !control.IsCancelRequested && !control.IsStopRequested)
        {
            if (_deps.GetMonotonicMilliseconds() - waitStartMs >= waitTimeoutMs)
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
            return new CaptureLoopMetrics(0, 0, 0);
        }

        int width = frameSource.Width;
        int height = frameSource.Height;
        int fps = request.Fps;
        long maxDurationMs = (long)request.MaxDurationSeconds * 1000L;
        long progressIntervalMs = Math.Max(50L, (long)_deps.ProgressReportInterval.TotalMilliseconds);

        long recordStartMs = _deps.GetMonotonicMilliseconds();
        long lastProgressMs = recordStartMs - progressIntervalMs;
        long frameIndex = 0;
        long droppedFrames = 0;
        long emittedGifCs = 0;
        bool hasCachedFrame = false;

        while (!control.IsCancelRequested)
        {
            long elapsedMs = Math.Max(0L, _deps.GetMonotonicMilliseconds() - recordStartMs);
            if (frameIndex > 0 && (control.IsStopRequested || elapsedMs >= maxDurationMs))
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

            if (request.Format == RecordingFormat.Mp4)
            {
                long sampleTimeHns = (frameIndex * 10_000_000L) / fps;
                long nextSampleTimeHns = ((frameIndex + 1) * 10_000_000L) / fps;
                long sampleDurationHns = Math.Max(1L, nextSampleTimeHns - sampleTimeHns);

                Bt709Nv12Converter.ConvertBgraToNv12(bgraBuffer, width, height, stride, nv12Buffer!);
                mp4Encoder!.WriteNv12Frame(nv12Buffer!, sampleTimeHns, sampleDurationHns);
            }
            else
            {
                long targetCs = (((frameIndex + 1) * 100L) + (fps / 2)) / fps;
                int delayCs = (int)Math.Max(1L, targetCs - emittedGifCs);
                emittedGifCs += delayCs;
                gifSession!.AddFrame(bgraBuffer, stride, delayCs);
            }

            frameIndex++;
            long afterEncodeMs = Math.Max(0L, _deps.GetMonotonicMilliseconds() - recordStartMs);
            if (frameIndex == 1 || afterEncodeMs - lastProgressMs >= progressIntervalMs)
            {
                lastProgressMs = afterEncodeMs;
                long approxBytes = request.Format == RecordingFormat.Mp4
                    ? TryGetFileLength(fullOutputPath)
                    : gifSession!.StoredFrameCount * (long)width * height;
                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateProgress(afterEncodeMs, frameIndex, droppedFrames, approxBytes),
                    outerToken).ConfigureAwait(false);
            }

            if (control.IsStopRequested || control.IsCancelRequested || afterEncodeMs >= maxDurationMs)
            {
                break;
            }

            long nextTickMs = (long)Math.Round((frameIndex * 1000.0) / fps);
            long waitMs = nextTickMs - afterEncodeMs;
            if (waitMs > 0)
            {
                await DelayIgnoringCancellationAsync(TimeSpan.FromMilliseconds(waitMs), control.LoopWakeToken)
                    .ConfigureAwait(false);
            }
            else if (waitMs < -(long)(2000.0 / fps))
            {
                droppedFrames++;
            }
        }

        long finalElapsedMs = Math.Max(0L, _deps.GetMonotonicMilliseconds() - recordStartMs);
        return new CaptureLoopMetrics(finalElapsedMs, frameIndex, droppedFrames);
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

    private readonly record struct CaptureLoopMetrics(long ElapsedMs, long CapturedFrames, long DroppedFrames);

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
