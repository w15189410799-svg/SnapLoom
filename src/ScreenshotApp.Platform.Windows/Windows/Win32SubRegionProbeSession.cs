using System.Diagnostics;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Windows;

/// <summary>
/// 截屏会话级后台 MTA 子区域探测会话：
/// - 单槽最新位置覆盖合并，高速扫鼠标绝不排队积压；
/// - 80ms 单次探测墙钟预算 + 最大深度 14 + 单层上限 150 + 200ms COM 超时，杜绝拖死；
/// - 退出会话即停止线程、释放全部 COM 指针并 <c>CoUninitialize()</c>，静默 0.00 MB / 0 泄漏。
/// </summary>
internal sealed class Win32SubRegionProbeSession : ISubRegionProbeSession
{
    internal const int ProbeTimeBudgetMs = 80;
    internal const int MaxProbeDepth = 14;
    internal const int MaxChildrenPerLevel = 150;
    private const int MinRegionExtentPixels = 12;
    private const int DisposeJoinTimeoutMs = 300;
    private const int MaxCachedEntriesPerWindow = 64;
    private const int CompactLeafMaxWidth = 240;
    private const int CompactLeafMaxHeight = 80;
    private const int MicroMoveCacheRadiusPixels = 4;
    private const int UiaDocumentControlTypeId = 50030;

    private readonly IReadOnlyList<WindowProbeTarget> _targets;
    private readonly object _slotLock = new();
    private readonly Thread _workerThread;
    private readonly Dictionary<nint, IReadOnlyList<ChildWindowCandidate>> _childWindowsCache = [];
    private readonly Dictionary<nint, List<CachedProbeEntry>> _probeCache = [];

    private bool _hasPendingRequest;
    private int _pendingX;
    private int _pendingY;
    private Action<SubRegionProbeResult>? _pendingCallback;
    private int _requestVersion;
    private int _disposed;

    public Win32SubRegionProbeSession(IReadOnlyList<WindowProbeTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _targets = targets;

        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "SnapLoom.SubRegionProbe"
        };
        _workerThread.Start();
    }

    internal bool IsWorkerThreadAlive => _workerThread.IsAlive;

    public void RequestProbe(int physicalX, int physicalY, Action<SubRegionProbeResult> onResult)
    {
        ArgumentNullException.ThrowIfNull(onResult);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        lock (_slotLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _pendingX = physicalX;
            _pendingY = physicalY;
            _pendingCallback = onResult;
            _hasPendingRequest = true;
            _ = Interlocked.Increment(ref _requestVersion);
            Monitor.Pulse(_slotLock);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_slotLock)
        {
            _hasPendingRequest = false;
            _pendingCallback = null;
            _ = Interlocked.Increment(ref _requestVersion);
            Monitor.PulseAll(_slotLock);
        }

        _ = _workerThread.Join(DisposeJoinTimeoutMs);
    }

    private bool TryWaitForNextRequest(
        out int physicalX,
        out int physicalY,
        out Action<SubRegionProbeResult>? callback,
        out int version)
    {
        lock (_slotLock)
        {
            while (!_hasPendingRequest && Volatile.Read(ref _disposed) == 0)
            {
                _ = Monitor.Wait(_slotLock);
            }

            if (Volatile.Read(ref _disposed) != 0 || !_hasPendingRequest)
            {
                physicalX = 0;
                physicalY = 0;
                callback = null;
                version = 0;
                return false;
            }

            physicalX = _pendingX;
            physicalY = _pendingY;
            callback = _pendingCallback;
            version = Volatile.Read(ref _requestVersion);
            _hasPendingRequest = false;
            _pendingCallback = null;
            return true;
        }
    }

    private bool IsSupersededOrDisposed(int activeVersion)
    {
        return Volatile.Read(ref _disposed) != 0 ||
               Volatile.Read(ref _requestVersion) != activeVersion;
    }

    private void WorkerLoop()
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        int coInitHr = Win32UiaInterop.CoInitializeEx(nint.Zero, Win32UiaInterop.CoInitMultithreaded);
        bool shouldCoUninit = coInitHr >= 0;

        nint uiaPtr = nint.Zero;
        nint controlViewCondPtr = nint.Zero;
        nint cacheRequestPtr = nint.Zero;

        try
        {
            if (Win32UiaInterop.TryCreateAutomation(out uiaPtr, out _))
            {
                _ = Win32UiaInterop.GetControlViewCondition(uiaPtr, out controlViewCondPtr);
                if (Win32UiaInterop.CreateCacheRequest(uiaPtr, out cacheRequestPtr) >= 0 &&
                    cacheRequestPtr != nint.Zero)
                {
                    _ = Win32UiaInterop.CacheRequestAddProperty(cacheRequestPtr, Win32UiaInterop.PropertyIdBoundingRectangle);
                    _ = Win32UiaInterop.CacheRequestAddProperty(cacheRequestPtr, Win32UiaInterop.PropertyIdControlType);
                    _ = Win32UiaInterop.CacheRequestAddProperty(cacheRequestPtr, Win32UiaInterop.PropertyIdIsOffscreen);
                    _ = Win32UiaInterop.CacheRequestPutTreeScope(cacheRequestPtr, Win32UiaInterop.TreeScopeElement);
                }
            }

            while (TryWaitForNextRequest(out int x, out int y, out Action<SubRegionProbeResult>? callback, out int version))
            {
                SubRegionProbeResult? result = null;
                try
                {
                    result = ProbeAt(x, y, version, uiaPtr, controlViewCondPtr, cacheRequestPtr);
                }
                catch
                {
                    // 单次跨进程 COM 探测异常不得中断会话线程或泄漏资源。
                }

                if (result is not null &&
                    callback is not null &&
                    !IsSupersededOrDisposed(version))
                {
                    try
                    {
                        callback(result);
                    }
                    catch
                    {
                        // 外部回调异常不得影响 COM 指针释放。
                    }
                }
            }
        }
        finally
        {
            _childWindowsCache.Clear();
            _probeCache.Clear();
            Win32UiaInterop.Release(ref cacheRequestPtr);
            Win32UiaInterop.Release(ref controlViewCondPtr);
            Win32UiaInterop.Release(ref uiaPtr);

            if (shouldCoUninit)
            {
                Win32UiaInterop.CoUninitialize();
            }
        }
    }

    private SubRegionProbeResult? ProbeAt(
        int physicalX,
        int physicalY,
        int version,
        nint uiaPtr,
        nint controlViewCondPtr,
        nint cacheRequestPtr)
    {
        WindowProbeTarget? target = FindTargetAtPoint(physicalX, physicalY);
        if (target is null)
        {
            return new SubRegionProbeResult(physicalX, physicalY, PixelRect.Empty, IsFullscreenWindow: false, HierarchyRects: []);
        }

        if (TryGetCachedHierarchy(target.WindowHandle, physicalX, physicalY, out IReadOnlyList<PixelRect>? cached))
        {
            return new SubRegionProbeResult(
                physicalX,
                physicalY,
                target.VisibleBounds,
                target.IsFullscreenWindow,
                cached);
        }

        if (!_childWindowsCache.TryGetValue(target.WindowHandle, out IReadOnlyList<ChildWindowCandidate>? childWindows))
        {
            childWindows = Win32SubRegionChildRouting.EnumerateVisibleChildWindows(target.WindowHandle, target.VisibleBounds);
            _childWindowsCache[target.WindowHandle] = childWindows;
        }

        IReadOnlyList<ChildWindowCandidate> orderedChildRoots =
            Win32SubRegionChildRouting.SelectOrderedProbeRootsAtPoint(childWindows, target.VisibleBounds, physicalX, physicalY);
        IReadOnlyList<PixelRect> fallbackChildBounds =
            Win32SubRegionChildRouting.CollectFallbackChildBoundsAtPoint(childWindows, target.VisibleBounds, physicalX, physicalY);

        List<PixelRect> bestTopDown = [];
        bool reachedNaturalLeaf = false;
        bool bestResultCanCache = false;
        bool anyBudgetExceeded = false;
        bool anyProbeFailed = false;

        if (uiaPtr != nint.Zero && controlViewCondPtr != nint.Zero && cacheRequestPtr != nint.Zero)
        {
            Stopwatch budget = Stopwatch.StartNew();
            List<nint> rootHandles = BuildProbeHandleOrder(target.WindowHandle, orderedChildRoots);

            for (int i = 0; i < rootHandles.Count; i++)
            {
                if (IsSupersededOrDisposed(version))
                {
                    return null;
                }

                if (budget.ElapsedMilliseconds >= ProbeTimeBudgetMs)
                {
                    anyBudgetExceeded = true;
                    break;
                }

                List<PixelRect> probed = ProbeUiaFromHandle(
                    uiaPtr,
                    controlViewCondPtr,
                    cacheRequestPtr,
                    rootHandles[i],
                    target.VisibleBounds,
                    physicalX,
                    physicalY,
                    version,
                    budget,
                    out bool leaf,
                    out bool budgetExceeded,
                    out bool probeFailed);

                if (budgetExceeded)
                {
                    anyBudgetExceeded = true;
                }

                if (probeFailed)
                {
                    anyProbeFailed = true;
                }

                if (probed.Count > bestTopDown.Count)
                {
                    bestTopDown = probed;
                    reachedNaturalLeaf = leaf;
                    bestResultCanCache = !budgetExceeded && !probeFailed;
                }

                if (bestTopDown.Count >= 2)
                {
                    break;
                }
            }
        }

        if (IsSupersededOrDisposed(version))
        {
            return null;
        }

        List<PixelRect> hierarchy = BuildMergedHierarchy(bestTopDown, fallbackChildBounds);

        bool canCache = bestTopDown.Count > 0
            ? bestResultCanCache
            : (!anyBudgetExceeded && !anyProbeFailed);
        if (canCache)
        {
            CacheProbeResult(target.WindowHandle, physicalX, physicalY, hierarchy, reachedNaturalLeaf);
        }

        return new SubRegionProbeResult(
            physicalX,
            physicalY,
            target.VisibleBounds,
            target.IsFullscreenWindow,
            hierarchy);
    }

    private List<PixelRect> ProbeUiaFromHandle(
        nint uiaPtr,
        nint controlViewCondPtr,
        nint cacheRequestPtr,
        nint hwnd,
        PixelRect windowVisibleBounds,
        int physicalX,
        int physicalY,
        int version,
        Stopwatch budget,
        out bool reachedNaturalLeaf,
        out bool budgetExceeded,
        out bool probeFailed)
    {
        List<PixelRect> topDown = [];
        reachedNaturalLeaf = false;
        budgetExceeded = false;
        probeFailed = false;

        nint currentElement = nint.Zero;
        try
        {
            int rootHr = Win32UiaInterop.ElementFromHandleBuildCache(uiaPtr, hwnd, cacheRequestPtr, out currentElement);
            if (rootHr < 0 || currentElement == nint.Zero)
            {
                probeFailed = rootHr < 0;
                return topDown;
            }

            if (TryReadValidBounds(currentElement, windowVisibleBounds, physicalX, physicalY, out PixelRect rootRect))
            {
                topDown.Add(rootRect);
            }

            for (int depth = 0; depth < MaxProbeDepth; depth++)
            {
                if (IsSupersededOrDisposed(version) || budget.ElapsedMilliseconds >= ProbeTimeBudgetMs)
                {
                    budgetExceeded = true;
                    break;
                }

                nint childrenArray = nint.Zero;
                nint bestChild = nint.Zero;
                try
                {
                    int findHr = Win32UiaInterop.ElementFindAllBuildCache(
                        currentElement,
                        Win32UiaInterop.TreeScopeChildren,
                        controlViewCondPtr,
                        cacheRequestPtr,
                        out childrenArray);
                    if (findHr < 0)
                    {
                        probeFailed = true;
                        break;
                    }

                    if (childrenArray == nint.Zero)
                    {
                        reachedNaturalLeaf = true;
                        break;
                    }

                    int lengthHr = Win32UiaInterop.ElementArrayGetLength(childrenArray, out int count);
                    if (lengthHr < 0)
                    {
                        probeFailed = true;
                        break;
                    }

                    if (count <= 0)
                    {
                        reachedNaturalLeaf = true;
                        break;
                    }

                    int scanCount = Math.Min(count, MaxChildrenPerLevel);
                    long bestArea = long.MaxValue;
                    bool bestIsDocument = false;
                    PixelRect bestRect = PixelRect.Empty;

                    for (int i = 0; i < scanCount; i++)
                    {
                        if (IsSupersededOrDisposed(version) || budget.ElapsedMilliseconds >= ProbeTimeBudgetMs)
                        {
                            budgetExceeded = true;
                            break;
                        }

                        nint child = nint.Zero;
                        try
                        {
                            if (Win32UiaInterop.ElementArrayGetElement(childrenArray, i, out child) < 0 ||
                                child == nint.Zero)
                            {
                                continue;
                            }

                            if (!TryReadValidBounds(child, windowVisibleBounds, physicalX, physicalY, out PixelRect clipped))
                            {
                                continue;
                            }

                            long area = (long)clipped.Width * clipped.Height;
                            bool isDocument = Win32UiaInterop.ElementGetCachedControlType(child, out int controlType) >= 0 &&
                                              controlType == UiaDocumentControlTypeId;
                            if (area < bestArea || (area == bestArea && isDocument && !bestIsDocument))
                            {
                                Win32UiaInterop.Release(ref bestChild);
                                bestChild = child;
                                child = nint.Zero;
                                bestArea = area;
                                bestIsDocument = isDocument;
                                bestRect = clipped;
                            }
                        }
                        finally
                        {
                            Win32UiaInterop.Release(ref child);
                        }
                    }

                    if (budgetExceeded || bestChild == nint.Zero)
                    {
                        reachedNaturalLeaf = EvaluateTerminalLeafStatus(
                            findHr,
                            lengthHr,
                            count,
                            scanCount,
                            budgetExceeded,
                            foundMatchingChild: bestChild != nint.Zero,
                            out bool terminalFailed);
                        if (terminalFailed)
                        {
                            probeFailed = true;
                        }

                        break;
                    }

                    topDown.Add(bestRect);
                    Win32UiaInterop.Release(ref currentElement);
                    currentElement = bestChild;
                    bestChild = nint.Zero;
                }
                finally
                {
                    Win32UiaInterop.Release(ref bestChild);
                    Win32UiaInterop.Release(ref childrenArray);
                }
            }
        }
        finally
        {
            Win32UiaInterop.Release(ref currentElement);
        }

        return topDown;
    }

    private static bool TryReadValidBounds(
        nint elementPtr,
        PixelRect windowVisibleBounds,
        int physicalX,
        int physicalY,
        out PixelRect clipped)
    {
        clipped = PixelRect.Empty;
        if (Win32UiaInterop.ElementGetCachedIsOffscreen(elementPtr, out bool isOffscreen) >= 0 && isOffscreen)
        {
            return false;
        }

        if (Win32UiaInterop.ElementGetCachedBoundingRectangle(elementPtr, out NativeRect rawRect) < 0)
        {
            return false;
        }

        PixelRect clamped = WindowCandidateFilter.ClampRect(rawRect.ToPixelRect(), windowVisibleBounds);
        if (clamped.Width < MinRegionExtentPixels ||
            clamped.Height < MinRegionExtentPixels ||
            !ContainsPoint(clamped, physicalX, physicalY))
        {
            return false;
        }

        clipped = clamped;
        return true;
    }

    private static List<nint> BuildProbeHandleOrder(
        nint topLevelHwnd,
        IReadOnlyList<ChildWindowCandidate> orderedChildRoots)
    {
        List<nint> handles = new(4);
        int highPriorityAdded = 0;

        for (int i = 0; i < orderedChildRoots.Count && highPriorityAdded < 2; i++)
        {
            ChildWindowCandidate child = orderedChildRoots[i];
            if (Win32SubRegionChildRouting.GetClassPriority(child.ClassName) >= Win32SubRegionChildRouting.HighPriorityThreshold &&
                child.Handle != nint.Zero &&
                child.Handle != topLevelHwnd &&
                !handles.Contains(child.Handle))
            {
                handles.Add(child.Handle);
                highPriorityAdded++;
            }
        }

        if (topLevelHwnd != nint.Zero && !handles.Contains(topLevelHwnd))
        {
            handles.Add(topLevelHwnd);
        }

        for (int i = 0; i < orderedChildRoots.Count; i++)
        {
            nint childHandle = orderedChildRoots[i].Handle;
            if (childHandle != nint.Zero && !handles.Contains(childHandle))
            {
                handles.Add(childHandle);
                break;
            }
        }

        return handles;
    }

    private WindowProbeTarget? FindTargetAtPoint(int physicalX, int physicalY)
    {
        for (int i = 0; i < _targets.Count; i++)
        {
            WindowProbeTarget target = _targets[i];
            if (!target.VisibleBounds.IsEmpty && ContainsPoint(target.VisibleBounds, physicalX, physicalY))
            {
                return target;
            }
        }

        return null;
    }

    private bool TryGetCachedHierarchy(
        nint windowHandle,
        int physicalX,
        int physicalY,
        out IReadOnlyList<PixelRect> cachedHierarchy)
    {
        cachedHierarchy = [];
        if (!_probeCache.TryGetValue(windowHandle, out List<CachedProbeEntry>? entries))
        {
            return false;
        }

        for (int i = entries.Count - 1; i >= 0; i--)
        {
            CachedProbeEntry entry = entries[i];
            if (MatchesCacheEntry(in entry, physicalX, physicalY))
            {
                cachedHierarchy = entry.Hierarchy;
                return true;
            }
        }

        return false;
    }

    internal static List<PixelRect> BuildMergedHierarchy(
        IReadOnlyList<PixelRect> bestTopDown,
        IReadOnlyList<PixelRect> fallbackChildBounds)
    {
        List<PixelRect> hierarchy = new(bestTopDown.Count + fallbackChildBounds.Count);
        for (int i = bestTopDown.Count - 1; i >= 0; i--)
        {
            hierarchy.Add(bestTopDown[i]);
        }

        for (int i = 0; i < fallbackChildBounds.Count; i++)
        {
            hierarchy.Add(fallbackChildBounds[i]);
        }

        if (hierarchy.Count > 1)
        {
            hierarchy.Sort(static (a, b) => ((long)a.Width * a.Height).CompareTo((long)b.Width * b.Height));
        }

        return hierarchy;
    }

    internal static bool EvaluateTerminalLeafStatus(
        int findHr,
        int lengthHr,
        int totalChildCount,
        int scannedChildCount,
        bool budgetExceeded,
        bool foundMatchingChild,
        out bool probeFailed)
    {
        probeFailed = findHr < 0 || lengthHr < 0;
        if (probeFailed || budgetExceeded || foundMatchingChild)
        {
            return false;
        }

        return totalChildCount <= 0 || scannedChildCount >= totalChildCount;
    }

    internal static CachedProbeEntry CreateCacheEntry(
        int physicalX,
        int physicalY,
        IReadOnlyList<PixelRect> hierarchy,
        bool reachedNaturalLeaf)
    {
        PixelRect innermost = PixelRect.Empty;
        long smallestArea = long.MaxValue;

        for (int i = 0; i < hierarchy.Count; i++)
        {
            PixelRect candidate = hierarchy[i];
            if (candidate.IsEmpty || !ContainsPoint(candidate, physicalX, physicalY))
            {
                continue;
            }

            long area = (long)candidate.Width * candidate.Height;
            if (area < smallestArea)
            {
                smallestArea = area;
                innermost = candidate;
            }
        }

        bool isCompactLeaf = reachedNaturalLeaf &&
                             !innermost.IsEmpty &&
                             innermost.Width <= CompactLeafMaxWidth &&
                             innermost.Height <= CompactLeafMaxHeight;

        return new CachedProbeEntry(physicalX, physicalY, innermost, isCompactLeaf, hierarchy);
    }

    internal static bool MatchesCacheEntry(in CachedProbeEntry entry, int physicalX, int physicalY)
    {
        bool nearQuery = Math.Abs(physicalX - entry.QueryX) <= MicroMoveCacheRadiusPixels &&
                         Math.Abs(physicalY - entry.QueryY) <= MicroMoveCacheRadiusPixels &&
                         (entry.InnermostRect.IsEmpty || ContainsPoint(entry.InnermostRect, physicalX, physicalY));
        bool insideCompactLeaf = entry.IsCompactNaturalLeaf &&
                                 !entry.InnermostRect.IsEmpty &&
                                 ContainsPoint(entry.InnermostRect, physicalX, physicalY);
        return nearQuery || insideCompactLeaf;
    }

    private void CacheProbeResult(
        nint windowHandle,
        int physicalX,
        int physicalY,
        List<PixelRect> hierarchy,
        bool reachedNaturalLeaf)
    {
        if (!_probeCache.TryGetValue(windowHandle, out List<CachedProbeEntry>? entries))
        {
            entries = [];
            _probeCache[windowHandle] = entries;
        }

        if (entries.Count >= MaxCachedEntriesPerWindow)
        {
            entries.RemoveAt(0);
        }

        entries.Add(CreateCacheEntry(physicalX, physicalY, hierarchy, reachedNaturalLeaf));
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }

    internal readonly record struct CachedProbeEntry(
        int QueryX,
        int QueryY,
        PixelRect InnermostRect,
        bool IsCompactNaturalLeaf,
        IReadOnlyList<PixelRect> Hierarchy);
}
