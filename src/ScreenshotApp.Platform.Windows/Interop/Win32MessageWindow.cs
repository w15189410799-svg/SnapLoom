using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ScreenshotApp.Platform.Windows.Interop;

/// <summary>
/// 轻量原生 Win32 隐藏消息窗口（可选 HWND_MESSAGE 或顶层隐藏窗）。
/// 复用调用线程已有的消息循环（例如 WPF UI 线程），零额外线程与 WinForms 依赖。
/// 保证 WndProc 全链路异常隔离，并仅在窗口彻底销毁（GWLP_USERDATA 清零）后释放 GCHandle，杜绝跨线程 UAF。
/// </summary>
internal sealed unsafe class Win32MessageWindow : IDisposable
{
    private const uint WmDisposeDestroy = NativeMethods.WmApp + 0x7FF0u;

    private readonly Func<nint, uint, nuint, nint, (bool Handled, nint Result)> _messageHandler;
    private readonly string _className;
    private readonly nint _hInstance;
    private readonly uint _ownerThreadId;

    private GCHandle _selfHandle;
    private nint _handle;
    private int _disposed;
    private int _selfHandleFreed;
    private int _classUnregistered;

    public Win32MessageWindow(
        string classPrefix,
        bool messageOnly,
        Func<nint, uint, nuint, nint, (bool Handled, nint Result)> messageHandler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(classPrefix);
        ArgumentNullException.ThrowIfNull(messageHandler);

        _messageHandler = messageHandler;
        _className = $"{classPrefix}_{Guid.NewGuid():N}";
        _hInstance = NativeMethods.GetModuleHandleW(null);
        _ownerThreadId = NativeMethods.GetCurrentThreadId();
        _selfHandle = GCHandle.Alloc(this);

        bool classRegistered = false;
        try
        {
            fixed (char* classNamePtr = _className)
            {
                WndClassExW wndClass = new()
                {
                    CbSize = (uint)sizeof(WndClassExW),
                    LpfnWndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WndProc,
                    HInstance = _hInstance,
                    LpszClassName = classNamePtr
                };

                ushort atom = NativeMethods.RegisterClassExW(&wndClass);
                if (atom == 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), $"RegisterClassExW failed for '{_className}'.");
                }

                classRegistered = true;
            }

            nint parent = messageOnly ? NativeMethods.HwndMessage : nint.Zero;
            nint created = NativeMethods.CreateWindowExW(
                dwExStyle: 0,
                lpClassName: _className,
                lpWindowName: string.Empty,
                dwStyle: 0,
                x: 0,
                y: 0,
                nWidth: 0,
                nHeight: 0,
                hWndParent: parent,
                hMenu: nint.Zero,
                hInstance: _hInstance,
                lpParam: GCHandle.ToIntPtr(_selfHandle));

            if (created == nint.Zero)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"CreateWindowExW failed for '{_className}'.");
            }

            Volatile.Write(ref _handle, created);
        }
        catch
        {
            nint existing = Volatile.Read(ref _handle);
            if (existing != nint.Zero)
            {
                _ = NativeMethods.DestroyWindow(existing);
                Volatile.Write(ref _handle, nint.Zero);
            }

            if (classRegistered)
            {
                UnregisterClassOnce();
            }

            FreeSelfHandleOnce();
            throw;
        }
    }

    public nint Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return Volatile.Read(ref _handle);
        }
    }

    internal bool IsWindowAlive
    {
        get
        {
            nint hwnd = Volatile.Read(ref _handle);
            return hwnd != nint.Zero && NativeMethods.IsWindow(hwnd);
        }
    }

    internal bool IsSelfHandleAllocated => Volatile.Read(ref _selfHandleFreed) == 0 && _selfHandle.IsAllocated;

    public void PumpPendingMessages()
    {
        nint hwnd = Volatile.Read(ref _handle);
        if (hwnd == nint.Zero)
        {
            return;
        }

        while (NativeMethods.PeekMessageW(out NativeMessage msg, hwnd, 0, 0, NativeMethods.PmRemove))
        {
            _ = NativeMethods.TranslateMessage(in msg);
            _ = NativeMethods.DispatchMessageW(in msg);
            if (Volatile.Read(ref _handle) == nint.Zero)
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        nint hwnd = Volatile.Read(ref _handle);
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            Volatile.Write(ref _handle, nint.Zero);
            UnregisterClassOnce();
            FreeSelfHandleOnce();
            return;
        }

        if (NativeMethods.GetCurrentThreadId() == _ownerThreadId)
        {
            DestroyOnOwnerThread(hwnd);
            return;
        }

        // Win32 DestroyWindow 仅允许在创建线程调用：跨线程时投递销毁消息，切勿提前释放 GCHandle 以杜绝 UAF。
        bool posted = NativeMethods.PostMessageW(hwnd, WmDisposeDestroy, 0, nint.Zero);
        if (!posted && !NativeMethods.IsWindow(hwnd))
        {
            Volatile.Write(ref _handle, nint.Zero);
            UnregisterClassOnce();
            FreeSelfHandleOnce();
        }
    }

    private void DestroyOnOwnerThread(nint hwnd)
    {
        bool destroyed = NativeMethods.DestroyWindow(hwnd);
        if (destroyed || !NativeMethods.IsWindow(hwnd))
        {
            Volatile.Write(ref _handle, nint.Zero);
            UnregisterClassOnce();
            FreeSelfHandleOnce();
        }
        else
        {
            // 若罕见情况下 DestroyWindow 失败且窗口仍存活，保留 GCHandle 并尝试异步重投销毁。
            _ = NativeMethods.PostMessageW(hwnd, WmDisposeDestroy, 0, nint.Zero);
        }
    }

    private void UnregisterClassOnce()
    {
        if (Interlocked.Exchange(ref _classUnregistered, 1) == 0)
        {
            _ = NativeMethods.UnregisterClassW(_className, _hInstance);
        }
    }

    private void FreeSelfHandleOnce()
    {
        if (Interlocked.Exchange(ref _selfHandleFreed, 1) == 0 && _selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        try
        {
            if (msg == NativeMethods.WmNcCreate && lParam != nint.Zero)
            {
                CreateStructW* cs = (CreateStructW*)lParam;
                _ = NativeMethods.SetWindowLongPtr(hWnd, NativeMethods.GwlpUserData, cs->LpCreateParams);
                return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
            }

            nint userData = NativeMethods.GetWindowLongPtr(hWnd, NativeMethods.GwlpUserData);
            if (userData != nint.Zero)
            {
                GCHandle handle = GCHandle.FromIntPtr(userData);
                if (handle.IsAllocated && handle.Target is Win32MessageWindow window)
                {
                    if (msg == WmDisposeDestroy)
                    {
                        window.DestroyOnOwnerThread(hWnd);
                        return nint.Zero;
                    }

                    if (msg == NativeMethods.WmNcDestroy)
                    {
                        _ = NativeMethods.SetWindowLongPtr(hWnd, NativeMethods.GwlpUserData, nint.Zero);
                        Volatile.Write(ref window._handle, nint.Zero);
                        nint ncResult = NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
                        if (Volatile.Read(ref window._disposed) != 0)
                        {
                            window.FreeSelfHandleOnce();
                        }

                        return ncResult;
                    }

                    (bool handled, nint result) = window._messageHandler(hWnd, msg, wParam, lParam);
                    if (handled)
                    {
                        return result;
                    }
                }
            }

            return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
        }
        catch
        {
            // 严禁任何托管异常越过 UnmanagedCallersOnly 边界导致 CLR 进程中止。
            return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }
}
