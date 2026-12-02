using System.Runtime.CompilerServices;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Input;

internal interface IWin32ScrollInputBackend
{
    bool TryGetCursorPos(out int physicalX, out int physicalY);

    bool TrySetCursorPos(int physicalX, int physicalY);

    uint SendInput(ref NativeInput input, int structSize);
}

internal sealed unsafe class Win32ScrollInputBackend : IWin32ScrollInputBackend
{
    public static Win32ScrollInputBackend Instance { get; } = new();

    private Win32ScrollInputBackend()
    {
    }

    public bool TryGetCursorPos(out int physicalX, out int physicalY)
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        if (NativeMethods.GetCursorPos(out NativePoint pt))
        {
            physicalX = pt.X;
            physicalY = pt.Y;
            return true;
        }

        physicalX = 0;
        physicalY = 0;
        return false;
    }

    public bool TrySetCursorPos(int physicalX, int physicalY)
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        return NativeMethods.SetCursorPos(physicalX, physicalY);
    }

    public uint SendInput(ref NativeInput input, int structSize)
    {
        fixed (NativeInput* ptr = &input)
        {
            return NativeMethods.SendInput(1u, ptr, structSize);
        }
    }
}

/// <summary>
/// 基于原生 Win32 SendInput (MOUSEEVENTF_WHEEL)、GetCursorPos 与 SetCursorPos 的滚动输入服务。
/// 全程在 Per-Monitor V2 DPI 上下文中操作物理像素坐标，完整支持负坐标副屏。
/// </summary>
public sealed class Win32ScrollInputService : IScrollInputService
{
    /// <summary>单次允许发送的最大滚轮增量绝对值（20 格，防止异常参数失控滚动）。</summary>
    public const int MaxWheelDeltaMagnitude = IScrollInputService.WheelDeltaUnit * 20;

    private readonly IWin32ScrollInputBackend _backend;

    public Win32ScrollInputService()
        : this(Win32ScrollInputBackend.Instance)
    {
    }

    internal Win32ScrollInputService(IWin32ScrollInputBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backend = backend;
    }

    public bool TryGetPhysicalCursorPosition(out int physicalX, out int physicalY)
    {
        return _backend.TryGetCursorPos(out physicalX, out physicalY);
    }

    public bool TrySetPhysicalCursorPosition(int physicalX, int physicalY)
    {
        return _backend.TrySetCursorPos(physicalX, physicalY);
    }

    public bool SendVerticalWheel(int wheelDelta)
    {
        NativeInput input = BuildVerticalWheelInput(wheelDelta);
        int cbSize = Unsafe.SizeOf<NativeInput>();
        return _backend.SendInput(ref input, cbSize) == 1u;
    }

    /// <summary>
    /// 校验滚轮增量并构造原生 Win32 INPUT (INPUT_MOUSE + MOUSEEVENTF_WHEEL) 结构体。
    /// </summary>
    internal static NativeInput BuildVerticalWheelInput(int wheelDelta)
    {
        if (wheelDelta == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(wheelDelta), wheelDelta, "Wheel delta must be non-zero.");
        }

        if (wheelDelta < -MaxWheelDeltaMagnitude || wheelDelta > MaxWheelDeltaMagnitude)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wheelDelta),
                wheelDelta,
                $"Wheel delta must be within [{-MaxWheelDeltaMagnitude}, {MaxWheelDeltaMagnitude}].");
        }

        return new NativeInput
        {
            Type = NativeMethods.InputMouse,
            Union = new NativeInputUnion
            {
                Mouse = new NativeMouseInput
                {
                    Dx = 0,
                    Dy = 0,
                    MouseData = unchecked((uint)wheelDelta),
                    DwFlags = NativeMethods.MouseEventFWheel,
                    Time = 0u,
                    DwExtraInfo = nuint.Zero
                }
            }
        };
    }
}
