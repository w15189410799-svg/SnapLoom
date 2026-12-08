using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Windows;

/// <summary>
/// 无管理员权限的窗口进程文件名采集与 UWP（ApplicationFrameHost.exe）子窗穿透解析（partial class）。
/// 遇受保护进程或权限不足（ERROR_ACCESS_DENIED / ERROR_GEN_FAILURE）一律静默返回 null，绝不抛异常。
/// </summary>
public static partial class Win32WindowHelper
{
    private const string UwpHostProcessName = "ApplicationFrameHost.exe";

    private struct UwpChildProcessSearchContext
    {
        public uint HostProcessId;
        public uint FoundChildProcessId;
    }

    public static bool IsWindowOwnedByCurrentProcess(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return false;
        }

        try
        {
            if (!NativeMethods.IsWindow(hwnd))
            {
                return false;
            }

            _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid != 0 && pid == (uint)Environment.ProcessId;
        }
        catch
        {
            return false;
        }
    }

    public static unsafe string? TryGetWindowProcessName(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return null;
        }

        try
        {
            if (!NativeMethods.IsWindow(hwnd))
            {
                return null;
            }

            _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint hostPid);
            if (hostPid == 0)
            {
                return null;
            }

            string? hostName = TryGetProcessFileNameById(hostPid);
            if (string.IsNullOrEmpty(hostName))
            {
                return null;
            }

            if (string.Equals(hostName, UwpHostProcessName, StringComparison.OrdinalIgnoreCase))
            {
                UwpChildProcessSearchContext context = new()
                {
                    HostProcessId = hostPid,
                    FoundChildProcessId = 0
                };

                _ = NativeMethods.EnumChildWindows(hwnd, &EnumUwpChildWindowCallback, (nint)(&context));
                if (context.FoundChildProcessId != 0)
                {
                    return TryGetProcessFileNameById(context.FoundChildProcessId);
                }
            }

            return hostName;
        }
        catch
        {
            return null;
        }
    }

    internal static unsafe string? TryGetProcessFileNameById(uint processId)
    {
        if (processId == 0)
        {
            return null;
        }

        nint processHandle = NativeMethods.OpenProcess(
            NativeMethods.ProcessQueryLimitedInformation,
            bInheritHandle: false,
            processId);
        if (processHandle == nint.Zero)
        {
            return null;
        }

        try
        {
            return TryQueryProcessImageFileName(processHandle);
        }
        finally
        {
            _ = NativeMethods.CloseHandle(processHandle);
        }
    }

    private static unsafe string? TryQueryProcessImageFileName(nint processHandle)
    {
        char* stackBuffer = stackalloc char[1024];
        uint size = 1024;
        if (NativeMethods.QueryFullProcessImageNameW(processHandle, 0, stackBuffer, ref size) && size > 0)
        {
            return ExtractFileName(new ReadOnlySpan<char>(stackBuffer, (int)size));
        }

        int lastError = Marshal.GetLastPInvokeError();
        if (lastError != NativeMethods.ErrorInsufficientBuffer)
        {
            return null;
        }

        char[] heapBuffer = new char[4096];
        uint largeSize = (uint)heapBuffer.Length;
        fixed (char* ptr = heapBuffer)
        {
            if (NativeMethods.QueryFullProcessImageNameW(processHandle, 0, ptr, ref largeSize) && largeSize > 0)
            {
                return ExtractFileName(new ReadOnlySpan<char>(ptr, (int)largeSize));
            }
        }

        return null;
    }

    private static string? ExtractFileName(ReadOnlySpan<char> fullImagePath)
    {
        ReadOnlySpan<char> trimmed = fullImagePath.Trim();
        if (trimmed.IsEmpty)
        {
            return null;
        }

        int lastSep = trimmed.LastIndexOfAny('\\', '/');
        ReadOnlySpan<char> fileName = lastSep >= 0 ? trimmed[(lastSep + 1)..] : trimmed;
        return fileName.IsEmpty ? null : new string(fileName);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int EnumUwpChildWindowCallback(nint childHwnd, nint lParam)
    {
        UwpChildProcessSearchContext* context = (UwpChildProcessSearchContext*)lParam;
        if (context is null)
        {
            return 0;
        }

        _ = NativeMethods.GetWindowThreadProcessId(childHwnd, out uint childPid);
        if (childPid != 0 && childPid != context->HostProcessId)
        {
            context->FoundChildProcessId = childPid;
            return 0;
        }

        return 1;
    }
}
