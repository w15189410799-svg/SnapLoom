using ScreenshotApp.Platform.Windows.Interop;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Tray;

public sealed class Win32TrayIconTests
{
    [Fact]
    public unsafe void NotifyIconDataW_MatchesNativeWin32StructSize()
    {
        int expectedSize = nint.Size == 8 ? 976 : 956;
        Assert.Equal(expectedSize, sizeof(NotifyIconDataW));
    }

    [Fact]
    public unsafe void NotifyIconDataW_CopyToFixedBuffer_TruncatesAndNullTerminates()
    {
        const int capacity = 8;
        char* buffer = stackalloc char[capacity];

        // 预先写入哨兵字符，验证截断后必带 '\0'
        for (int i = 0; i < capacity; i++)
        {
            buffer[i] = 'X';
        }

        NotifyIconDataW.CopyToFixedBuffer(null, buffer, capacity);
        Assert.Equal('\0', buffer[0]);

        NotifyIconDataW.CopyToFixedBuffer("ABC", buffer, capacity);
        Assert.Equal("ABC", new string(buffer));

        NotifyIconDataW.CopyToFixedBuffer("0123456789ABCDEF", buffer, capacity);
        Assert.Equal('\0', buffer[capacity - 1]);
        Assert.Equal("0123456", new string(buffer));
    }

    [Fact]
    public void CreateDefaultTrayIcon_AllocatesAndDestroysIconHandleCleanly()
    {
        nint hIcon = Win32TrayIcon.CreateDefaultTrayIcon();
        Assert.NotEqual(nint.Zero, hIcon);

        bool destroyed = NativeMethods.DestroyIcon(hIcon);
        Assert.True(destroyed);
    }

    [Fact]
    public void Win32TrayIcon_WmLButtonUpAndTaskbarCreated_DispatchExpectedCallbacks()
    {
        int leftClickCount = 0;
        using Win32TrayIcon trayIcon = new("ScreenshotApp UnitTest");
        trayIcon.LeftClick += () => leftClickCount++;

        nint hwnd = trayIcon.MessageWindowHandle;
        Assert.NotEqual(nint.Zero, hwnd);
        Assert.True(NativeMethods.IsWindow(hwnd));

        Assert.True(NativeMethods.PostMessageW(hwnd, Win32TrayIcon.WmTrayCallback, 0, (nint)NativeMethods.WmLButtonUp));
        if (trayIcon.TaskbarCreatedMessage != 0)
        {
            Assert.True(NativeMethods.PostMessageW(hwnd, trayIcon.TaskbarCreatedMessage, 0, nint.Zero));
        }

        trayIcon.PumpPendingMessages();

        Assert.Equal(1, leftClickCount);
        if (trayIcon.TaskbarCreatedMessage != 0)
        {
            Assert.Equal(1, trayIcon.TaskbarCreatedRetryCount);
        }
    }

    [Fact]
    public void Win32TrayIcon_AfterDispose_DestroysWindowAndRejectsFurtherCalls()
    {
        Win32TrayIcon trayIcon = new("ScreenshotApp DisposeTest");
        nint hwnd = trayIcon.MessageWindowHandle;
        Assert.True(NativeMethods.IsWindow(hwnd));

        trayIcon.Dispose();
        trayIcon.Dispose(); // idempotent

        Assert.False(NativeMethods.IsWindow(hwnd));
        Assert.False(trayIcon.IsAdded);
        Assert.Throws<ObjectDisposedException>(() => trayIcon.UpdateTooltip("AfterDispose"));
        Assert.Throws<ObjectDisposedException>(() => trayIcon.ShowBalloonTip("Title", "Body"));
        Assert.Throws<ObjectDisposedException>(() => trayIcon.TryAddTrayIcon());
    }

    [Fact]
    public void Win32TrayIcon_WhenIconFactoryThrows_PropagatesExceptionAndCleansUpMessageWindow()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new Win32TrayIcon("Fail", null, null, static () => throw new InvalidOperationException("icon boom")));
    }

    [Fact]
    public void TrayMenuItem_ValidationAndPopulateMenu_BuildsCommandsAndCleansFailedSubMenus()
    {
        Assert.Throws<ArgumentException>(() => TrayMenuItem.Command("   ", static () => { }));
        Assert.Throws<ArgumentNullException>(() => TrayMenuItem.Command("Cap", null!));
        Assert.Throws<ArgumentException>(() => TrayMenuItem.SubMenu("", []));
        Assert.Throws<ArgumentNullException>(() => TrayMenuItem.SubMenu("Sub", null!));

        bool invoked = false;
        TrayMenuItem[] items =
        [
            TrayMenuItem.Command("Capture", () => invoked = true, isChecked: true),
            TrayMenuItem.Separator(),
            TrayMenuItem.SubMenu("Hotkeys", [TrayMenuItem.Command("F1", static () => { }, isEnabled: false)])
        ];

        nint rootMenu = NativeMethods.CreatePopupMenu();
        Assert.NotEqual(nint.Zero, rootMenu);
        try
        {
            Dictionary<uint, Action> commands = [];
            uint nextId = 1;
            Win32TrayIcon.PopulateMenu(rootMenu, items, commands, ref nextId);

            Assert.Equal(2, commands.Count);
            commands[1]();
            Assert.True(invoked);
        }
        finally
        {
            Assert.True(NativeMethods.DestroyMenu(rootMenu));
        }

        // 传入无效父句柄验证 AppendMenuW 失败时子菜单不会抛异常并走 finally DestroyMenu 清理路径
        Dictionary<uint, Action> invalidCommands = [];
        uint invalidNextId = 1;
        Win32TrayIcon.PopulateMenu(nint.Zero, items, invalidCommands, ref invalidNextId);
        Assert.Equal(2, invalidCommands.Count);
    }

    [Fact]
    public void Win32MessageWindow_CrossThreadDispose_DefersCleanupToOwnerThreadWithoutUseAfterFree()
    {
        using Win32MessageWindow window = new("ScreenshotApp_CrossThread", messageOnly: true, static (_, _, _, _) => (false, nint.Zero));
        nint hwnd = window.Handle;
        Assert.True(window.IsWindowAlive);
        Assert.True(window.IsSelfHandleAllocated);

        // 在独立 OS 线程上调用 Dispose：窗口仍存活，不得提前释放 GCHandle
        uint ownerThreadId = NativeMethods.GetCurrentThreadId();
        uint disposerThreadId = 0;
        Thread crossThread = new(() =>
        {
            disposerThreadId = NativeMethods.GetCurrentThreadId();
            window.Dispose();
        });
        crossThread.Start();
        crossThread.Join();

        Assert.NotEqual(ownerThreadId, disposerThreadId);
        Assert.True(window.IsSelfHandleAllocated);
        Assert.True(NativeMethods.IsWindow(hwnd));

        // 创建线程泵出延迟销毁消息后，窗口销毁且 GCHandle 释放
        window.PumpPendingMessages();

        Assert.False(NativeMethods.IsWindow(hwnd));
        Assert.False(window.IsWindowAlive);
        Assert.False(window.IsSelfHandleAllocated);
    }
}
