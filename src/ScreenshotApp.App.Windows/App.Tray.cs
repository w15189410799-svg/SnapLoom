using ScreenshotApp.App.Windows.Tray;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Monitors;
using ScreenshotApp.Platform.Windows.Tray;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// 现代深色托盘右键菜单按需懒创建与销毁编排（静默零实例、0.00 MB 常驻增量）。
/// </summary>
public partial class App
{
    private IMonitorService? _monitorService;
    private TrayContextMenuWindow? _activeTrayMenu;

    private void ShowModernTrayContextMenu(int physicalX, int physicalY, IReadOnlyList<TrayMenuItem> items)
    {
        if (items.Count == 0 || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => ShowModernTrayContextMenu(physicalX, physicalY, items));
            return;
        }

        CloseActiveTrayMenuIfOpen();

        TrayContextMenuWindow menu = new(items, HandleBackgroundCallbackError);
        menu.Closed += OnActiveTrayMenuClosed;
        _activeTrayMenu = menu;

        IMonitorService monitors = _monitorService ?? new Win32MonitorService();
        menu.ShowAtPhysicalPoint(physicalX, physicalY, monitors);
    }

    private bool CloseActiveTrayMenuIfOpen(bool flushDwmIfClosed = false)
    {
        return CloseTrayMenuIfOpenCore(
            ref _activeTrayMenu,
            OnActiveTrayMenuClosed,
            flushDwmIfClosed);
    }

    internal static bool CloseTrayMenuIfOpenCore(
        ref TrayContextMenuWindow? activeMenu,
        EventHandler closedHandler,
        bool flushDwmIfClosed,
        Action? flushDwmAction = null)
    {
        TrayContextMenuWindow? menu = activeMenu;
        activeMenu = null;
        if (menu is null)
        {
            return false;
        }

        menu.Closed -= closedHandler;
        bool wasOpen = !menu.IsClosed;
        menu.CloseEntireMenuTree();
        if (flushDwmIfClosed && wasOpen)
        {
            (flushDwmAction ?? Win32WindowHelper.FlushDwmComposition)();
        }

        return wasOpen;
    }

    private void OnActiveTrayMenuClosed(object? sender, EventArgs e)
    {
        if (sender is TrayContextMenuWindow closed)
        {
            closed.Closed -= OnActiveTrayMenuClosed;
            if (ReferenceEquals(_activeTrayMenu, closed))
            {
                _activeTrayMenu = null;
            }
        }
    }

    internal static (string Title, string Shortcut) FormatCaptureMenuParts(
        HotkeyBinding captureHotkey,
        HotkeyBindState captureState)
    {
        if (captureState.IsRegistered)
        {
            return ("截屏", captureHotkey.DisplayName);
        }

        string status = captureState.IsConflict ? "热键冲突" : "未绑定";
        return ($"截屏 ({status})", captureHotkey.DisplayName);
    }

    internal static (string Title, string Shortcut) FormatPinMenuParts(HotkeyBindState pinState)
    {
        string pinKey = HotkeyBinding.DefaultPinF3.DisplayName;
        if (pinState.IsRegistered)
        {
            return ("贴图剪贴板", pinKey);
        }

        string status = pinState.IsConflict ? "热键冲突" : "未绑定";
        return ($"贴图剪贴板 ({status})", pinKey);
    }
}
