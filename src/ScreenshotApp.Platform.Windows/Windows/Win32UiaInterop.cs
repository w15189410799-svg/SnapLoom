using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Windows;

/// <summary>
/// 零 NuGet 纯 COM vtable <c>IUIAutomation2</c> 互操作封装：
/// 直接对接系统 <c>UIAutomationCore.dll</c>，维护原子 <see cref="LiveComObjects"/> 计数确保会话结束严格归零。
/// </summary>
public static unsafe partial class Win32UiaInterop
{
    internal const uint CoInitMultithreaded = 0x0u;
    internal const uint ClsCtxInprocServer = 0x1u;

    internal const uint ConnectionTimeoutMs = 200u;
    internal const uint TransactionTimeoutMs = 200u;

    internal const int PropertyIdBoundingRectangle = 30001;
    internal const int PropertyIdControlType = 30003;
    internal const int PropertyIdIsOffscreen = 30022;

    internal const int TreeScopeElement = 1;
    internal const int TreeScopeChildren = 2;

    private const int HResultInvalidArg = unchecked((int)0x80070057);

    // 经本机 UIAutomationCore.dll TypeLib 实测验证的官方 CLSID / IID
    private static readonly Guid ClsidCUIAutomation8 = new("E22AD333-B25F-460C-83D0-0581107395C9");
    private static readonly Guid ClsidCUIAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private static readonly Guid IidIUIAutomation2 = new("34723AFF-0C9D-49D0-9896-7AB52DF8CD8A");
    private static readonly Guid IidIUIAutomation = new("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");

    private static int _liveComObjects;

    public static int LiveComObjects => Volatile.Read(ref _liveComObjects);

    [LibraryImport("ole32.dll")]
    internal static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    internal static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(
        Guid* rclsid,
        nint pUnkOuter,
        uint dwClsContext,
        Guid* riid,
        out nint ppv);

    internal static bool TryCreateAutomation(out nint automationPtr, out bool supportsV2)
    {
        automationPtr = nint.Zero;
        supportsV2 = false;

        Guid clsid8 = ClsidCUIAutomation8;
        Guid iid2 = IidIUIAutomation2;
        int hr = CoCreateInstance(&clsid8, nint.Zero, ClsCtxInprocServer, &iid2, out nint ptr);
        if (hr >= 0 && ptr != nint.Zero)
        {
            OnComObjectAcquired();
            _ = PutConnectionTimeout(ptr, ConnectionTimeoutMs);
            _ = PutTransactionTimeout(ptr, TransactionTimeoutMs);
            automationPtr = ptr;
            supportsV2 = true;
            return true;
        }

        Guid iid1 = IidIUIAutomation;
        hr = CoCreateInstance(&clsid8, nint.Zero, ClsCtxInprocServer, &iid1, out ptr);
        if (hr >= 0 && ptr != nint.Zero)
        {
            OnComObjectAcquired();
            automationPtr = ptr;
            return true;
        }

        Guid clsid1 = ClsidCUIAutomation;
        hr = CoCreateInstance(&clsid1, nint.Zero, ClsCtxInprocServer, &iid1, out ptr);
        if (hr >= 0 && ptr != nint.Zero)
        {
            OnComObjectAcquired();
            automationPtr = ptr;
            return true;
        }

        return false;
    }

    internal static int PutConnectionTimeout(nint uia2Ptr, uint timeoutMs)
    {
        if (uia2Ptr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)uia2Ptr;
        delegate* unmanaged[Stdcall]<nint, uint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint, int>)vtable[61];
        return fn(uia2Ptr, timeoutMs);
    }

    internal static int PutTransactionTimeout(nint uia2Ptr, uint timeoutMs)
    {
        if (uia2Ptr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)uia2Ptr;
        delegate* unmanaged[Stdcall]<nint, uint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, uint, int>)vtable[63];
        return fn(uia2Ptr, timeoutMs);
    }

    internal static int GetControlViewCondition(nint uiaPtr, out nint conditionPtr)
    {
        conditionPtr = nint.Zero;
        if (uiaPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)uiaPtr;
        delegate* unmanaged[Stdcall]<nint, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtable[18];

        nint raw = nint.Zero;
        int hr = fn(uiaPtr, &raw);
        if (hr >= 0 && raw != nint.Zero)
        {
            OnComObjectAcquired();
            conditionPtr = raw;
        }

        return hr;
    }

    internal static int CreateCacheRequest(nint uiaPtr, out nint cacheRequestPtr)
    {
        cacheRequestPtr = nint.Zero;
        if (uiaPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)uiaPtr;
        delegate* unmanaged[Stdcall]<nint, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtable[20];

        nint raw = nint.Zero;
        int hr = fn(uiaPtr, &raw);
        if (hr >= 0 && raw != nint.Zero)
        {
            OnComObjectAcquired();
            cacheRequestPtr = raw;
        }

        return hr;
    }

    internal static int CacheRequestAddProperty(nint cacheRequestPtr, int propertyId)
    {
        if (cacheRequestPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)cacheRequestPtr;
        delegate* unmanaged[Stdcall]<nint, int, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int, int>)vtable[3];
        return fn(cacheRequestPtr, propertyId);
    }

    internal static int CacheRequestPutTreeScope(nint cacheRequestPtr, int treeScope)
    {
        if (cacheRequestPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)cacheRequestPtr;
        delegate* unmanaged[Stdcall]<nint, int, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int, int>)vtable[7];
        return fn(cacheRequestPtr, treeScope);
    }

    internal static int ElementFromHandleBuildCache(
        nint uiaPtr,
        nint hwnd,
        nint cacheRequestPtr,
        out nint elementPtr)
    {
        elementPtr = nint.Zero;
        if (uiaPtr == nint.Zero || hwnd == nint.Zero || cacheRequestPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)uiaPtr;
        delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)vtable[10];

        nint raw = nint.Zero;
        int hr = fn(uiaPtr, hwnd, cacheRequestPtr, &raw);
        if (hr >= 0 && raw != nint.Zero)
        {
            OnComObjectAcquired();
            elementPtr = raw;
        }

        return hr;
    }

    internal static int ElementFindAllBuildCache(
        nint elementPtr,
        int treeScope,
        nint conditionPtr,
        nint cacheRequestPtr,
        out nint elementArrayPtr)
    {
        elementArrayPtr = nint.Zero;
        if (elementPtr == nint.Zero || conditionPtr == nint.Zero || cacheRequestPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)elementPtr;
        delegate* unmanaged[Stdcall]<nint, int, nint, nint, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int, nint, nint, nint*, int>)vtable[8];

        nint raw = nint.Zero;
        int hr = fn(elementPtr, treeScope, conditionPtr, cacheRequestPtr, &raw);
        if (hr >= 0 && raw != nint.Zero)
        {
            OnComObjectAcquired();
            elementArrayPtr = raw;
        }

        return hr;
    }

    internal static int ElementGetCachedControlType(nint elementPtr, out int controlType)
    {
        controlType = 0;
        if (elementPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)elementPtr;
        delegate* unmanaged[Stdcall]<nint, int*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int*, int>)vtable[53];
        int value = 0;
        int hr = fn(elementPtr, &value);
        if (hr >= 0)
        {
            controlType = value;
        }

        return hr;
    }

    internal static int ElementGetCachedIsOffscreen(nint elementPtr, out bool isOffscreen)
    {
        isOffscreen = false;
        if (elementPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)elementPtr;
        delegate* unmanaged[Stdcall]<nint, int*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int*, int>)vtable[70];
        int value = 0;
        int hr = fn(elementPtr, &value);
        if (hr >= 0)
        {
            isOffscreen = value != 0;
        }

        return hr;
    }

    internal static int ElementGetCachedBoundingRectangle(nint elementPtr, out NativeRect rect)
    {
        rect = default;
        if (elementPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)elementPtr;
        delegate* unmanaged[Stdcall]<nint, NativeRect*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, NativeRect*, int>)vtable[75];
        NativeRect raw = default;
        int hr = fn(elementPtr, &raw);
        if (hr >= 0)
        {
            rect = raw;
        }

        return hr;
    }

    internal static int ElementArrayGetLength(nint arrayPtr, out int length)
    {
        length = 0;
        if (arrayPtr == nint.Zero)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)arrayPtr;
        delegate* unmanaged[Stdcall]<nint, int*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int*, int>)vtable[3];
        int value = 0;
        int hr = fn(arrayPtr, &value);
        if (hr >= 0)
        {
            length = value;
        }

        return hr;
    }

    internal static int ElementArrayGetElement(nint arrayPtr, int index, out nint elementPtr)
    {
        elementPtr = nint.Zero;
        if (arrayPtr == nint.Zero || index < 0)
        {
            return HResultInvalidArg;
        }

        nint* vtable = *(nint**)arrayPtr;
        delegate* unmanaged[Stdcall]<nint, int, nint*, int> fn =
            (delegate* unmanaged[Stdcall]<nint, int, nint*, int>)vtable[4];

        nint raw = nint.Zero;
        int hr = fn(arrayPtr, index, &raw);
        if (hr >= 0 && raw != nint.Zero)
        {
            OnComObjectAcquired();
            elementPtr = raw;
        }

        return hr;
    }

    internal static void Release(ref nint comPtr)
    {
        nint current = Interlocked.Exchange(ref comPtr, nint.Zero);
        if (current != nint.Zero)
        {
            nint* vtable = *(nint**)current;
            delegate* unmanaged[Stdcall]<nint, uint> release =
                (delegate* unmanaged[Stdcall]<nint, uint>)vtable[2];
            _ = release(current);
            Interlocked.Decrement(ref _liveComObjects);
        }
    }

    private static void OnComObjectAcquired()
    {
        Interlocked.Increment(ref _liveComObjects);
    }
}
