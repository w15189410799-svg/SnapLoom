using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ScreenshotApp.Mcp;

/// <summary>
/// 零 NuGet 依赖获取当前进程用户的 Windows SID 字符串（与 WindowsIdentity.GetCurrent().User.Value 完全一致），
/// 供纯 net8.0 极轻桥接进程构造与主进程一致的确定性 Named Pipe 名称。
/// </summary>
internal static class WindowsCurrentUserSid
{
    private const uint TokenQuery = 0x0008;
    private const int TokenUserInfoClass = 1;
    private const int ErrorInsufficientBuffer = 122;

    public static string ResolveCurrentUserSid()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Environment.UserName;
        }

        nint tokenHandle = nint.Zero;
        nint tokenInfoBuffer = nint.Zero;
        nint sidStringPtr = nint.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out tokenHandle))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to open current process token.");
            }

            _ = GetTokenInformation(tokenHandle, TokenUserInfoClass, nint.Zero, 0, out uint requiredLength);
            int firstError = Marshal.GetLastWin32Error();
            if (requiredLength == 0 || (firstError != 0 && firstError != ErrorInsufficientBuffer))
            {
                throw new Win32Exception(firstError, "Failed to query TokenUser buffer size.");
            }

            tokenInfoBuffer = Marshal.AllocHGlobal(checked((int)requiredLength));
            if (!GetTokenInformation(tokenHandle, TokenUserInfoClass, tokenInfoBuffer, requiredLength, out _))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to query TokenUser SID.");
            }

            // TOKEN_USER 首字段即为 SID_AND_ATTRIBUTES.Sid 指针。
            nint sidPtr = Marshal.ReadIntPtr(tokenInfoBuffer);
            if (sidPtr == nint.Zero || !ConvertSidToStringSidW(sidPtr, out sidStringPtr))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to format current user SID string.");
            }

            string? sid = Marshal.PtrToStringUni(sidStringPtr);
            if (string.IsNullOrWhiteSpace(sid))
            {
                throw new InvalidOperationException("Current user SID resolved to an empty string.");
            }

            return sid;
        }
        finally
        {
            if (sidStringPtr != nint.Zero)
            {
                _ = LocalFree(sidStringPtr);
            }

            if (tokenInfoBuffer != nint.Zero)
            {
                Marshal.FreeHGlobal(tokenInfoBuffer);
            }

            if (tokenHandle != nint.Zero)
            {
                _ = CloseHandle(tokenHandle);
            }
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint hMem);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        nint tokenHandle,
        int tokenInformationClass,
        nint tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(nint sid, out nint stringSid);
}
