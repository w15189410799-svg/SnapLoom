namespace ScreenshotApp.Platform.Windows.Diagnostics;

/// <summary>
/// 媒体原生资源实时计数快照，用于诊断与验收退出录制后所有原生句柄严格归零。
/// </summary>
public readonly record struct MediaResourceSnapshot(
    int LiveD3D11Objects,
    int LiveDxgiObjects,
    int LiveMfObjects,
    int LiveWgcSessions,
    long TotalAllocatedD3D11Objects,
    long TotalReleasedD3D11Objects,
    long TotalAllocatedDxgiObjects,
    long TotalReleasedDxgiObjects,
    long TotalAllocatedMfObjects,
    long TotalReleasedMfObjects,
    long TotalAllocatedWgcSessions,
    long TotalReleasedWgcSessions,
    int LiveWasapiObjects = 0,
    long TotalAllocatedWasapiObjects = 0,
    long TotalReleasedWasapiObjects = 0)
{
    public bool HasAnyLiveResources =>
        LiveD3D11Objects != 0
        || LiveDxgiObjects != 0
        || LiveMfObjects != 0
        || LiveWgcSessions != 0
        || LiveWasapiObjects != 0;
}

/// <summary>
/// 原子追踪录制管线存活的 D3D11 / DXGI / MediaFoundation / WGC 原生资源数量，
/// 确保正常结束、取消及异常路径退出后全部归零。
/// </summary>
public static class MediaResourceTracker
{
    private static int _liveD3D11Objects;
    private static long _totalAllocatedD3D11Objects;
    private static long _totalReleasedD3D11Objects;

    private static int _liveDxgiObjects;
    private static long _totalAllocatedDxgiObjects;
    private static long _totalReleasedDxgiObjects;

    private static int _liveMfObjects;
    private static long _totalAllocatedMfObjects;
    private static long _totalReleasedMfObjects;

    private static int _liveWgcSessions;
    private static long _totalAllocatedWgcSessions;
    private static long _totalReleasedWgcSessions;

    private static int _liveWasapiObjects;
    private static long _totalAllocatedWasapiObjects;
    private static long _totalReleasedWasapiObjects;

    public static int LiveD3D11Objects => Volatile.Read(ref _liveD3D11Objects);

    public static int LiveDxgiObjects => Volatile.Read(ref _liveDxgiObjects);

    public static int LiveMfObjects => Volatile.Read(ref _liveMfObjects);

    public static int LiveWgcSessions => Volatile.Read(ref _liveWgcSessions);

    public static int LiveWasapiObjects => Volatile.Read(ref _liveWasapiObjects);

    public static bool HasAnyLiveResources =>
        LiveD3D11Objects != 0
        || LiveDxgiObjects != 0
        || LiveMfObjects != 0
        || LiveWgcSessions != 0
        || LiveWasapiObjects != 0;

    public static MediaResourceSnapshot CaptureSnapshot()
    {
        return new MediaResourceSnapshot(
            LiveD3D11Objects: Volatile.Read(ref _liveD3D11Objects),
            LiveDxgiObjects: Volatile.Read(ref _liveDxgiObjects),
            LiveMfObjects: Volatile.Read(ref _liveMfObjects),
            LiveWgcSessions: Volatile.Read(ref _liveWgcSessions),
            TotalAllocatedD3D11Objects: Interlocked.Read(ref _totalAllocatedD3D11Objects),
            TotalReleasedD3D11Objects: Interlocked.Read(ref _totalReleasedD3D11Objects),
            TotalAllocatedDxgiObjects: Interlocked.Read(ref _totalAllocatedDxgiObjects),
            TotalReleasedDxgiObjects: Interlocked.Read(ref _totalReleasedDxgiObjects),
            TotalAllocatedMfObjects: Interlocked.Read(ref _totalAllocatedMfObjects),
            TotalReleasedMfObjects: Interlocked.Read(ref _totalReleasedMfObjects),
            TotalAllocatedWgcSessions: Interlocked.Read(ref _totalAllocatedWgcSessions),
            TotalReleasedWgcSessions: Interlocked.Read(ref _totalReleasedWgcSessions),
            LiveWasapiObjects: Volatile.Read(ref _liveWasapiObjects),
            TotalAllocatedWasapiObjects: Interlocked.Read(ref _totalAllocatedWasapiObjects),
            TotalReleasedWasapiObjects: Interlocked.Read(ref _totalReleasedWasapiObjects));
    }

    internal static void OnD3D11ObjectAcquired()
    {
        Interlocked.Increment(ref _liveD3D11Objects);
        Interlocked.Increment(ref _totalAllocatedD3D11Objects);
    }

    internal static void OnD3D11ObjectReleased()
    {
        Interlocked.Decrement(ref _liveD3D11Objects);
        Interlocked.Increment(ref _totalReleasedD3D11Objects);
    }

    internal static void OnDxgiObjectAcquired()
    {
        Interlocked.Increment(ref _liveDxgiObjects);
        Interlocked.Increment(ref _totalAllocatedDxgiObjects);
    }

    internal static void OnDxgiObjectReleased()
    {
        Interlocked.Decrement(ref _liveDxgiObjects);
        Interlocked.Increment(ref _totalReleasedDxgiObjects);
    }

    internal static void OnMfObjectAcquired()
    {
        Interlocked.Increment(ref _liveMfObjects);
        Interlocked.Increment(ref _totalAllocatedMfObjects);
    }

    internal static void OnMfObjectReleased()
    {
        Interlocked.Decrement(ref _liveMfObjects);
        Interlocked.Increment(ref _totalReleasedMfObjects);
    }

    internal static void OnWgcSessionAcquired()
    {
        Interlocked.Increment(ref _liveWgcSessions);
        Interlocked.Increment(ref _totalAllocatedWgcSessions);
    }

    internal static void OnWgcSessionReleased()
    {
        Interlocked.Decrement(ref _liveWgcSessions);
        Interlocked.Increment(ref _totalReleasedWgcSessions);
    }

    internal static void OnWasapiObjectAcquired()
    {
        Interlocked.Increment(ref _liveWasapiObjects);
        Interlocked.Increment(ref _totalAllocatedWasapiObjects);
    }

    internal static void OnWasapiObjectReleased()
    {
        Interlocked.Decrement(ref _liveWasapiObjects);
        Interlocked.Increment(ref _totalReleasedWasapiObjects);
    }
}
