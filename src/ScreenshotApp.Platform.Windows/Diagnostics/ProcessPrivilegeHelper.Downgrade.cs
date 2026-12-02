using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Diagnostics;

internal interface IProcessDowngradeBackend
{
    uint CurrentProcessId { get; }

    bool IsCurrentProcessElevated();

    void TryEnableImpersonatePrivilege();

    nint GetShellWindow();

    uint GetWindowProcessId(nint hWnd);

    nint OpenProcessForTokenQuery(uint processId, out int win32Error);

    bool OpenProcessTokenForDuplicate(nint processHandle, out nint tokenHandle, out int win32Error);

    bool TryIsTokenElevated(nint tokenHandle, out bool isElevated, out int win32Error);

    bool DuplicatePrimaryToken(nint existingToken, out nint primaryToken, out int win32Error);

    bool CreateProcessWithToken(
        nint primaryToken,
        string applicationPath,
        string commandLine,
        string workingDirectory,
        out nint processHandle,
        out nint threadHandle,
        out int win32Error);

    void CloseHandle(nint handle);
}

internal sealed unsafe class NativeProcessDowngradeBackend : IProcessDowngradeBackend
{
    private const uint PrimaryTokenDesiredAccess =
        NativeMethods.TokenAssignPrimary |
        NativeMethods.TokenDuplicate |
        NativeMethods.TokenQuery |
        NativeMethods.TokenAdjustDefault |
        NativeMethods.TokenAdjustSessionId;

    public static NativeProcessDowngradeBackend Instance { get; } = new();

    private NativeProcessDowngradeBackend()
    {
    }

    public uint CurrentProcessId => unchecked((uint)Environment.ProcessId);

    public bool IsCurrentProcessElevated() => ProcessPrivilegeHelper.IsCurrentProcessElevated();

    public void TryEnableImpersonatePrivilege()
    {
        nint currentToken = nint.Zero;
        try
        {
            if (!NativeMethods.OpenProcessToken(
                NativeMethods.GetCurrentProcess(),
                NativeMethods.TokenAdjustPrivileges | NativeMethods.TokenQuery,
                out currentToken) || currentToken == nint.Zero)
            {
                return;
            }

            if (!NativeMethods.LookupPrivilegeValueW(null, NativeMethods.SeImpersonatePrivilegeName, out Luid luid))
            {
                return;
            }

            TokenPrivileges privileges = new()
            {
                PrivilegeCount = 1u,
                Privileges = new LuidAndAttributes
                {
                    Luid = luid,
                    Attributes = NativeMethods.SePrivilegeEnabled
                }
            };

            _ = NativeMethods.AdjustTokenPrivileges(
                currentToken,
                disableAllPrivileges: false,
                in privileges,
                bufferLength: 0u,
                previousState: nint.Zero,
                returnLength: nint.Zero);
        }
        finally
        {
            if (currentToken != nint.Zero)
            {
                _ = NativeMethods.CloseHandle(currentToken);
            }
        }
    }

    public nint GetShellWindow() => NativeMethods.GetShellWindow();

    public uint GetWindowProcessId(nint hWnd)
    {
        _ = NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
        return pid;
    }

    public nint OpenProcessForTokenQuery(uint processId, out int win32Error)
    {
        nint handle = NativeMethods.OpenProcess(
            NativeMethods.ProcessQueryLimitedInformation,
            bInheritHandle: false,
            processId);
        win32Error = handle == nint.Zero ? Marshal.GetLastPInvokeError() : 0;
        return handle;
    }

    public bool OpenProcessTokenForDuplicate(nint processHandle, out nint tokenHandle, out int win32Error)
    {
        bool ok = NativeMethods.OpenProcessToken(
            processHandle,
            NativeMethods.TokenDuplicate | NativeMethods.TokenQuery,
            out tokenHandle);
        win32Error = ok ? 0 : Marshal.GetLastPInvokeError();
        return ok && tokenHandle != nint.Zero;
    }

    public bool TryIsTokenElevated(nint tokenHandle, out bool isElevated, out int win32Error)
    {
        bool ok = ProcessPrivilegeHelper.TryIsTokenElevated(tokenHandle, out isElevated);
        win32Error = ok ? 0 : Marshal.GetLastPInvokeError();
        return ok;
    }

    public bool DuplicatePrimaryToken(nint existingToken, out nint primaryToken, out int win32Error)
    {
        bool ok = NativeMethods.DuplicateTokenEx(
            existingToken,
            PrimaryTokenDesiredAccess,
            lpTokenAttributes: nint.Zero,
            NativeMethods.SecurityImpersonation,
            NativeMethods.TokenPrimary,
            out primaryToken);
        win32Error = ok ? 0 : Marshal.GetLastPInvokeError();
        return ok && primaryToken != nint.Zero;
    }

    public bool CreateProcessWithToken(
        nint primaryToken,
        string applicationPath,
        string commandLine,
        string workingDirectory,
        out nint processHandle,
        out nint threadHandle,
        out int win32Error)
    {
        processHandle = nint.Zero;
        threadHandle = nint.Zero;

        // CreateProcessWithTokenW 允许就地修改 lpCommandLine，必须分配以 '\0' 结尾的可写缓冲区。
        char[] commandLineBuffer = new char[commandLine.Length + 1];
        commandLine.CopyTo(0, commandLineBuffer, 0, commandLine.Length);
        commandLineBuffer[commandLine.Length] = '\0';

        StartupInfoW startupInfo = new()
        {
            Cb = (uint)sizeof(StartupInfoW)
        };

        fixed (char* cmdPtr = commandLineBuffer)
        {
            bool ok = NativeMethods.CreateProcessWithTokenW(
                primaryToken,
                dwLogonFlags: 0u,
                lpApplicationName: applicationPath,
                lpCommandLine: cmdPtr,
                dwCreationFlags: 0u,
                lpEnvironment: nint.Zero,
                lpCurrentDirectory: workingDirectory,
                in startupInfo,
                out ProcessInformation processInfo);

            if (!ok)
            {
                win32Error = Marshal.GetLastPInvokeError();
                return false;
            }

            processHandle = processInfo.HProcess;
            threadHandle = processInfo.HThread;
            win32Error = 0;
            return true;
        }
    }

    public void CloseHandle(nint handle)
    {
        if (handle != nint.Zero)
        {
            _ = NativeMethods.CloseHandle(handle);
        }
    }
}

public static unsafe partial class ProcessPrivilegeHelper
{
    /// <summary>
    /// 通过桌面 explorer.exe 普通用户令牌（DuplicateTokenEx + CreateProcessWithTokenW）安全降权拉起 Medium IL 新实例。
    /// 严禁直接调用 Process.Start 继承 High IL；若当前会话 Explorer 本身即为高权限或 Secondary Logon 不可用则返回明确错误。
    /// </summary>
    public static bool TryRestartUnelevated(
        string? executablePath,
        IEnumerable<string>? forwardArgs,
        out string? errorMessage)
    {
        return TryRestartUnelevatedCore(
            executablePath,
            forwardArgs,
            requireFileExists: true,
            NativeProcessDowngradeBackend.Instance,
            out errorMessage);
    }

    internal static bool TryRestartUnelevatedCore(
        string? executablePath,
        IEnumerable<string>? forwardArgs,
        bool requireFileExists,
        IProcessDowngradeBackend backend,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(backend);
        errorMessage = null;

        if (!IsSupportedExecutableForRestart(executablePath, requireFileExists))
        {
            errorMessage = "当前运行宿主不是独立可执行文件，请退出当前管理员实例后手动启动普通权限版本。";
            return false;
        }

        if (!backend.IsCurrentProcessElevated())
        {
            errorMessage = "当前进程已处于普通用户权限模式，无需降权重启。";
            return false;
        }

        string fullPath = Path.GetFullPath(executablePath!.Trim());
        string workingDirectory = Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory;
        string commandLine = BuildRestartCommandLine(fullPath, forwardArgs);

        nint shellProcess = nint.Zero;
        nint shellToken = nint.Zero;
        nint primaryToken = nint.Zero;
        nint childProcess = nint.Zero;
        nint childThread = nint.Zero;

        try
        {
            backend.TryEnableImpersonatePrivilege();

            nint shellWindow = backend.GetShellWindow();
            if (shellWindow == nint.Zero)
            {
                errorMessage = "未检测到桌面资源管理器 (Explorer)，无法自动切换回普通模式，请退出后手动重新启动。";
                return false;
            }

            uint shellPid = backend.GetWindowProcessId(shellWindow);
            if (shellPid == 0u || shellPid == backend.CurrentProcessId)
            {
                errorMessage = "未能定位有效的桌面资源管理器进程，无法自动切换回普通模式，请退出后手动重新启动。";
                return false;
            }

            shellProcess = backend.OpenProcessForTokenQuery(shellPid, out int openProcessError);
            if (shellProcess == nint.Zero)
            {
                errorMessage = FormatDowngradeWin32Failure("访问桌面资源管理器进程失败", openProcessError);
                return false;
            }

            if (!backend.OpenProcessTokenForDuplicate(shellProcess, out shellToken, out int openTokenError))
            {
                errorMessage = FormatDowngradeWin32Failure("获取桌面用户令牌失败", openTokenError);
                return false;
            }

            if (!backend.TryIsTokenElevated(shellToken, out bool shellElevated, out int queryElevationError))
            {
                errorMessage = FormatDowngradeWin32Failure("校验桌面用户权限级别失败", queryElevationError);
                return false;
            }

            if (shellElevated)
            {
                errorMessage = "当前桌面会话 (Explorer) 本身运行在管理员权限下（可能已关闭 UAC 或使用内置 Administrator 账户），无法切换为普通权限模式。";
                return false;
            }

            if (!backend.DuplicatePrimaryToken(shellToken, out primaryToken, out int duplicateError))
            {
                errorMessage = FormatDowngradeWin32Failure("复制普通用户主令牌失败", duplicateError);
                return false;
            }

            if (!backend.CreateProcessWithToken(
                primaryToken,
                fullPath,
                commandLine,
                workingDirectory,
                out childProcess,
                out childThread,
                out int createError))
            {
                errorMessage = FormatCreateProcessWithTokenFailure(createError);
                return false;
            }

            Debug.WriteLine($"[Privilege] Launched unelevated instance via Explorer token (ShellPid={shellPid}): {commandLine}");
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"切换回普通模式失败：{ex.Message}";
            return false;
        }
        finally
        {
            if (childThread != nint.Zero)
            {
                backend.CloseHandle(childThread);
            }

            if (childProcess != nint.Zero)
            {
                backend.CloseHandle(childProcess);
            }

            if (primaryToken != nint.Zero)
            {
                backend.CloseHandle(primaryToken);
            }

            if (shellToken != nint.Zero)
            {
                backend.CloseHandle(shellToken);
            }

            if (shellProcess != nint.Zero)
            {
                backend.CloseHandle(shellProcess);
            }
        }
    }

    internal static string FormatCreateProcessWithTokenFailure(int win32Error)
    {
        return win32Error switch
        {
            NativeMethods.ErrorServiceDisabled or NativeMethods.ErrorServiceNotActive =>
                $"Windows Secondary Logon 服务未启用（错误 {win32Error}），无法自动降权重启，请退出后手动重新启动。",

            NativeMethods.ErrorPrivilegeNotHeld =>
                $"当前进程令牌缺少模拟特权（错误 {win32Error}），无法自动切换回普通模式，请退出后手动重新启动。",

            NativeMethods.ErrorAccessDenied =>
                $"系统拒绝以普通用户令牌创建进程（错误 {win32Error}），请退出后手动重新启动。",

            _ => FormatDowngradeWin32Failure("以普通权限启动新实例失败", win32Error)
        };
    }

    private static string FormatDowngradeWin32Failure(string stage, int win32Error)
    {
        if (win32Error == 0)
        {
            return $"{stage}，请退出后手动重新启动。";
        }

        string detail = new Win32Exception(win32Error).Message;
        return $"{stage}（Win32 错误 {win32Error}：{detail}）。";
    }
}
