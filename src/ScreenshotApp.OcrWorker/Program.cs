using System.IO.Pipes;
using ScreenshotApp.Platform.Windows.Ocr;

namespace ScreenshotApp.OcrWorker;

internal static class Program
{
    private const int ConnectTimeoutMilliseconds = 10_000;
    private const int InitialFrameTimeoutFloorMilliseconds = 5_000;

    public static async Task<int> Main(string[] args)
    {
        if (!WorkerCliOptions.TryParse(args, out WorkerCliOptions? options, out string? error) || options is null)
        {
            Console.Error.WriteLine(error ?? "Invalid arguments.");
            return 2;
        }

        if (options.IsOnnxMode)
        {
            OnnxOcrEngineHost.RegisterNativeResolver(options.EffectiveRuntimeDirectory!);
        }

        try
        {
            using NamedPipeClientStream pipe = new(
                serverName: ".",
                pipeName: options.PipeName,
                direction: PipeDirection.InOut,
                options: PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            await pipe.ConnectAsync(ConnectTimeoutMilliseconds).ConfigureAwait(false);

            using OnnxOcrEngineHost? onnxHost = options.IsOnnxMode
                ? new OnnxOcrEngineHost(options)
                : null;

            await RunMessageLoopAsync(pipe, options, onnxHost).ConfigureAwait(false);
            return 0;
        }
        catch (TimeoutException)
        {
            return 3;
        }
        catch (IOException)
        {
            // Pipe broken or closed by parent process: exit cleanly so kernel reclaims all native memory.
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"OcrWorker fatal error: {ex.Message}");
            return 1;
        }
    }

    private static async Task RunMessageLoopAsync(
        NamedPipeClientStream pipe,
        WorkerCliOptions options,
        OnnxOcrEngineHost? onnxHost)
    {
        bool hasProcessedFirstFrame = false;

        while (pipe.IsConnected)
        {
            TimeSpan readTimeout = hasProcessedFirstFrame
                ? options.IdleTimeout
                : TimeSpan.FromMilliseconds(Math.Max(
                    options.IdleTimeout.TotalMilliseconds,
                    InitialFrameTimeoutFloorMilliseconds));

            OcrWorkerFrame? maybeFrame;
            using (CancellationTokenSource idleCts = new(readTimeout))
            {
                try
                {
                    maybeFrame = await OcrWorkerProtocol
                        .TryReadFrameAsync(pipe, cancellationToken: idleCts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Idle watchdog expired: exit cleanly to release 100% of ONNX private memory.
                    return;
                }
                catch (EndOfStreamException)
                {
                    return;
                }
                catch (IOException)
                {
                    return;
                }
            }

            if (maybeFrame is null)
            {
                return;
            }

            OcrWorkerFrame frame = maybeFrame.Value;
            switch (frame.Type)
            {
                case OcrWorkerMessageType.Ping:
                    OcrWorkerPongDto pong = new(
                        OcrWorkerProtocol.ProtocolVersion,
                        Environment.ProcessId,
                        onnxHost?.IsInitialized ?? false,
                        options.Mode);
                    await OcrWorkerProtocol.WriteFrameAsync(
                        pipe,
                        OcrWorkerMessageType.Pong,
                        OcrWorkerProtocol.SerializeJson(pong)).ConfigureAwait(false);
                    break;

                case OcrWorkerMessageType.Shutdown:
                    await OcrWorkerProtocol.WriteFrameAsync(
                        pipe,
                        OcrWorkerMessageType.ShutdownAck,
                        ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
                    return;

                case OcrWorkerMessageType.RecognizeRequest:
                    await HandleRecognizeRequestAsync(pipe, frame.Payload, options, onnxHost).ConfigureAwait(false);
                    break;

                default:
                    await WriteErrorSafeAsync(pipe, $"Unsupported request frame type: {frame.Type}.").ConfigureAwait(false);
                    break;
            }

            hasProcessedFirstFrame = true;
        }
    }

    private static async Task HandleRecognizeRequestAsync(
        Stream pipe,
        byte[] payload,
        WorkerCliOptions options,
        OnnxOcrEngineHost? onnxHost)
    {
        try
        {
            OcrWorkerImageFrame image = OcrWorkerProtocol.DecodeRecognizeRequest(payload);
            OcrWorkerResponseDto response;

            if (options.IsOnnxMode)
            {
                response = onnxHost!.Recognize(image, CancellationToken.None);
            }
            else if (options.Mode.Equals(WorkerCliOptions.TestCrashMode, StringComparison.OrdinalIgnoreCase))
            {
                Environment.Exit(42);
                return;
            }
            else
            {
                if (options.TestDelayMilliseconds > 0)
                {
                    await Task.Delay(options.TestDelayMilliseconds).ConfigureAwait(false);
                }

                response = BuildTestEchoResponse(image);
            }

            await OcrWorkerProtocol.WriteFrameAsync(
                pipe,
                OcrWorkerMessageType.RecognizeResponse,
                OcrWorkerProtocol.SerializeJson(response)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not IOException)
        {
            await WriteErrorSafeAsync(pipe, ex.Message).ConfigureAwait(false);
        }
    }

    private static OcrWorkerResponseDto BuildTestEchoResponse(OcrWorkerImageFrame image)
    {
        int boxWidth = Math.Max(1, Math.Min(image.Width, 64));
        int boxHeight = Math.Max(1, Math.Min(image.Height, 20));
        OcrWorkerRectDto rect = new(0, 0, boxWidth, boxHeight);
        string text = $"echo:{image.Width}x{image.Height}";

        OcrWorkerWordDto word = new(text, rect);
        OcrWorkerLineDto line = new(text, [word], rect);
        return new OcrWorkerResponseDto("Success", "zh-Hans", [line]);
    }

    private static async Task WriteErrorSafeAsync(Stream pipe, string message)
    {
        try
        {
            byte[] errorPayload = OcrWorkerProtocol.SerializeJson(new OcrWorkerErrorDto(message));
            await OcrWorkerProtocol.WriteFrameAsync(pipe, OcrWorkerMessageType.Error, errorPayload).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Ignore write errors when the parent already disconnected.
        }
    }
}
