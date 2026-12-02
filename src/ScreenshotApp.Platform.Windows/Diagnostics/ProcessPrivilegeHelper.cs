using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Diagnostics;

/// <summary>
/// 当前进程 UAC 提权状态查询、按需以管理员身份重启（runas）与安全降权切回普通权限辅助。
/// 保持 app.manifest 默认 asInvoker 不强弹 UAC；仅在用户主动选择提权以兼容高完整性前台窗口热键（UIPI）时按需触发 runas，
/// 并支持通过桌面 Explorer 普通用户令牌（DuplicateTokenEx + CreateProcessWithTokenW）安全降权交接。
/// </summary>
public static unsafe partial class ProcessPrivilegeHelper
{
    public const string WaitForInstanceArgument = "--wait-for-instance";

    /// <summary>
    /// 通过原生 Win32 OpenProcessToken + GetTokenInformation(TokenElevation) 判断当前进程是否已处于管理员提权状态。
    /// </summary>
    public static bool IsCurrentProcessElevated()
    {
        nint tokenHandle = nint.Zero;
        try
        {
            if (!NativeMethods.OpenProcessToken(NativeMethods.GetCurrentProcess(), NativeMethods.TokenQuery, out tokenHandle) ||
                tokenHandle == nint.Zero)
            {
                return false;
            }

            return TryIsTokenElevated(tokenHandle, out bool isElevated) && isElevated;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tokenHandle != nint.Zero)
            {
                _ = NativeMethods.CloseHandle(tokenHandle);
            }
        }
    }

    internal static bool TryIsTokenElevated(nint tokenHandle, out bool isElevated)
    {
        isElevated = false;
        if (tokenHandle == nint.Zero)
        {
            return false;
        }

        uint tokenIsElevated = 0;
        bool ok = NativeMethods.GetTokenInformation(
            tokenHandle,
            NativeMethods.TokenElevationInfoClass,
            &tokenIsElevated,
            sizeof(uint),
            out _);

        if (!ok)
        {
            return false;
        }

        isElevated = tokenIsElevated != 0u;
        return true;
    }

    /// <summary>
    /// 校验当前宿主进程路径是否为可独立重启的 .exe（拒绝误把 dotnet.exe 当作自重启目标）。
    /// </summary>
    public static bool IsSupportedExecutableForRestart(string? executablePath, bool requireFileExists = true)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(executablePath.Trim());
        }
        catch
        {
            return false;
        }

        if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string fileName = Path.GetFileName(fullPath);
        if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !requireFileExists || File.Exists(fullPath);
    }

    /// <summary>
    /// 构造提权重启后的命令行参数：保留原有 CLI 参数并附加 --wait-for-instance 以等待旧实例平滑交接单实例锁与热键。
    /// </summary>
    public static string BuildElevatedRestartArguments(IEnumerable<string>? currentArgs)
    {
        List<string> args = [];
        bool hasWaitArg = false;

        if (currentArgs is not null)
        {
            foreach (string rawArg in currentArgs)
            {
                if (string.IsNullOrWhiteSpace(rawArg))
                {
                    continue;
                }

                string trimmed = rawArg.Trim();
                if (string.Equals(trimmed, WaitForInstanceArgument, StringComparison.OrdinalIgnoreCase))
                {
                    hasWaitArg = true;
                }

                args.Add(QuoteArgumentIfNeeded(trimmed));
            }
        }

        if (!hasWaitArg)
        {
            args.Add(WaitForInstanceArgument);
        }

        return string.Join(' ', args);
    }

    /// <summary>
    /// 构造 CreateProcessWithTokenW 使用的完整命令行（包含 argv[0] 可执行文件路径与去重后的 --wait-for-instance）。
    /// </summary>
    public static string BuildRestartCommandLine(string executablePath, IEnumerable<string>? currentArgs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        string fullPath = Path.GetFullPath(executablePath.Trim());
        string quotedExecutable = QuoteArgumentIfNeeded(fullPath);
        string arguments = BuildElevatedRestartArguments(currentArgs);
        return string.IsNullOrEmpty(arguments)
            ? quotedExecutable
            : $"{quotedExecutable} {arguments}";
    }

    public static bool HasWaitForInstanceArgument(IEnumerable<string>? args)
    {
        if (args is null)
        {
            return false;
        }

        foreach (string arg in args)
        {
            if (string.Equals(arg?.Trim(), WaitForInstanceArgument, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 通过 ShellExecute runas 按需拉起管理员权限新实例。
    /// 用户取消 UAC 弹窗时返回 userCancelled=true 且不影响当前实例继续常驻运行。
    /// </summary>
    public static bool TryRestartElevated(
        string? executablePath,
        IEnumerable<string>? forwardArgs,
        out bool userCancelled,
        out string? errorMessage)
    {
        userCancelled = false;
        errorMessage = null;

        if (!IsSupportedExecutableForRestart(executablePath, requireFileExists: true))
        {
            errorMessage = "当前运行宿主不是独立可执行文件，请直接右键发布版 .exe 选择“以管理员身份运行”。";
            return false;
        }

        string fullPath = Path.GetFullPath(executablePath!.Trim());
        string arguments = BuildElevatedRestartArguments(forwardArgs);

        ProcessStartInfo startInfo = new()
        {
            FileName = fullPath,
            Arguments = arguments,
            WorkingDirectory = Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory,
            UseShellExecute = true,
            Verb = "runas"
        };

        try
        {
            Process? launched = Process.Start(startInfo);
            if (launched is null)
            {
                errorMessage = "未能启动管理员权限新实例。";
                return false;
            }

            launched.Dispose();
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == NativeMethods.ErrorCancelled)
        {
            userCancelled = true;
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static string QuoteArgumentIfNeeded(string arg)
    {
        if (arg.Length == 0)
        {
            return "\"\"";
        }

        if (arg.IndexOfAny([' ', '\t', '"']) < 0)
        {
            return arg;
        }

        // 严格遵守 Windows CommandLineToArgvW 转义规则：
        // - 引号前紧邻的 n 个 '\' 需翻倍为 2n 个再加 '\"'；
        // - 字符串末尾的 n 个 '\' 需翻倍为 2n 个，避免闭合引号被解析为字面 '"' 吞掉后续参数。
        StringBuilder sb = new(arg.Length + 8);
        sb.Append('"');
        int pendingBackslashes = 0;

        foreach (char ch in arg)
        {
            if (ch == '\\')
            {
                pendingBackslashes++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', (pendingBackslashes * 2) + 1);
                sb.Append('"');
                pendingBackslashes = 0;
            }
            else
            {
                if (pendingBackslashes > 0)
                {
                    sb.Append('\\', pendingBackslashes);
                    pendingBackslashes = 0;
                }

                sb.Append(ch);
            }
        }

        if (pendingBackslashes > 0)
        {
            sb.Append('\\', pendingBackslashes * 2);
        }

        sb.Append('"');
        return sb.ToString();
    }
}
