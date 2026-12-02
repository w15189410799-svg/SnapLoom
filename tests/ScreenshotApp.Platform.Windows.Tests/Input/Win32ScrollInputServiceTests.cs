using System.Runtime.CompilerServices;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Input;
using ScreenshotApp.Platform.Windows.Interop;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Input;

public sealed class Win32ScrollInputServiceTests
{
    [Fact]
    public void NativeInput_HasExactWin32AbiSize()
    {
        int expectedSize = nint.Size == 8 ? 40 : 28;
        Assert.Equal(expectedSize, Unsafe.SizeOf<NativeInput>());
    }

    [Theory]
    [InlineData(-120)]
    [InlineData(-240)]
    [InlineData(120)]
    [InlineData(360)]
    public void BuildVerticalWheelInput_ConstructsValidMouseWheelStruct(int wheelDelta)
    {
        NativeInput input = Win32ScrollInputService.BuildVerticalWheelInput(wheelDelta);

        Assert.Equal(NativeMethods.InputMouse, input.Type);
        Assert.Equal(NativeMethods.MouseEventFWheel, input.Union.Mouse.DwFlags);
        Assert.Equal(unchecked((uint)wheelDelta), input.Union.Mouse.MouseData);
        Assert.Equal(0, input.Union.Mouse.Dx);
        Assert.Equal(0, input.Union.Mouse.Dy);
        Assert.Equal(0u, input.Union.Mouse.Time);
        Assert.Equal(nuint.Zero, input.Union.Mouse.DwExtraInfo);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Win32ScrollInputService.MaxWheelDeltaMagnitude + 1)]
    [InlineData(-(Win32ScrollInputService.MaxWheelDeltaMagnitude + 1))]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void SendVerticalWheel_InvalidWheelDelta_ThrowsWithoutCallingBackend(int invalidDelta)
    {
        FakeScrollBackend backend = new();
        Win32ScrollInputService service = new(backend);

        Assert.Throws<ArgumentOutOfRangeException>(() => service.SendVerticalWheel(invalidDelta));
        Assert.Equal(0, backend.SendInputCalls);
    }

    [Fact]
    public void SendVerticalWheel_AndCursorPosition_ForwardToBackendWithNegativeCoordinateSupport()
    {
        FakeScrollBackend backend = new();
        Win32ScrollInputService service = new(backend);

        Assert.True(service.TrySetPhysicalCursorPosition(-960, 420));
        Assert.True(service.TryGetPhysicalCursorPosition(out int cx, out int cy));
        Assert.Equal(-960, cx);
        Assert.Equal(420, cy);

        Assert.True(service.SendVerticalWheel(-IScrollInputService.WheelDeltaUnit * 2));
        Assert.Equal(1, backend.SendInputCalls);
        Assert.Equal(Unsafe.SizeOf<NativeInput>(), backend.LastStructSize);
        Assert.Equal(unchecked((uint)-240), backend.LastInput.Union.Mouse.MouseData);

        backend.SendInputReturnValue = 0u;
        Assert.False(service.SendVerticalWheel(-120));
    }

    [Fact]
    public void TryHandleClickThroughMessage_InterceptsNcHitTestAndMouseActivate()
    {
        Assert.True(Win32WindowHelper.TryHandleClickThroughMessage((int)NativeMethods.WmNcHitTest, out nint hitResult));
        Assert.Equal(new nint(NativeMethods.HtTransparent), hitResult);

        Assert.True(Win32WindowHelper.TryHandleClickThroughMessage((int)NativeMethods.WmMouseActivate, out nint activateResult));
        Assert.Equal(new nint(NativeMethods.MaNoActivate), activateResult);

        Assert.False(Win32WindowHelper.TryHandleClickThroughMessage(0x0201, out nint other));
        Assert.Equal(nint.Zero, other);
    }

    private sealed class FakeScrollBackend : IWin32ScrollInputBackend
    {
        private int _x;
        private int _y;

        public int SendInputCalls { get; private set; }

        public int LastStructSize { get; private set; }

        public NativeInput LastInput { get; private set; }

        public uint SendInputReturnValue { get; set; } = 1u;

        public bool TryGetCursorPos(out int physicalX, out int physicalY)
        {
            physicalX = _x;
            physicalY = _y;
            return true;
        }

        public bool TrySetCursorPos(int physicalX, int physicalY)
        {
            _x = physicalX;
            _y = physicalY;
            return true;
        }

        public uint SendInput(ref NativeInput input, int structSize)
        {
            SendInputCalls++;
            LastInput = input;
            LastStructSize = structSize;
            return SendInputReturnValue;
        }
    }
}
