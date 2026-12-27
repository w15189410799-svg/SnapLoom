using ScreenshotApp.Core.Recording.Audio;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording.Audio;

namespace ScreenshotApp.App.Windows.Recording;

public sealed partial class RecorderWorkerHost
{
    private delegate void Pcm16SampleWriter(ReadOnlySpan<byte> pcm16Bytes, AudioSampleTiming timing);

    /// <summary>
    /// 共享单路系统内录采集泵（服务双流 MP4 与独立 M4A/WAV 纯内录）：
    /// - 严格执行方案 B（QPC 单调时钟静音补帧 + 累计采样帧精确 HNS 递推）；
    /// - 复用预分配缓冲实现稳态 0 堆分配；
    /// - 支持任意混音格式流式重采样、热插拔静音兜底与退避自动重连（最多 3 次）、20Hz 电平窗口聚合与尾部静音对齐。
    /// </summary>
    private sealed class SystemAudioCapturePump
    {
        private const int SilenceChunkFrames = 4_800; // 100ms @ 48kHz
        private const int MaxPacketsPerTick = 64;

        private static readonly byte[] SharedSilenceBytes =
            new byte[SilenceChunkFrames * AudioEncodingSpec.StandardBytesPerFrame];

        private readonly RecorderWorkerDependencies _deps;
        private readonly ISystemAudioCaptureSource _audioSource;
        private readonly Pcm16SampleWriter _writePcm16;
        private readonly Func<AudioLevelSample, long, string?, CancellationToken, Task>? _emitAudioLevelAsync;
        private readonly Func<string, long, CancellationToken, Task>? _emitNoticeAsync;
        private readonly Func<long, long, CancellationToken, Task>? _emitProgressAsync;

        private readonly record struct BatchSlice(int ByteOffset, long FrameCount, bool IsSilent);

        private readonly SystemAudioTimelineClock _timelineClock = new();
        private readonly StreamingStereoResampler _resampler;
        private readonly BatchSlice[] _batchSlices = new BatchSlice[MaxPacketsPerTick];

        private byte[] _rawBuffer;
        private byte[] _pcm16Buffer;
        private long _recordStartHns;
        private bool _deviceInvalidated;
        private int _reconnectAttempts;
        private long _nextReconnectHns;
        private double _levelWindowSumSquares;
        private long _levelWindowFrames;
        private float _levelWindowPeak;
        private string? _pendingNotice;

        public SystemAudioCapturePump(
            RecorderWorkerDependencies deps,
            ISystemAudioCaptureSource audioSource,
            Pcm16SampleWriter writePcm16,
            Func<AudioLevelSample, long, string?, CancellationToken, Task>? emitAudioLevelAsync = null,
            Func<string, long, CancellationToken, Task>? emitNoticeAsync = null,
            Func<long, long, CancellationToken, Task>? emitProgressAsync = null)
        {
            _deps = deps;
            _audioSource = audioSource;
            _writePcm16 = writePcm16;
            _emitAudioLevelAsync = emitAudioLevelAsync;
            _emitNoticeAsync = emitNoticeAsync;
            _emitProgressAsync = emitProgressAsync;

            AudioPcmFormat initialFormat = audioSource.Format;
            _resampler = new StreamingStereoResampler(initialFormat);
            _rawBuffer = CreateInitialRawBuffer(initialFormat);
            _pcm16Buffer = CreateInitialPcm16Buffer(_resampler, _rawBuffer.Length);
        }

        public long WrittenFrames => _timelineClock.WrittenFrames;

        public long WrittenDurationHns => _timelineClock.WrittenDurationHns;

        public void StartSynchronized(long recordStartHns)
        {
            _recordStartHns = recordStartHns;
            _timelineClock.Reset();
            ResetLevelWindow();
            _deviceInvalidated = false;
            _reconnectAttempts = 0;
            _pendingNotice = null;

            _audioSource.StartAndDrainPreRoll();
            if (_audioSource.IsDeviceInvalidated)
            {
                EnterDeviceInvalidatedState();
                return;
            }

            AudioPcmFormat currentFormat = _audioSource.Format;
            EnsureBuffersAndResetResampler(currentFormat);
        }

        public async Task RunLoopAsync(
            long maxDurationHns,
            CancellationToken stopToken,
            CancellationToken cancelToken,
            CancellationToken outerToken)
        {
            using CancellationTokenSource wakeCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken, cancelToken);
            long pollIntervalHns = Math.Max(10_000L, _deps.AudioPollInterval.Ticks);
            long levelIntervalHns = Math.Max(50_000L, _deps.AudioLevelReportInterval.Ticks);
            long progressIntervalHns = Math.Max(500_000L, _deps.ProgressReportInterval.Ticks);
            long lastLevelReportHns = -levelIntervalHns;
            long lastProgressReportHns = -progressIntervalHns;
            bool emittedInitialProgress = false;

            while (!cancelToken.IsCancellationRequested && !stopToken.IsCancellationRequested)
            {
                long rawElapsedHns = Math.Max(0L, _deps.ReadMonotonicHns() - _recordStartHns);
                long elapsedHns = maxDurationHns > 0 ? Math.Min(rawElapsedHns, maxDurationHns) : rawElapsedHns;
                long elapsedMs = elapsedHns / 10_000L;

                if (_deviceInvalidated)
                {
                    FillIdleSilence(elapsedHns, cancelToken);
                    await TryReconnectIfDueAsync(elapsedMs, outerToken).ConfigureAwait(false);
                }
                else
                {
                    bool readAnyPacket = DrainAvailablePackets(elapsedHns, cancelToken);
                    if (!readAnyPacket || _deviceInvalidated)
                    {
                        FillIdleSilence(elapsedHns, cancelToken);
                    }
                }

                await FlushPendingNoticeIfNeededAsync(elapsedMs, outerToken).ConfigureAwait(false);

                if (_emitAudioLevelAsync is not null && elapsedHns - lastLevelReportHns >= levelIntervalHns)
                {
                    AudioLevelSample sample = ConsumeLevelWindow();
                    string? notice = _pendingNotice;
                    _pendingNotice = null;
                    lastLevelReportHns = elapsedHns;
                    await _emitAudioLevelAsync(sample, elapsedMs, notice, outerToken).ConfigureAwait(false);
                }

                if (_emitProgressAsync is not null
                    && (!emittedInitialProgress || elapsedHns - lastProgressReportHns >= progressIntervalHns))
                {
                    emittedInitialProgress = true;
                    lastProgressReportHns = elapsedHns;
                    await _emitProgressAsync(elapsedMs, _timelineClock.WrittenFrames, outerToken).ConfigureAwait(false);
                }

                if (maxDurationHns > 0 && rawElapsedHns >= maxDurationHns)
                {
                    break;
                }

                if (stopToken.IsCancellationRequested || cancelToken.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    await _deps.DelayAsync(TimeSpan.FromTicks(pollIntervalHns), wakeCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        public void WriteTrailingSilence(long targetTotalDurationHns, CancellationToken cancelToken)
        {
            if (cancelToken.IsCancellationRequested)
            {
                return;
            }

            long trailingFrames = _timelineClock.ComputeTrailingSilenceFrames(targetTotalDurationHns);
            if (trailingFrames > 0)
            {
                WriteSilenceFrames(trailingFrames, cancelToken);
            }
        }

        public void EnsureMinimumAudioFrameWritten(CancellationToken cancelToken)
        {
            if (cancelToken.IsCancellationRequested || _timelineClock.WrittenFrames > 0)
            {
                return;
            }

            WriteSilenceFrames(SystemAudioTimelineClock.IdleSilenceFillThresholdFrames, cancelToken);
        }

        private bool DrainAvailablePackets(long elapsedHns, CancellationToken cancelToken)
        {
            bool readAny = false;
            int batchSliceCount = 0;
            int batchAudioBytes = 0;
            long batchTotalFrames = 0;

            for (int i = 0; i < MaxPacketsPerTick && !cancelToken.IsCancellationRequested; i++)
            {
                bool hasPacket = _audioSource.TryReadPacket(
                    _rawBuffer,
                    out int bytesRead,
                    out int framesRead,
                    out bool isSilent,
                    out bool deviceInvalidated);

                if (deviceInvalidated)
                {
                    EnterDeviceInvalidatedState();
                    break;
                }

                if (!hasPacket)
                {
                    break;
                }

                readAny = true;
                if (framesRead <= 0)
                {
                    continue;
                }

                if (isSilent)
                {
                    int inputRate = Math.Max(1, _resampler.InputFormat.SampleRate);
                    long silentFrames48k = inputRate == AudioEncodingSpec.StandardSampleRate
                        ? framesRead
                        : Math.Max(1L, (long)Math.Round(framesRead * (double)AudioEncodingSpec.StandardSampleRate / inputRate));
                    _batchSlices[batchSliceCount++] = new BatchSlice(0, silentFrames48k, IsSilent: true);
                    batchTotalFrames += silentFrames48k;
                    continue;
                }

                if (bytesRead <= 0)
                {
                    continue;
                }

                int requiredOutBytes = _resampler.GetMaxOutputBytes(bytesRead);
                EnsurePcm16BatchCapacity(batchAudioBytes + requiredOutBytes);

                int outBytes = _resampler.Resample(_rawBuffer.AsSpan(0, bytesRead), _pcm16Buffer.AsSpan(batchAudioBytes));
                int outFrames = outBytes / AudioEncodingSpec.StandardBytesPerFrame;
                if (outFrames <= 0)
                {
                    continue;
                }

                _batchSlices[batchSliceCount++] = new BatchSlice(batchAudioBytes, outFrames, IsSilent: false);
                batchAudioBytes += outFrames * AudioEncodingSpec.StandardBytesPerFrame;
                batchTotalFrames += outFrames;
            }

            if (batchTotalFrames <= 0 || cancelToken.IsCancellationRequested)
            {
                return readAny;
            }

            // 先排空并汇总本轮全部积压包总帧数，再仅执行一次空洞防抖判定，杜绝调度抖动在连续音频中误插静音。
            long resumeGapFrames = _timelineClock.ComputeResumeGapSilenceFrames(elapsedHns, batchTotalFrames);
            if (resumeGapFrames > 0)
            {
                WriteSilenceFrames(resumeGapFrames, cancelToken);
            }

            for (int i = 0; i < batchSliceCount && !cancelToken.IsCancellationRequested; i++)
            {
                BatchSlice slice = _batchSlices[i];
                if (slice.IsSilent)
                {
                    WriteSilenceFrames(slice.FrameCount, cancelToken);
                    continue;
                }

                int sliceFrames = (int)slice.FrameCount;
                ReadOnlySpan<byte> pcmSlice = _pcm16Buffer.AsSpan(
                    slice.ByteOffset,
                    sliceFrames * AudioEncodingSpec.StandardBytesPerFrame);
                AudioSampleTiming timing = _timelineClock.Advance(sliceFrames);
                _writePcm16(pcmSlice, timing);
                AccumulateLevel(pcmSlice, sliceFrames);
            }

            return readAny;
        }

        private void EnsurePcm16BatchCapacity(int requiredBytes)
        {
            if (requiredBytes <= _pcm16Buffer.Length)
            {
                return;
            }

            int nextSize = Math.Max(requiredBytes, _pcm16Buffer.Length * 2);
            Array.Resize(ref _pcm16Buffer, nextSize);
        }

        private void FillIdleSilence(long elapsedHns, CancellationToken cancelToken)
        {
            long idleFrames = _timelineClock.ComputeIdleSilenceFrames(elapsedHns);
            if (idleFrames > 0)
            {
                WriteSilenceFrames(idleFrames, cancelToken);
            }
        }

        private void WriteSilenceFrames(long totalFrames, CancellationToken cancelToken)
        {
            long remaining = totalFrames;
            while (remaining > 0 && !cancelToken.IsCancellationRequested)
            {
                int chunkFrames = (int)Math.Min(remaining, SilenceChunkFrames);
                int chunkBytes = chunkFrames * AudioEncodingSpec.StandardBytesPerFrame;
                AudioSampleTiming timing = _timelineClock.Advance(chunkFrames);
                _writePcm16(SharedSilenceBytes.AsSpan(0, chunkBytes), timing);
                _levelWindowFrames += chunkFrames;
                remaining -= chunkFrames;
            }
        }

        private void EnterDeviceInvalidatedState()
        {
            _deviceInvalidated = true;
            _reconnectAttempts = 0;
            _nextReconnectHns = _deps.ReadMonotonicHns() + Math.Max(0L, _deps.AudioReconnectBackoff.Ticks);
            _pendingNotice = "系统音频设备已断开或变更，已切换静音保底并尝试自动重连…";
        }

        private async Task TryReconnectIfDueAsync(long elapsedMs, CancellationToken outerToken)
        {
            int maxAttempts = Math.Max(0, _deps.MaxAudioReconnectAttempts);
            if (_reconnectAttempts >= maxAttempts)
            {
                return;
            }

            long nowHns = _deps.ReadMonotonicHns();
            if (nowHns < _nextReconnectHns)
            {
                return;
            }

            _reconnectAttempts++;
            if (_audioSource.TryReconnectDefaultRenderDevice() && _audioSource.Format.IsValid)
            {
                _deviceInvalidated = false;
                _reconnectAttempts = 0;
                EnsureBuffersAndResetResampler(_audioSource.Format);
                _pendingNotice = "系统音频设备已恢复，已继续录制系统声音。";
                await FlushPendingNoticeIfNeededAsync(elapsedMs, outerToken).ConfigureAwait(false);
                return;
            }

            _nextReconnectHns = _deps.ReadMonotonicHns() + Math.Max(0L, _deps.AudioReconnectBackoff.Ticks);
            if (_reconnectAttempts >= maxAttempts)
            {
                _pendingNotice = "系统音频设备重连失败，后续片段将保持静音录制。";
                await FlushPendingNoticeIfNeededAsync(elapsedMs, outerToken).ConfigureAwait(false);
            }
        }

        private async Task FlushPendingNoticeIfNeededAsync(long elapsedMs, CancellationToken outerToken)
        {
            if (string.IsNullOrWhiteSpace(_pendingNotice) || _emitNoticeAsync is null)
            {
                return;
            }

            string notice = _pendingNotice;
            _pendingNotice = null;
            await _emitNoticeAsync(notice, elapsedMs, outerToken).ConfigureAwait(false);
        }

        private void EnsureBuffersAndResetResampler(AudioPcmFormat format)
        {
            _resampler.Reset(format);
            int minRawBytes = Math.Max(65_536, format.SampleRate * Math.Max(1, format.BytesPerFrame));
            if (_rawBuffer.Length < minRawBytes)
            {
                _rawBuffer = new byte[minRawBytes];
            }

            int minOutBytes = Math.Max(
                AudioEncodingSpec.StandardBytesPerSecond,
                _resampler.GetMaxOutputBytes(_rawBuffer.Length));
            if (_pcm16Buffer.Length < minOutBytes)
            {
                _pcm16Buffer = new byte[minOutBytes];
            }
        }

        private void AccumulateLevel(ReadOnlySpan<byte> pcm16Bytes, int frameCount)
        {
            AudioLevelSample block = AudioLevelMeter.ComputeStereoPcm16Level(pcm16Bytes);
            _levelWindowSumSquares += (double)block.Rms * block.Rms * frameCount;
            _levelWindowFrames += frameCount;
            if (block.Peak > _levelWindowPeak)
            {
                _levelWindowPeak = block.Peak;
            }
        }

        private AudioLevelSample ConsumeLevelWindow()
        {
            float rms = _levelWindowFrames > 0
                ? Math.Clamp((float)Math.Sqrt(_levelWindowSumSquares / _levelWindowFrames), 0f, 1f)
                : 0f;
            float peak = Math.Clamp(_levelWindowPeak, 0f, 1f);
            ResetLevelWindow();
            return new AudioLevelSample(rms, peak);
        }

        private void ResetLevelWindow()
        {
            _levelWindowSumSquares = 0.0;
            _levelWindowFrames = 0;
            _levelWindowPeak = 0f;
        }

        private static byte[] CreateInitialRawBuffer(AudioPcmFormat format)
        {
            int bytes = Math.Max(65_536, format.SampleRate * Math.Max(1, format.BytesPerFrame));
            return new byte[bytes];
        }

        private static byte[] CreateInitialPcm16Buffer(StreamingStereoResampler resampler, int rawBufferBytes)
        {
            int bytes = Math.Max(
                AudioEncodingSpec.StandardBytesPerSecond,
                resampler.GetMaxOutputBytes(rawBufferBytes));
            return new byte[bytes];
        }
    }
}
