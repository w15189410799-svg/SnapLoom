using System.IO;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Recording;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// --recorder-worker 无 WPF 录制子进程宿主：
/// 负责 NDJSON 控制协议解析、参数校验、CFR 恒定帧率节拍调度、MP4（BT.709 NV12 + MF H.264 + FastStart）
/// 与 GIF（流式两遍法 Wu+自适应 Bayer）管线编排以及取消/异常零残留清理。
/// </summary>
public sealed partial class RecorderWorkerHost : IDisposable
{
    private const int HResultDiskFull = unchecked((int)0x80070070);
    private const int HResultHandleDiskFull = unchecked((int)0x80070027);

    private readonly RecorderWorkerDependencies _deps;
    private readonly SemaphoreSlim _outputLock = new(1, 1);
    private int _disposed;

    public RecorderWorkerHost(RecorderWorkerDependencies? dependencies = null)
    {
        _deps = dependencies ?? new RecorderWorkerDependencies();
    }

    public static async Task<int> RunStdioAsync(
        TextReader input,
        TextWriter output,
        RecorderWorkerDependencies? dependencies = null,
        CancellationToken cancellationToken = default)
    {
        using RecorderWorkerHost host = new(dependencies);
        return await host.RunAsync(input, output, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _outputLock.Dispose();
    }

    public async Task<int> RunAsync(
        TextReader input,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        try
        {
            BoundedLineReadResult firstLine = await RecordingIpcJsonProtocol
                .ReadBoundedLineAsync(input, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (firstLine.ReachedEof)
            {
                return 0;
            }

            string? parseError = null;
            RecordingWorkerCommand? command = null;
            if (firstLine.ExceededLimit
                || !RecordingIpcJsonProtocol.TryDeserializeCommand(firstLine.Line, out command, out parseError))
            {
                string message = firstLine.ExceededLimit
                    ? "录制控制命令单行长度超过 64 KB 上限。"
                    : $"无法解析录制控制命令：{parseError}";
                await EmitEventAsync(output, RecordingWorkerEvent.CreateError(RecordingErrorCode.InvalidRequest, message), cancellationToken)
                    .ConfigureAwait(false);
                return 0;
            }

            if (command.Kind == RecordingCommandKind.Cancel)
            {
                await EmitEventAsync(output, RecordingWorkerEvent.CreateCancelled(), cancellationToken)
                    .ConfigureAwait(false);
                return 0;
            }

            if (command.Kind != RecordingCommandKind.Start || command.Start is null)
            {
                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateError(RecordingErrorCode.InvalidRequest, "首条录制控制命令必须为 Start 且包含有效请求参数。"),
                    cancellationToken).ConfigureAwait(false);
                return 0;
            }

            RecordingStartRequest request = command.Start;
            if (!TryValidateRequest(request, out string fullOutputPath, out string effectiveTempDirectory, out string? validationError))
            {
                await EmitEventAsync(
                    output,
                    RecordingWorkerEvent.CreateError(RecordingErrorCode.InvalidRequest, validationError!),
                    cancellationToken).ConfigureAwait(false);
                return 0;
            }

            await ExecuteRecordingSessionAsync(
                request,
                fullOutputPath,
                effectiveTempDirectory,
                input,
                output,
                cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            RecordingErrorCode code = MapExceptionToErrorCode(ex);
            await TryEmitEventAsync(output, RecordingWorkerEvent.CreateError(code, ex.Message)).ConfigureAwait(false);
            return 0;
        }
    }

    private static bool TryValidateRequest(
        RecordingStartRequest request,
        out string fullOutputPath,
        out string effectiveTempDirectory,
        out string? error)
    {
        fullOutputPath = string.Empty;
        effectiveTempDirectory = string.Empty;
        error = null;

        if (!Enum.IsDefined(request.Format))
        {
            error = $"不支持的录制格式：{request.Format}。";
            return false;
        }

        if (!request.Format.IsAudioOnly())
        {
            if (!request.Region.IsValid)
            {
                error = $"录制选区尺寸无效（{request.Region.Width}×{request.Region.Height}）。";
                return false;
            }

            if (request.Fps is < 1 or > 120)
            {
                error = $"录制帧率必须在 [1, 120] 范围内，实际为 {request.Fps}。";
                return false;
            }
        }

        if (request.MaxDurationSeconds <= 0)
        {
            error = $"最大录制时长必须大于 0 秒，实际为 {request.MaxDurationSeconds}。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.OutputFilePath) || !Path.IsPathFullyQualified(request.OutputFilePath))
        {
            error = "输出文件路径必须为有效的绝对路径。";
            return false;
        }

        try
        {
            fullOutputPath = Path.GetFullPath(request.OutputFilePath);
            string fileName = Path.GetFileName(fullOutputPath);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                error = "输出文件路径缺少文件名。";
                return false;
            }

            effectiveTempDirectory = string.IsNullOrWhiteSpace(request.TempDirectory)
                ? Path.Combine(Path.GetTempPath(), "SnapLoom", "rec-tmp")
                : Path.GetFullPath(request.TempDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"录制输出或临时目录路径无效：{ex.Message}";
            return false;
        }

        return true;
    }

    private async Task EmitEventAsync(TextWriter output, RecordingWorkerEvent workerEvent, CancellationToken cancellationToken)
    {
        await _outputLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RecordingIpcJsonProtocol.WriteEventLineAsync(output, workerEvent, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _outputLock.Release();
        }
    }

    private async Task TryEmitEventAsync(TextWriter output, RecordingWorkerEvent workerEvent)
    {
        try
        {
            await EmitEventAsync(output, workerEvent, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static RecordingErrorCode MapExceptionToErrorCode(Exception ex)
    {
        if (ex is RecordingOperationException recEx)
        {
            return recEx.ErrorCode;
        }

        if (ex is IOException ioEx && ioEx.HResult is HResultDiskFull or HResultHandleDiskFull)
        {
            return RecordingErrorCode.DiskFull;
        }

        if (ex is UnauthorizedAccessException)
        {
            return RecordingErrorCode.CaptureAccessDenied;
        }

        return RecordingErrorCode.Unknown;
    }

    private static void TryDeleteFileQuietly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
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
