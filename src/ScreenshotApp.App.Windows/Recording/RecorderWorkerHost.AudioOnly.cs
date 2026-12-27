using System.IO;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Core.Recording.Audio;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;
using ScreenshotApp.Platform.Windows.Recording.Audio;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class RecorderWorkerHost
{
    /// <summary>
    /// 独立无 WGC 纯系统内录管线（M4A / WAV）：
    /// - 全程 0 次调用 CreateFrameSource，彻底不触碰 WGC / D3D11 / DXGI；
    /// - WAV 完全跳过 MediaFoundation 探测，Windows N/KN 缺媒体功能包也可无损录制；
    /// - M4A 探测 MFP / AAC 后经 MfAacM4aEncoder + Mp4FastStartRelocator 原子落盘；
    /// - 稳态 20Hz 0-GC 电平推送与热插拔静音保底自动重连。
    /// </summary>
    private async Task ExecuteAudioOnlySessionAsync(
        RecordingStartRequest request,
        string fullOutputPath,
        TextReader input,
        TextWriter output,
        CancellationToken outerToken)
    {
        bool isM4a = request.Format == RecordingFormat.M4a;
        if (isM4a)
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

            if (!probe.IsAacAvailable)
            {
                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateError(
                        RecordingErrorCode.EncoderInitFailed,
                        "当前系统未检测到可用的 Media Foundation AAC 音频编码器，建议改用 WAV 格式。"),
                    outerToken).ConfigureAwait(false);
                return;
            }
        }

        string? outputDirectory = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        ISystemAudioCaptureSource? audioSource = null;
        IAudioFileEncoder? m4aEncoder = null;
        WavStreamWriter? wavWriter = null;
        string? tempOutputPath = null;
        bool completedSuccessfully = false;

        using SessionControlState control = new(outerToken);
        Task? controlListenerTask = null;

        try
        {
            try
            {
                audioSource = _deps.CreateAudioCaptureSource();
            }
            catch (Exception ex)
            {
                string message = string.IsNullOrWhiteSpace(ex.Message)
                    ? "未检测到可用的系统默认音频播放设备，无法启动纯系统内录。"
                    : ex.Message;
                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateError(RecordingErrorCode.AudioDeviceUnavailable, message),
                    outerToken).ConfigureAwait(false);
                return;
            }

            if (isM4a)
            {
                int bitrate = AudioEncodingSpec.NormalizeAacBitrateBytesPerSecond(request.AudioBitrateBytesPerSecond);
                tempOutputPath = $"{fullOutputPath}.{Guid.NewGuid():N}.tmp.m4a";
                m4aEncoder = _deps.CreateM4aEncoder(tempOutputPath, bitrate);
            }
            else
            {
                tempOutputPath = $"{fullOutputPath}.{Guid.NewGuid():N}.tmp.wav";
                wavWriter = new WavStreamWriter(tempOutputPath);
            }

            Pcm16SampleWriter writeSample = isM4a
                ? (pcm, timing) => m4aEncoder!.WritePcm16(pcm, timing.SampleTimeHns, timing.DurationHns)
                : (pcm, _) => wavWriter!.WritePcm16(pcm);

            SystemAudioCapturePump pump = new(
                _deps,
                audioSource,
                writeSample,
                emitAudioLevelAsync: (level, elapsedMs, notice, token) =>
                    EmitEventAsync(
                        output,
                        RecordingWorkerEvent.CreateAudioLevel(elapsedMs, level.Rms, level.Peak, notice),
                        token),
                emitNoticeAsync: null,
                emitProgressAsync: (elapsedMs, writtenFrames, token) =>
                {
                    long approxBytes = isM4a
                        ? TryGetFileLength(tempOutputPath!)
                        : WavStreamWriter.HeaderSizeBytes + wavWriter!.DataBytesWritten;
                    return EmitEventAsync(
                        output,
                        RecordingWorkerEvent.CreateProgress(elapsedMs, writtenFrames, droppedFrames: 0, approxBytes),
                        token);
                });

            await EmitEventAsync(
                output,
                RecordingWorkerEvent.CreateReady(usedHardwareEncoder: false, hasAudioTrack: true),
                outerToken).ConfigureAwait(false);

            controlListenerTask = Task.Run(
                () => ListenForControlCommandsAsync(input, control),
                CancellationToken.None);

            long recordStartHns = _deps.ReadMonotonicHns();
            long maxDurationHns = checked((long)request.MaxDurationSeconds * SystemAudioTimelineClock.HnsPerSecond);
            pump.StartSynchronized(recordStartHns);

            await pump.RunLoopAsync(
                maxDurationHns,
                control.StopToken,
                control.CancelToken,
                outerToken).ConfigureAwait(false);

            // 先释放音频采集设备，归零 WASAPI COM 引用
            audioSource.Dispose();
            audioSource = null;

            long finalElapsedHns = Math.Min(maxDurationHns, Math.Max(0L, _deps.ReadMonotonicHns() - recordStartHns));
            long finalElapsedMs = finalElapsedHns / 10_000L;

            if (control.IsCancelRequested)
            {
                m4aEncoder?.Dispose();
                m4aEncoder = null;
                wavWriter?.Dispose();
                wavWriter = null;
                TryDeleteFileQuietly(tempOutputPath);
                tempOutputPath = null;

                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateCancelled(finalElapsedMs, pump.WrittenFrames),
                    outerToken).ConfigureAwait(false);
                return;
            }

            pump.WriteTrailingSilence(finalElapsedHns, control.CancelToken);
            pump.EnsureMinimumAudioFrameWritten(control.CancelToken);

            if (isM4a)
            {
                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(50), outerToken)
                    .ConfigureAwait(false);
                m4aEncoder!.FinalizeAudio();
                m4aEncoder.Dispose();
                m4aEncoder = null;

                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(85), outerToken)
                    .ConfigureAwait(false);
                _ = Mp4FastStartRelocator.Relocate(tempOutputPath!, control.CancelToken);

                File.Move(tempOutputPath!, fullOutputPath, overwrite: true);
                tempOutputPath = null;

                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(100), outerToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(50), outerToken)
                    .ConfigureAwait(false);
                wavWriter!.Complete();
                wavWriter.Dispose();
                wavWriter = null;

                File.Move(tempOutputPath!, fullOutputPath, overwrite: true);
                tempOutputPath = null;

                await EmitEventAsync(output, RecordingWorkerEvent.CreateEncodingProgress(100), outerToken)
                    .ConfigureAwait(false);
            }

            completedSuccessfully = true;
            long finalBytes = TryGetFileLength(fullOutputPath);
            await EmitEventAsync(
                output,
                RecordingWorkerEvent.CreateCompleted(
                    fullOutputPath,
                    finalElapsedMs,
                    pump.WrittenFrames,
                    droppedFrames: 0,
                    finalBytes,
                    usedHardwareEncoder: false,
                    hasAudioTrack: true),
                outerToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (control.IsCancelRequested && !outerToken.IsCancellationRequested)
        {
            audioSource?.Dispose();
            m4aEncoder?.Dispose();
            wavWriter?.Dispose();
            audioSource = null;
            m4aEncoder = null;
            wavWriter = null;
            TryDeleteFileQuietly(tempOutputPath);
            tempOutputPath = null;

            await TryEmitEventAsync(output, RecordingWorkerEvent.CreateCancelled()).ConfigureAwait(false);
        }
        finally
        {
            control.StopListening();
            audioSource?.Dispose();
            m4aEncoder?.Dispose();
            wavWriter?.Dispose();

            if (!completedSuccessfully)
            {
                TryDeleteFileQuietly(tempOutputPath);
            }

            if (controlListenerTask is not null)
            {
                try
                {
                    await controlListenerTask.WaitAsync(TimeSpan.FromMilliseconds(200), CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
    }
}
