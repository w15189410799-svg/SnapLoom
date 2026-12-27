using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Dpi;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// 自定义进程入口：
/// - 若包含 --recorder-worker 参数，在构造 WPF App、Dispatcher、单实例 Mutex 或任何 UI 类型前立即拦截，
///   在独立 MTA 线程运行无 WPF 录制子进程，共享主目录 WinRT DLL 并在退出前校验原生资源归零；
/// - 正常启动路径保持与 WPF 自动生成 Main 完全等价的 STA App.Run() 行为。
/// </summary>
public static class Program
{
    public const string RecorderWorkerArgument = "--recorder-worker";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [STAThread]
    public static int Main(string[] args)
    {
        if (IsRecorderWorkerInvocation(args))
        {
            return RunRecorderWorkerMode();
        }

        return RunGuiApplication();
    }

    internal static bool IsRecorderWorkerInvocation(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], RecorderWorkerArgument, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunGuiApplication()
    {
        App app = new();
        app.InitializeComponent();
        return app.Run();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunRecorderWorkerMode()
    {
        int exitCode = 0;
        Exception? unhandledException = null;

        Thread workerThread = new(() =>
        {
            try
            {
                _ = DpiAwarenessScope.TrySetProcessPerMonitorV2();

                using Stream stdinStream = Console.OpenStandardInput();
                using Stream stdoutStream = Console.OpenStandardOutput();
                using StreamReader reader = new(stdinStream, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
                using StreamWriter writer = new(stdoutStream, Utf8NoBom, bufferSize: 4096, leaveOpen: true);

                exitCode = RecorderWorkerHost.RunStdioAsync(reader, writer, cancellationToken: CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception ex)
            {
                unhandledException = ex;
                exitCode = 1;
            }
        })
        {
            Name = "SnapLoom.RecorderWorker.Mta",
            IsBackground = false
        };

        workerThread.SetApartmentState(ApartmentState.MTA);
        workerThread.Start();
        workerThread.Join();

        if (unhandledException is not null)
        {
            Console.Error.WriteLine($"[RecorderWorker] Unhandled fatal error: {unhandledException.Message}");
            return 1;
        }

        if (MediaResourceTracker.HasAnyLiveResources || GdiResourceTracker.LiveDIBs != 0)
        {
            MediaResourceSnapshot snapshot = MediaResourceTracker.CaptureSnapshot();
            Console.Error.WriteLine(
                $"[RecorderWorker] Native resource leak detected on exit: " +
                $"D3D11={snapshot.LiveD3D11Objects}, DXGI={snapshot.LiveDxgiObjects}, " +
                $"MF={snapshot.LiveMfObjects}, WGC={snapshot.LiveWgcSessions}, " +
                $"WASAPI={snapshot.LiveWasapiObjects}, LiveDIBs={GdiResourceTracker.LiveDIBs}.");
            return 2;
        }

        return exitCode;
    }
}
