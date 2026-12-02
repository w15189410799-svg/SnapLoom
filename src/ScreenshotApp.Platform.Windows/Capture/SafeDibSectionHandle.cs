using Microsoft.Win32.SafeHandles;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Capture;

/// <summary>
/// 对 CreateDIBSection 返回的 HBITMAP 提供确定性释放与最终化兜底，并与 GdiResourceTracker.LiveDIBs 同步计数。
/// </summary>
internal sealed class SafeDibSectionHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly long _memoryPressureBytes;
    private readonly bool _memoryPressureAdded;
    private readonly Func<nint, bool>? _deleteObjectOverride;

    public SafeDibSectionHandle(nint handle, long memoryPressureBytes)
        : this(handle, memoryPressureBytes, deleteObjectOverride: null)
    {
    }

    internal SafeDibSectionHandle(nint handle, long memoryPressureBytes, Func<nint, bool>? deleteObjectOverride)
        : base(ownsHandle: true)
    {
        if (handle == nint.Zero || handle == new nint(-1))
        {
            throw new ArgumentException("DIBSection handle must be a valid non-zero GDI handle.", nameof(handle));
        }

        _memoryPressureBytes = memoryPressureBytes;
        _deleteObjectOverride = deleteObjectOverride;
        SetHandle(handle);
        GdiResourceTracker.OnDibAllocated();

        if (_memoryPressureBytes > 0)
        {
            GC.AddMemoryPressure(_memoryPressureBytes);
            _memoryPressureAdded = true;
        }
    }

    protected override bool ReleaseHandle()
    {
        bool deleted = _deleteObjectOverride is not null
            ? _deleteObjectOverride(handle)
            : NativeMethods.DeleteObject(handle);

        if (!deleted)
        {
            GdiResourceTracker.OnDibDeleteFailed();
            return false;
        }

        GdiResourceTracker.OnDibDisposed();

        if (_memoryPressureAdded)
        {
            GC.RemoveMemoryPressure(_memoryPressureBytes);
        }

        return true;
    }
}
