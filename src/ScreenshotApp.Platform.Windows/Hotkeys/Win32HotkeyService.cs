using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Hotkeys;

/// <summary>
/// 基于原生 Win32 HWND_MESSAGE 隐藏消息窗与 RegisterHotKey / UnregisterHotKey 的全局热键服务。
/// 默认自动附加 MOD_NOREPEAT 防止长按热键连续重复触发。
/// </summary>
public sealed class Win32HotkeyService : IHotkeyService
{
    private const int MaxHotkeyId = 0xBFFF;

    private readonly Win32MessageWindow _messageWindow;
    private readonly Dictionary<int, Action> _callbacks = [];
    private readonly Action<Exception>? _callbackExceptionHandler;
    private int _nextId = 1;
    private int _disposed;

    public Win32HotkeyService(Action<Exception>? callbackExceptionHandler = null)
    {
        _callbackExceptionHandler = callbackExceptionHandler;
        _messageWindow = new Win32MessageWindow("ScreenshotApp_Hotkey", messageOnly: true, HandleWindowMessage);
    }

    public int ActiveCount => _callbacks.Count;

    internal nint MessageWindowHandle => _messageWindow.Handle;

    public IDisposable Register(HotkeyModifiers modifiers, int virtualKey, Action callback)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(callback);

        if (virtualKey <= 0 || virtualKey > 0xFF)
        {
            throw new ArgumentOutOfRangeException(nameof(virtualKey), virtualKey, "Virtual key must be between 0x01 and 0xFF.");
        }

        int hotkeyId = AllocateHotkeyId();
        uint nativeModifiers = ToWin32Modifiers(modifiers) | NativeMethods.ModNoRepeat;

        if (!NativeMethods.RegisterHotKey(_messageWindow.Handle, hotkeyId, nativeModifiers, (uint)virtualKey))
        {
            int error = Marshal.GetLastPInvokeError();
            bool isConflict = error == NativeMethods.ErrorHotkeyAlreadyRegistered;
            string reason = isConflict
                ? $"Global hotkey ({modifiers}, VK=0x{virtualKey:X2}) is already registered by another application."
                : $"RegisterHotKey failed for ({modifiers}, VK=0x{virtualKey:X2}) with Win32 error {error}.";

            throw new HotkeyRegistrationException(modifiers, virtualKey, error, isConflict, reason);
        }

        _callbacks[hotkeyId] = callback;
        return new HotkeyRegistration(this, hotkeyId);
    }

    internal static uint ToWin32Modifiers(HotkeyModifiers modifiers)
    {
        uint flags = 0;
        if (modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            flags |= NativeMethods.ModAlt;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Control))
        {
            flags |= NativeMethods.ModControl;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            flags |= NativeMethods.ModShift;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Win))
        {
            flags |= NativeMethods.ModWin;
        }

        return flags;
    }

    internal void PumpPendingMessages()
    {
        _messageWindow.PumpPendingMessages();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (int id in _callbacks.Keys.ToArray())
        {
            _ = NativeMethods.UnregisterHotKey(_messageWindow.Handle, id);
        }

        _callbacks.Clear();
        _messageWindow.Dispose();
    }

    private void Unregister(int hotkeyId)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (_callbacks.Remove(hotkeyId))
        {
            _ = NativeMethods.UnregisterHotKey(_messageWindow.Handle, hotkeyId);
        }
    }

    private int AllocateHotkeyId()
    {
        for (int attempt = 0; attempt < MaxHotkeyId; attempt++)
        {
            int candidate = _nextId;
            _nextId = _nextId >= MaxHotkeyId ? 1 : _nextId + 1;
            if (!_callbacks.ContainsKey(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No available Win32 hotkey identifiers remain.");
    }

    private (bool Handled, nint Result) HandleWindowMessage(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        if (msg == NativeMethods.WmHotkey)
        {
            int hotkeyId = unchecked((int)wParam);
            if (_callbacks.TryGetValue(hotkeyId, out Action? callback))
            {
                try
                {
                    callback();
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

    private sealed class HotkeyRegistration : IDisposable
    {
        private readonly Win32HotkeyService _owner;
        private readonly int _hotkeyId;
        private int _disposed;

        public HotkeyRegistration(Win32HotkeyService owner, int hotkeyId)
        {
            _owner = owner;
            _hotkeyId = hotkeyId;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Unregister(_hotkeyId);
            }
        }
    }
}
