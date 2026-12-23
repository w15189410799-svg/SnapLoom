using System.Runtime.InteropServices;

namespace ScreenshotApp.Platform.Windows.Interop;

internal static unsafe partial class NativeMethods
{
    public static readonly nint DpiAwarenessContextPerMonitorAwareV2 = new(-4);
    public static readonly nint HwndMessage = new(-3);
    public static readonly nint HwndTopmost = new(-1);

    public const int SmCxSmIcon = 49;
    public const int SmCySmIcon = 50;
    public const int SmXVirtualScreen = 76;
    public const int SmYVirtualScreen = 77;
    public const int SmCxVirtualScreen = 78;
    public const int SmCyVirtualScreen = 79;

    public const uint MonitorInfoPrimaryFlag = 0x00000001u;
    public const int MdtEffectiveDpi = 0;

    public const int LogPixelsX = 88;
    public const int LogPixelsY = 90;

    public const uint DibRgbColors = 0u;
    public const uint BiRgb = 0u;
    public const uint BiBitfields = 3u;
    public const uint BiJpeg = 4u;
    public const uint BiPng = 5u;
    public const uint BiAlphaBitfields = 6u;

    // Clipboard formats & global memory flags
    public const uint CfBitmap = 2u;
    public const uint CfDib = 8u;
    public const uint CfUnicodeText = 13u;
    public const uint CfHDrop = 15u;
    public const uint CfDibV5 = 17u;

    // Process token & UAC / privilege downgrade constants
    public const uint ProcessQueryLimitedInformation = 0x1000u;
    public const uint TokenAssignPrimary = 0x0001u;
    public const uint TokenDuplicate = 0x0002u;
    public const uint TokenQuery = 0x0008u;
    public const uint TokenAdjustPrivileges = 0x0020u;
    public const uint TokenAdjustDefault = 0x0080u;
    public const uint TokenAdjustSessionId = 0x0100u;
    public const uint SePrivilegeEnabled = 0x00000002u;
    public const int SecurityImpersonation = 2;
    public const int TokenPrimary = 1;
    public const int TokenElevationInfoClass = 20;
    public const string SeImpersonatePrivilegeName = "SeImpersonatePrivilege";
    public const int ErrorAccessDenied = 5;
    public const int ErrorGenFailure = 31;
    public const int ErrorInsufficientBuffer = 122;
    public const int ErrorServiceDisabled = 1058;
    public const int ErrorServiceNotActive = 1062;
    public const int ErrorCancelled = 1223;
    public const int ErrorPrivilegeNotHeld = 1314;

    public const uint GmemMoveable = 0x0002u;
    public const uint GmemZeroInit = 0x0040u;

    public const uint DropEffectCopy = 1u;

    public const uint SrcCopy = 0x00CC0020u;
    public const uint CaptureBlt = 0x40000000u;

    // Window messages & styles
    public const uint WmNull = 0x0000u;
    public const uint WmDestroy = 0x0002u;
    public const uint WmMouseActivate = 0x0021u;
    public const uint WmGetMinMaxInfo = 0x0024u;
    public const uint WmNcCreate = 0x0081u;
    public const uint WmNcDestroy = 0x0082u;
    public const uint WmNcHitTest = 0x0084u;
    public const uint WmHotkey = 0x0312u;
    public const uint WmApp = 0x8000u;
    public const uint WmLButtonUp = 0x0202u;
    public const uint WmRButtonUp = 0x0205u;
    public const uint WmStyleChanging = 0x007Cu;
    public const uint WmContextMenu = 0x007Bu;

    public const int MaNoActivate = 3;
    public const int HtTransparent = -1;

    // SendInput constants
    public const uint InputMouse = 0u;
    public const uint MouseEventFWheel = 0x0800u;
    public const int WheelDelta = 120;

    // Window display affinity constants (Windows 10 2004+ / Windows 11)
    public const uint WdaNone = 0x00000000u;
    public const uint WdaExcludeFromCapture = 0x00000011u;

    public const int GwlStyle = -16;
    public const int GwlExStyle = -20;
    public const int GwlpUserData = -21;

    public const uint WsExTransparent = 0x00000020u;
    public const uint WsExToolWindow = 0x00000080u;
    public const uint WsExLayered = 0x00080000u;
    public const uint WsExNoActivate = 0x08000000u;

    public const uint LwaAlpha = 0x00000002u;

    // RedrawWindow flags
    public const uint RdwInvalidate = 0x0001u;
    public const uint RdwAllChildren = 0x0080u;
    public const uint RdwUpdateNow = 0x0100u;
    public const uint RdwFrame = 0x0400u;

    // Hotkey modifiers & error codes
    public const uint ModAlt = 0x0001u;
    public const uint ModControl = 0x0002u;
    public const uint ModShift = 0x0004u;
    public const uint ModWin = 0x0008u;
    public const uint ModNoRepeat = 0x4000u;
    public const int ErrorHotkeyAlreadyRegistered = 1409;

    // DWM attributes
    public const int DwmwaExtendedFrameBounds = 9;
    public const int DwmwaCloaked = 14;
    public const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    public const int DwmwaUseImmersiveDarkMode = 20;
    public const int DwmwaWindowCornerPreference = 33;
    public const int DwmwaSystemBackdropType = 38;

    public const int DwmwcpRound = 2;
    public const int DwmwcpRoundSmall = 3;
    public const int DwmsbtTransientWindow = 3;

    // LoadImage / CreateIconFromResourceEx constants
    public const uint ImageIcon = 1u;
    public const uint LrDefaultColor = 0x00000000u;
    public const int IdiApplication = 32512;
    public const uint IconResourceFormatVersion = 0x00030000u;

    // SetWindowPos flags
    public const uint SwpNoActivate = 0x0010u;
    public const uint SwpFrameChanged = 0x0020u;
    public const uint SwpShowWindow = 0x0040u;
    public const uint SwpNoMove = 0x0002u;
    public const uint SwpNoSize = 0x0001u;
    public const uint SwpNoZOrder = 0x0004u;

    // Shell_NotifyIcon constants
    public const uint NimAdd = 0x00000000u;
    public const uint NimModify = 0x00000001u;
    public const uint NimDelete = 0x00000002u;
    public const uint NimSetVersion = 0x00000004u;

    public const uint NifMessage = 0x00000001u;
    public const uint NifIcon = 0x00000002u;
    public const uint NifTip = 0x00000004u;
    public const uint NifInfo = 0x00000010u;
    public const uint NifShowTip = 0x00000080u;

    public const uint NotifyIconVersion4 = 4u;

    public const uint NiifNone = 0x00000000u;
    public const uint NiifInfo = 0x00000001u;
    public const uint NiifWarning = 0x00000002u;
    public const uint NiifError = 0x00000003u;

    // Popup menu flags
    public const uint MfString = 0x00000000u;
    public const uint MfGrayed = 0x00000001u;
    public const uint MfDisabled = 0x00000002u;
    public const uint MfChecked = 0x00000008u;
    public const uint MfPopup = 0x00000010u;
    public const uint MfSeparator = 0x00000800u;

    public const uint TpmRightButton = 0x0002u;
    public const uint TpmReturnCmd = 0x0100u;
    public const uint TpmNonotify = 0x0080u;

    // PeekMessage flags
    public const uint PmRemove = 0x0001u;

    // UIPI message filter action
    public const uint MsgfltAllow = 1u;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint GetModuleHandleW(string? lpModuleName);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll")]
    public static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint hObject);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryFullProcessImageNameW(
        nint hProcess,
        uint dwFlags,
        char* lpExeName,
        ref uint lpdwSize);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetTokenInformation(
        nint tokenHandle,
        int tokenInformationClass,
        void* tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out Luid lpLuid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AdjustTokenPrivileges(
        nint tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        in TokenPrivileges newState,
        uint bufferLength,
        nint previousState,
        nint returnLength);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DuplicateTokenEx(
        nint hExistingToken,
        uint dwDesiredAccess,
        nint lpTokenAttributes,
        int impersonationLevel,
        int tokenType,
        out nint phNewToken);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateProcessWithTokenW(
        nint hToken,
        uint dwLogonFlags,
        string? lpApplicationName,
        char* lpCommandLine,
        uint dwCreationFlags,
        nint lpEnvironment,
        string? lpCurrentDirectory,
        in StartupInfoW lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GlobalUnlock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GlobalFree(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nuint GlobalSize(nint hMem);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool OpenClipboard(nint hWndNewOwner);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EmptyClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SetClipboardData(uint uFormat, nint hMem);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint GetClipboardData(uint uFormat);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint RegisterClipboardFormatW(string lpszFormat);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint EnumClipboardFormats(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetClipboardFormatNameW(uint format, char* lpszFormatName, int cchMaxCount);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SetThreadDpiAwarenessContext(nint dpiContext);

    [LibraryImport("user32.dll")]
    public static partial nint GetThreadDpiAwarenessContext();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AreDpiAwarenessContextsEqual(nint dpiContextA, nint dpiContextB);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetProcessDpiAwarenessContext(nint dpiContext);

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplayMonitors(
        nint hdc,
        nint lprcClip,
        delegate* unmanaged[Stdcall]<nint, nint, NativeRect*, nint, int> lpfnEnum,
        nint dwData);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetMonitorInfoW(nint hMonitor, MonitorInfoExW* lpmi);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint GetDC(nint hWnd);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseDC(nint hWnd, nint hDC);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial ushort RegisterClassExW(WndClassExW* lpwcx);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterClassW(string lpClassName, nint hInstance);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    public static partial nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint RegisterWindowMessageW(string lpString);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ChangeWindowMessageFilterEx(nint hWnd, uint message, uint action, nint pChangeFilterStruct);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PeekMessageW(out NativeMessage lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TranslateMessage(in NativeMessage lpMsg);

    [LibraryImport("user32.dll")]
    public static partial nint DispatchMessageW(in NativeMessage lpMsg);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(nint hWnd, int id);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumWindows(
        delegate* unmanaged[Stdcall]<nint, nint, int> lpEnumFunc,
        nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumChildWindows(
        nint hWndParent,
        delegate* unmanaged[Stdcall]<nint, nint, int> lpEnumFunc,
        nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsIconic(nint hWnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint hWnd, out NativeRect lpRect);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindWindowExW(
        nint hWndParent,
        nint hWndChildAfter,
        string? lpszClass,
        string? lpszWindow);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetClassNameW(nint hWnd, char* lpClassName, int nMaxCount);

    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetLayeredWindowAttributes(nint hWnd, uint crKey, byte bAlpha, uint dwFlags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetLayeredWindowAttributes(nint hWnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RedrawWindow(nint hWnd, nint lprcUpdate, nint hrgnUpdate, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowDisplayAffinity(nint hWnd, out uint pdwAffinity);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out NativePoint lpPoint);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint SendInput(uint cInputs, NativeInput* pInputs, int cbSize);

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int GetWindowTextLengthW(nint hWnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static unsafe partial int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    [LibraryImport("user32.dll")]
    public static partial nint GetShellWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint TrackPopupMenuEx(nint hMenu, uint uFlags, int x, int y, nint hWnd, nint lptpm);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyMenu(nint hMenu);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint CreateIconIndirect(in IconInfo piconinfo);

    [LibraryImport("user32.dll", EntryPoint = "LoadImageW", SetLastError = true)]
    public static partial nint LoadImageByIdW(nint hInst, nint lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint CreateIconFromResourceEx(
        byte* presbits,
        uint dwResSize,
        [MarshalAs(UnmanagedType.Bool)] bool fIcon,
        uint dwVer,
        int cxDesired,
        int cyDesired,
        uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(nint hIcon);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static partial int GetWindowLong32(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static partial int SetWindowLong32(nint hWnd, int nIndex, int dwNewLong);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    public static nint GetWindowLongPtr(nint hWnd, int nIndex)
    {
        return nint.Size == 8
            ? GetWindowLongPtr64(hWnd, nIndex)
            : new nint(GetWindowLong32(hWnd, nIndex));
    }

    public static nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong)
    {
        return nint.Size == 8
            ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong)
            : new nint(SetWindowLong32(hWnd, nIndex, unchecked((int)dwNewLong)));
    }

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetWindowAttribute(nint hwnd, int dwAttribute, void* pvAttribute, int cbAttribute);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmSetWindowAttribute(nint hwnd, int dwAttribute, void* pvAttribute, int cbAttribute);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmFlush();

    [LibraryImport("shell32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool Shell_NotifyIconW(uint dwMessage, NotifyIconDataW* lpData);

    [LibraryImport("shcore.dll")]
    public static partial int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    [LibraryImport("gdi32.dll")]
    public static partial int GetDeviceCaps(nint hdc, int index);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial nint CreateCompatibleDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteDC(nint hdc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial nint SelectObject(nint hdc, nint hObject);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteObject(nint hObject);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial nint CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, void* lpBits);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial nint CreateDIBSection(
        nint hdc,
        BitmapInfo* pbmi,
        uint usage,
        out nint ppvBits,
        nint hSection,
        uint offset);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool BitBlt(
        nint hdcDest,
        int xDest,
        int yDest,
        int width,
        int height,
        nint hdcSrc,
        int xSrc,
        int ySrc,
        uint rop);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial int GetObjectW(nint hObject, int cbBuffer, void* lpvObject);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial int GetDIBits(
        nint hdc,
        nint hbm,
        uint start,
        uint cLines,
        void* lpvBits,
        BitmapInfo* lpbmi,
        uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GdiFlush();
}
