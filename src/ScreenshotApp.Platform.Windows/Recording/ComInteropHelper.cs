using ScreenshotApp.Platform.Windows.Diagnostics;

namespace ScreenshotApp.Platform.Windows.Recording;

/// <summary>
/// 纯 vtable COM IUnknown 辅助：零内置 COM RCW 开销，统一与 <see cref="MediaResourceTracker"/> 联动确保句柄严格归零。
/// </summary>
internal static unsafe class ComInteropHelper
{
    public const int HResultOk = 0;
    public const int HResultNoInterface = unchecked((int)0x80004002);
    public const int HResultAccessDenied = unchecked((int)0x80070005);
    public const int HResultInvalidArg = unchecked((int)0x80070057);
    public const int HResultNotImplemented = unchecked((int)0x80004001);
    public const int HResultModNotFound = unchecked((int)0x8007007E);

    public static int QueryInterface(nint comPtr, Guid iid, out nint resultPtr)
    {
        resultPtr = nint.Zero;
        if (comPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)comPtr;
        delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int> qi =
            (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtable[0];

        nint output = nint.Zero;
        int hr = qi(comPtr, &iid, &output);
        if (hr >= 0)
        {
            resultPtr = output;
        }

        return hr;
    }

    public static uint ReleaseRaw(nint comPtr)
    {
        if (comPtr == nint.Zero)
        {
            return 0;
        }

        nint* vtable = *(nint**)comPtr;
        delegate* unmanaged[Stdcall]<nint, uint> release =
            (delegate* unmanaged[Stdcall]<nint, uint>)vtable[2];
        return release(comPtr);
    }

    public static void ReleaseD3D11(ref nint ptr)
    {
        nint current = Interlocked.Exchange(ref ptr, nint.Zero);
        if (current != nint.Zero)
        {
            _ = ReleaseRaw(current);
            MediaResourceTracker.OnD3D11ObjectReleased();
        }
    }

    public static void ReleaseDxgi(ref nint ptr)
    {
        nint current = Interlocked.Exchange(ref ptr, nint.Zero);
        if (current != nint.Zero)
        {
            _ = ReleaseRaw(current);
            MediaResourceTracker.OnDxgiObjectReleased();
        }
    }

    public static void ReleaseMf(ref nint ptr)
    {
        nint current = Interlocked.Exchange(ref ptr, nint.Zero);
        if (current != nint.Zero)
        {
            _ = ReleaseRaw(current);
            MediaResourceTracker.OnMfObjectReleased();
        }
    }

    public static void ReleaseWgc(ref nint ptr)
    {
        nint current = Interlocked.Exchange(ref ptr, nint.Zero);
        if (current != nint.Zero)
        {
            _ = ReleaseRaw(current);
            MediaResourceTracker.OnWgcSessionReleased();
        }
    }

    public static void ReleaseWasapi(ref nint ptr)
    {
        nint current = Interlocked.Exchange(ref ptr, nint.Zero);
        if (current != nint.Zero)
        {
            _ = ReleaseRaw(current);
            MediaResourceTracker.OnWasapiObjectReleased();
        }
    }
}
