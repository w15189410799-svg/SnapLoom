using System.ComponentModel;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Tray;

public enum TrayBalloonIcon
{
    None,
    Info,
    Warning,
    Error
}

/// <summary>
/// 原生托盘右键菜单项描述模型。
/// </summary>
public sealed class TrayMenuItem
{
    private TrayMenuItem(
        string text,
        Action? onClick,
        bool isSeparator,
        bool isChecked,
        bool isEnabled,
        IReadOnlyList<TrayMenuItem>? children,
        string? iconKey = null,
        string? shortcutText = null,
        bool isDanger = false,
        bool requiresDwmFlushBeforeInvoke = false)
    {
        Text = text;
        OnClick = onClick;
        IsSeparator = isSeparator;
        IsChecked = isChecked;
        IsEnabled = isEnabled;
        Children = children ?? [];
        IconKey = string.IsNullOrWhiteSpace(iconKey) ? null : iconKey.Trim();
        ShortcutText = string.IsNullOrWhiteSpace(shortcutText) ? null : shortcutText.Trim();
        IsDanger = isDanger;
        RequiresDwmFlushBeforeInvoke = requiresDwmFlushBeforeInvoke;
    }

    public string Text { get; }

    public Action? OnClick { get; }

    public bool IsSeparator { get; }

    public bool IsChecked { get; }

    public bool IsEnabled { get; }

    public IReadOnlyList<TrayMenuItem> Children { get; }

    public string? IconKey { get; }

    public string? ShortcutText { get; }

    public bool IsDanger { get; }

    public bool RequiresDwmFlushBeforeInvoke { get; }

    public static TrayMenuItem Separator() => new(string.Empty, null, isSeparator: true, isChecked: false, isEnabled: true, null);

    public static TrayMenuItem Command(
        string text,
        Action onClick,
        bool isChecked = false,
        bool isEnabled = true,
        string? iconKey = null,
        string? shortcutText = null,
        bool isDanger = false,
        bool requiresDwmFlushBeforeInvoke = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(onClick);
        return new TrayMenuItem(
            text,
            onClick,
            isSeparator: false,
            isChecked,
            isEnabled,
            null,
            iconKey,
            shortcutText,
            isDanger,
            requiresDwmFlushBeforeInvoke);
    }

    public static TrayMenuItem SubMenu(
        string text,
        IReadOnlyList<TrayMenuItem> children,
        bool isEnabled = true,
        string? iconKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(children);
        return new TrayMenuItem(text, null, isSeparator: false, isChecked: false, isEnabled, children, iconKey);
    }
}

/// <summary>
/// 零 WinForms / 零 System.Drawing 依赖的原生 Win32 系统托盘图标（Shell_NotifyIconW）。
/// 支持左键单击触发、右键动态原生菜单、气泡通知与 Explorer 重启自动恢复（TaskbarCreated）。
/// </summary>
public sealed unsafe partial class Win32TrayIcon : IDisposable
{
    private const uint TrayIconId = 1u;
    internal const uint WmTrayCallback = NativeMethods.WmApp + 0x101u;

    private readonly uint _taskbarCreatedMessage;
    private readonly Func<IReadOnlyList<TrayMenuItem>>? _contextMenuFactory;
    private readonly Action<Exception>? _callbackExceptionHandler;
    private readonly Action<int, int, IReadOnlyList<TrayMenuItem>>? _customContextMenuHandler;
    private Win32MessageWindow? _messageWindow;
    private nint _hIcon;
    private string _tooltip;
    private bool _iconAdded;
    private int _disposed;

    public Win32TrayIcon(
        string tooltip,
        Func<IReadOnlyList<TrayMenuItem>>? contextMenuFactory = null,
        Action<Exception>? callbackExceptionHandler = null,
        Action<int, int, IReadOnlyList<TrayMenuItem>>? customContextMenuHandler = null,
        ReadOnlyMemory<byte> fallbackIcoBytes = default)
        : this(
            tooltip,
            contextMenuFactory,
            callbackExceptionHandler,
            () => CreateApplicationOrDefaultTrayIcon(fallbackIcoBytes.Span),
            customContextMenuHandler)
    {
    }

    internal Win32TrayIcon(
        string tooltip,
        Func<IReadOnlyList<TrayMenuItem>>? contextMenuFactory,
        Action<Exception>? callbackExceptionHandler,
        Func<nint> iconFactory,
        Action<int, int, IReadOnlyList<TrayMenuItem>>? customContextMenuHandler = null)
    {
        ArgumentNullException.ThrowIfNull(iconFactory);

        _tooltip = tooltip ?? string.Empty;
        _contextMenuFactory = contextMenuFactory;
        _callbackExceptionHandler = callbackExceptionHandler;
        _customContextMenuHandler = customContextMenuHandler;
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessageW("TaskbarCreated");

        try
        {
            // 使用顶层隐藏窗（非 HWND_MESSAGE）以便接收 Explorer 重启广播的 TaskbarCreated 消息。
            _messageWindow = new Win32MessageWindow("ScreenshotApp_Tray", messageOnly: false, HandleWindowMessage);

            // 若应用以管理员权限（High IL）运行，需显式放行 Explorer（Medium IL）投递的托盘回调与 TaskbarCreated 消息。
            _ = NativeMethods.ChangeWindowMessageFilterEx(
                _messageWindow.Handle,
                WmTrayCallback,
                NativeMethods.MsgfltAllow,
                nint.Zero);

            if (_taskbarCreatedMessage != 0)
            {
                _ = NativeMethods.ChangeWindowMessageFilterEx(
                    _messageWindow.Handle,
                    _taskbarCreatedMessage,
                    NativeMethods.MsgfltAllow,
                    nint.Zero);
            }

            _hIcon = iconFactory();
            if (_hIcon == nint.Zero)
            {
                throw new InvalidOperationException("Tray icon factory returned a null icon handle.");
            }

            _ = TryAddTrayIcon();
        }
        catch
        {
            CleanupHandles();
            throw;
        }
    }

    public event Action? LeftClick;

    public bool IsAdded => _iconAdded;

    public int LastErrorCode { get; private set; }

    internal nint MessageWindowHandle
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _messageWindow!.Handle;
        }
    }

    internal uint TaskbarCreatedMessage => _taskbarCreatedMessage;

    internal int TaskbarCreatedRetryCount { get; private set; }

    internal void PumpPendingMessages()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _messageWindow?.PumpPendingMessages();
    }

    public bool TryAddTrayIcon()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return AddTrayIconCore();
    }

    public void UpdateTooltip(string tooltip)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _tooltip = tooltip ?? string.Empty;

        if (!_iconAdded)
        {
            return;
        }

        NotifyIconDataW data = CreateBaseNotifyIconData();
        data.UFlags = NativeMethods.NifTip;
        NotifyIconDataW.CopyToFixedBuffer(_tooltip, data.SzTip, NotifyIconDataW.TipCapacity);

        _ = NativeMethods.Shell_NotifyIconW(NativeMethods.NimModify, &data);
    }

    public void ShowBalloonTip(string title, string message, TrayBalloonIcon icon = TrayBalloonIcon.Info)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (!_iconAdded)
        {
            return;
        }

        NotifyIconDataW data = CreateBaseNotifyIconData();
        data.UFlags = NativeMethods.NifInfo;
        NotifyIconDataW.CopyToFixedBuffer(title, data.SzInfoTitle, NotifyIconDataW.InfoTitleCapacity);
        NotifyIconDataW.CopyToFixedBuffer(message, data.SzInfo, NotifyIconDataW.InfoCapacity);
        data.DwInfoFlags = icon switch
        {
            TrayBalloonIcon.Info => NativeMethods.NiifInfo,
            TrayBalloonIcon.Warning => NativeMethods.NiifWarning,
            TrayBalloonIcon.Error => NativeMethods.NiifError,
            _ => NativeMethods.NiifNone
        };

        _ = NativeMethods.Shell_NotifyIconW(NativeMethods.NimModify, &data);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CleanupHandles();
    }

    private bool AddTrayIconCore()
    {
        NotifyIconDataW data = CreateBaseNotifyIconData();
        data.UFlags = NativeMethods.NifMessage | NativeMethods.NifIcon | NativeMethods.NifTip;
        data.UCallbackMessage = WmTrayCallback;
        data.HIcon = _hIcon;
        NotifyIconDataW.CopyToFixedBuffer(_tooltip, data.SzTip, NotifyIconDataW.TipCapacity);

        if (!NativeMethods.Shell_NotifyIconW(NativeMethods.NimAdd, &data))
        {
            LastErrorCode = Marshal.GetLastPInvokeError();
            _iconAdded = false;
            return false;
        }

        LastErrorCode = 0;
        _iconAdded = true;
        return true;
    }

    private void CleanupHandles()
    {
        if (_iconAdded && _messageWindow is not null)
        {
            NotifyIconDataW data = CreateBaseNotifyIconData();
            _ = NativeMethods.Shell_NotifyIconW(NativeMethods.NimDelete, &data);
            _iconAdded = false;
        }

        if (_hIcon != nint.Zero)
        {
            _ = NativeMethods.DestroyIcon(_hIcon);
            _hIcon = nint.Zero;
        }

        _messageWindow?.Dispose();
        _messageWindow = null;
    }

    private NotifyIconDataW CreateBaseNotifyIconData()
    {
        return new NotifyIconDataW
        {
            CbSize = (uint)sizeof(NotifyIconDataW),
            HWnd = _messageWindow?.Handle ?? nint.Zero,
            UId = TrayIconId
        };
    }

    private (bool Handled, nint Result) HandleWindowMessage(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            TaskbarCreatedRetryCount++;
            try
            {
                _ = AddTrayIconCore();
            }
            catch (Exception ex)
            {
                _callbackExceptionHandler?.Invoke(ex);
            }

            return (true, nint.Zero);
        }

        if (msg == WmTrayCallback)
        {
            uint mouseMsg = unchecked((uint)lParam & 0xFFFFu);
            if (mouseMsg == NativeMethods.WmLButtonUp)
            {
                try
                {
                    LeftClick?.Invoke();
                }
                catch (Exception ex)
                {
                    _callbackExceptionHandler?.Invoke(ex);
                }

                return (true, nint.Zero);
            }

            if (mouseMsg == NativeMethods.WmRButtonUp)
            {
                try
                {
                    ShowContextMenu();
                }
                catch (Exception ex)
                {
                    _callbackExceptionHandler?.Invoke(ex);
                }

                return (true, nint.Zero);
            }
        }

        return (false, nint.Zero);
    }

    private void ShowContextMenu()
    {
        if (_contextMenuFactory is null || _messageWindow is null)
        {
            return;
        }

        IReadOnlyList<TrayMenuItem> items = _contextMenuFactory();
        if (items.Count == 0)
        {
            return;
        }

        if (_customContextMenuHandler is not null)
        {
            using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
            _ = NativeMethods.GetCursorPos(out NativePoint cursorPt);
            _customContextMenuHandler(cursorPt.X, cursorPt.Y, items);
            return;
        }

        nint rootMenu = NativeMethods.CreatePopupMenu();
        if (rootMenu == nint.Zero)
        {
            return;
        }

        Dictionary<uint, Action> commandMap = [];
        uint nextCommandId = 1;

        try
        {
            PopulateMenu(rootMenu, items, commandMap, ref nextCommandId);

            using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
            _ = NativeMethods.GetCursorPos(out NativePoint pt);

            // Win32 规范：弹出托盘菜单前需先置前消息窗，弹出后发 WM_NULL 确保点击外部可立即收起菜单。
            _ = NativeMethods.SetForegroundWindow(_messageWindow.Handle);
            uint selectedId = NativeMethods.TrackPopupMenuEx(
                rootMenu,
                NativeMethods.TpmRightButton | NativeMethods.TpmReturnCmd | NativeMethods.TpmNonotify,
                pt.X,
                pt.Y,
                _messageWindow.Handle,
                nint.Zero);
            _ = NativeMethods.PostMessageW(_messageWindow.Handle, NativeMethods.WmNull, 0, nint.Zero);

            if (selectedId != 0 && commandMap.TryGetValue(selectedId, out Action? action))
            {
                action();
            }
        }
        finally
        {
            // DestroyMenu 递归销毁已附加到 rootMenu 上的所有子菜单。
            _ = NativeMethods.DestroyMenu(rootMenu);
        }
    }

    internal static void PopulateMenu(
        nint hMenu,
        IReadOnlyList<TrayMenuItem> items,
        Dictionary<uint, Action> commandMap,
        ref uint nextCommandId)
    {
        foreach (TrayMenuItem item in items)
        {
            if (item.IsSeparator)
            {
                _ = NativeMethods.AppendMenuW(hMenu, NativeMethods.MfSeparator, 0, null);
                continue;
            }

            if (item.Children.Count > 0)
            {
                nint subMenu = NativeMethods.CreatePopupMenu();
                if (subMenu == nint.Zero)
                {
                    continue;
                }

                bool attached = false;
                try
                {
                    PopulateMenu(subMenu, item.Children, commandMap, ref nextCommandId);

                    uint flags = NativeMethods.MfPopup;
                    if (!item.IsEnabled)
                    {
                        flags |= NativeMethods.MfGrayed | NativeMethods.MfDisabled;
                    }

                    attached = NativeMethods.AppendMenuW(hMenu, flags, (nuint)subMenu, item.Text);
                }
                finally
                {
                    if (!attached)
                    {
                        _ = NativeMethods.DestroyMenu(subMenu);
                    }
                }

                continue;
            }

            uint commandId = nextCommandId++;
            if (item.OnClick is not null)
            {
                commandMap[commandId] = item.OnClick;
            }

            uint cmdFlags = NativeMethods.MfString;
            if (item.IsChecked)
            {
                cmdFlags |= NativeMethods.MfChecked;
            }

            if (!item.IsEnabled)
            {
                cmdFlags |= NativeMethods.MfGrayed | NativeMethods.MfDisabled;
            }

            string menuLabel = string.IsNullOrWhiteSpace(item.ShortcutText)
                ? item.Text
                : $"{item.Text}\t{item.ShortcutText}";
            _ = NativeMethods.AppendMenuW(hMenu, cmdFlags, commandId, menuLabel);
        }
    }

    /// <summary>
    /// 进程内生成 32x32 32bpp 矢量风格截图取景框托盘图标，不依赖外部 .ico 或 System.Drawing。
    /// </summary>
    internal static nint CreateDefaultTrayIcon()
    {
        const int size = 32;
        BitmapInfo bmi = new()
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)sizeof(BitmapInfoHeader),
                Width = size,
                Height = -size,
                Planes = 1,
                BitCount = 32,
                Compression = NativeMethods.BiRgb
            }
        };

        nint colorBitmap = NativeMethods.CreateDIBSection(nint.Zero, &bmi, NativeMethods.DibRgbColors, out nint bitsPtr, nint.Zero, 0);
        if (colorBitmap == nint.Zero || bitsPtr == nint.Zero)
        {
            if (colorBitmap != nint.Zero)
            {
                _ = NativeMethods.DeleteObject(colorBitmap);
            }

            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateDIBSection failed while creating tray icon.");
        }

        nint maskBitmap = nint.Zero;
        try
        {
            uint* pixels = (uint*)bitsPtr;
            RenderTrayIconPixels(pixels, size);

            byte* maskBits = stackalloc byte[(size / 8) * size];
            maskBitmap = NativeMethods.CreateBitmap(size, size, 1, 1, maskBits);
            if (maskBitmap == nint.Zero)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateBitmap failed while creating tray icon mask.");
            }

            IconInfo iconInfo = new()
            {
                FIcon = 1,
                HbmColor = colorBitmap,
                HbmMask = maskBitmap
            };

            nint hIcon = NativeMethods.CreateIconIndirect(in iconInfo);
            if (hIcon == nint.Zero)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateIconIndirect failed while creating tray icon.");
            }

            return hIcon;
        }
        finally
        {
            if (maskBitmap != nint.Zero)
            {
                _ = NativeMethods.DeleteObject(maskBitmap);
            }

            _ = NativeMethods.DeleteObject(colorBitmap);
        }
    }

    private static void RenderTrayIconPixels(uint* pixels, int size)
    {
        const uint transparent = 0x00000000u;
        const uint badgeBg = 0xFF1D6FE8u;     // ARGB 蓝色圆角底
        const uint frameWhite = 0xFFFFFFFFu;  // 白色取景框四角
        const uint accentCyan = 0xFF5EEAD4u;  // 中心准星点

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                bool inRoundedBox = IsInsideRoundedRect(x, y, 2, 2, size - 4, size - 4, 6);
                if (!inRoundedBox)
                {
                    pixels[(y * size) + x] = transparent;
                    continue;
                }

                uint color = badgeBg;

                bool inOuterFrame = x >= 7 && x <= 24 && y >= 7 && y <= 24;
                bool inInnerHole = x >= 10 && x <= 21 && y >= 10 && y <= 21;
                bool isCornerGapX = x >= 13 && x <= 18;
                bool isCornerGapY = y >= 13 && y <= 18;

                if (inOuterFrame && !inInnerHole && !(isCornerGapX || isCornerGapY))
                {
                    color = frameWhite;
                }
                else if (x >= 14 && x <= 17 && y >= 14 && y <= 17)
                {
                    color = accentCyan;
                }

                pixels[(y * size) + x] = color;
            }
        }
    }

    private static bool IsInsideRoundedRect(int x, int y, int left, int top, int width, int height, int radius)
    {
        int right = left + width - 1;
        int bottom = top + height - 1;
        if (x < left || x > right || y < top || y > bottom)
        {
            return false;
        }

        int cx = Math.Clamp(x, left + radius, right - radius);
        int cy = Math.Clamp(y, top + radius, bottom - radius);
        int dx = x - cx;
        int dy = y - cy;
        return (dx * dx) + (dy * dy) <= radius * radius;
    }
}
