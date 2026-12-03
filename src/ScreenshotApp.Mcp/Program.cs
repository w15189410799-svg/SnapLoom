using System.Text;
using ScreenshotApp.Platform.Abstractions.Mcp;

namespace ScreenshotApp.Mcp;

internal static class Program
{
    public static async Task<int> Main()
    {
        UTF8Encoding utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
        using StreamReader stdin = new(
            Console.OpenStandardInput(),
            utf8NoBom,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096,
            leaveOpen: true);
        using StreamWriter stdout = new(
            Console.OpenStandardOutput(),
            utf8NoBom,
            bufferSize: 4096,
            leaveOpen: true)
        {
            NewLine = "\n",
            AutoFlush = false
        };
        using StreamWriter stderr = new(
            Console.OpenStandardError(),
            utf8NoBom,
            bufferSize: 2048,
            leaveOpen: true)
        {
            NewLine = "\n",
            AutoFlush = true
        };

        using CancellationTokenSource shutdownCts = new();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            try
            {
                shutdownCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already exiting.
            }
        };

        try
        {
            string userSid = WindowsCurrentUserSid.ResolveCurrentUserSid();
            string pipeName = McpPipeNaming.ComputePipeNameForSid(userSid);
            NamedPipeMcpIpcClient ipcClient = new(pipeName);
            McpJsonRpcDispatcher dispatcher = new(ipcClient, message => stderr.WriteLine(message));
            using McpStdioHost host = new(dispatcher, stdin, stdout, stderr);
            await host.RunAsync(shutdownCts.Token).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync($"[SnapLoom.Mcp] Fatal startup error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
    }
}
