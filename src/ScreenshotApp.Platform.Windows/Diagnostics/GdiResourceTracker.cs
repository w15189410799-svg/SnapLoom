namespace ScreenshotApp.Platform.Windows.Diagnostics;

/// <summary>
/// 追踪当前存活的 GDI DIBSection 句柄数量，用于验收退出截图会话后 LiveDIBs 严格归零。
/// </summary>
public static class GdiResourceTracker
{
    private static int _liveDibs;
    private static long _totalAllocatedDibs;
    private static long _totalDisposedDibs;
    private static long _failedDibDeletes;

    public static int LiveDIBs => Volatile.Read(ref _liveDibs);

    public static long TotalAllocatedDIBs => Interlocked.Read(ref _totalAllocatedDibs);

    public static long TotalDisposedDIBs => Interlocked.Read(ref _totalDisposedDibs);

    public static long FailedDibDeletes => Interlocked.Read(ref _failedDibDeletes);

    internal static void OnDibAllocated()
    {
        Interlocked.Increment(ref _liveDibs);
        Interlocked.Increment(ref _totalAllocatedDibs);
    }

    internal static void OnDibDisposed()
    {
        Interlocked.Decrement(ref _liveDibs);
        Interlocked.Increment(ref _totalDisposedDibs);
    }

    internal static void OnDibDeleteFailed()
    {
        Interlocked.Increment(ref _failedDibDeletes);
    }
}
