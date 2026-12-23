using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Windows;

internal readonly record struct ChildWindowCandidate(
    nint Handle,
    string ClassName,
    PixelRect Bounds);

/// <summary>
/// Win32 子窗穿透路由与高价值渲染宿主排序辅助：
/// 明确跳过 Chromium/Electron 合成占位窗 <c>Intermediate D3D Window</c>，
/// 优先路由至 <c>Chrome_RenderWidgetHostHWND</c>、<c>CoreWindow</c>、<c>DirectUIHWND</c> 等宿主子窗。
/// </summary>
internal static unsafe class Win32SubRegionChildRouting
{
    public const string IgnoredIntermediateD3DClassName = "Intermediate D3D Window";
    public const int HighPriorityThreshold = 60;
    private const int MinChildExtentPixels = 12;
    private const int MaxEnumeratedChildren = 256;

    public static bool IsIgnoredChildClass(string? className)
    {
        return string.Equals(className, IgnoredIntermediateD3DClassName, StringComparison.OrdinalIgnoreCase);
    }

    public static int GetClassPriority(string? className)
    {
        if (string.IsNullOrWhiteSpace(className) || IsIgnoredChildClass(className))
        {
            return -1;
        }

        if (string.Equals(className, "Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        if (string.Equals(className, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
        {
            return 90;
        }

        if (string.Equals(className, "DirectUIHWND", StringComparison.OrdinalIgnoreCase))
        {
            return 80;
        }

        if (string.Equals(className, "SHELLDLL_DefView", StringComparison.OrdinalIgnoreCase))
        {
            return 70;
        }

        if (string.Equals(className, "SysListView32", StringComparison.OrdinalIgnoreCase))
        {
            return 60;
        }

        return 10;
    }

    public static IReadOnlyList<ChildWindowCandidate> SelectOrderedProbeRootsAtPoint(
        IReadOnlyList<ChildWindowCandidate> childWindows,
        PixelRect parentVisibleBounds,
        int physicalX,
        int physicalY)
    {
        if (childWindows.Count == 0 || parentVisibleBounds.IsEmpty)
        {
            return [];
        }

        List<(ChildWindowCandidate Candidate, int Priority, long Area)> matches = [];
        for (int i = 0; i < childWindows.Count; i++)
        {
            ChildWindowCandidate child = childWindows[i];
            int priority = GetClassPriority(child.ClassName);
            if (priority < 0)
            {
                continue;
            }

            PixelRect clipped = WindowCandidateFilter.ClampRect(child.Bounds, parentVisibleBounds);
            if (clipped.Width < MinChildExtentPixels ||
                clipped.Height < MinChildExtentPixels ||
                !ContainsPoint(clipped, physicalX, physicalY))
            {
                continue;
            }

            long area = (long)clipped.Width * clipped.Height;
            matches.Add((child with { Bounds = clipped }, priority, area));
        }

        if (matches.Count <= 1)
        {
            return matches.Count == 1 ? [matches[0].Candidate] : [];
        }

        matches.Sort(static (a, b) =>
        {
            int byPriority = b.Priority.CompareTo(a.Priority);
            return byPriority != 0 ? byPriority : a.Area.CompareTo(b.Area);
        });

        ChildWindowCandidate[] ordered = new ChildWindowCandidate[matches.Count];
        for (int i = 0; i < matches.Count; i++)
        {
            ordered[i] = matches[i].Candidate;
        }

        return ordered;
    }

    public static IReadOnlyList<PixelRect> CollectFallbackChildBoundsAtPoint(
        IReadOnlyList<ChildWindowCandidate> childWindows,
        PixelRect parentVisibleBounds,
        int physicalX,
        int physicalY)
    {
        if (childWindows.Count == 0 || parentVisibleBounds.IsEmpty)
        {
            return [];
        }

        List<PixelRect> bounds = [];
        for (int i = 0; i < childWindows.Count; i++)
        {
            ChildWindowCandidate child = childWindows[i];
            if (IsIgnoredChildClass(child.ClassName))
            {
                continue;
            }

            PixelRect clipped = WindowCandidateFilter.ClampRect(child.Bounds, parentVisibleBounds);
            if (clipped.Width < MinChildExtentPixels ||
                clipped.Height < MinChildExtentPixels ||
                !ContainsPoint(clipped, physicalX, physicalY))
            {
                continue;
            }

            bounds.Add(clipped);
        }

        if (bounds.Count > 1)
        {
            bounds.Sort(static (a, b) => ((long)a.Width * a.Height).CompareTo((long)b.Width * b.Height));
        }

        return bounds;
    }

    public static IReadOnlyList<ChildWindowCandidate> EnumerateVisibleChildWindows(
        nint parentHwnd,
        PixelRect clipBounds)
    {
        if (parentHwnd == nint.Zero || clipBounds.IsEmpty || !NativeMethods.IsWindow(parentHwnd))
        {
            return [];
        }

        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        ChildEnumContext context = new(clipBounds);
        GCHandle handle = GCHandle.Alloc(context);
        try
        {
            _ = NativeMethods.EnumChildWindows(parentHwnd, &EnumChildCallback, GCHandle.ToIntPtr(handle));
            return context.Results;
        }
        finally
        {
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumChildCallback(nint childHwnd, nint lParam)
    {
        try
        {
            GCHandle handle = GCHandle.FromIntPtr(lParam);
            if (handle.Target is not ChildEnumContext context)
            {
                return 0;
            }

            if (context.Results.Count >= MaxEnumeratedChildren)
            {
                return 0;
            }

            if (!NativeMethods.IsWindowVisible(childHwnd))
            {
                return 1;
            }

            char* buffer = stackalloc char[128];
            int length = NativeMethods.GetClassNameW(childHwnd, buffer, 128);
            string className = length > 0 ? new string(buffer, 0, length) : string.Empty;
            if (IsIgnoredChildClass(className))
            {
                return 1;
            }

            if (!NativeMethods.GetWindowRect(childHwnd, out NativeRect rawRect))
            {
                return 1;
            }

            PixelRect clipped = WindowCandidateFilter.ClampRect(rawRect.ToPixelRect(), context.ClipBounds);
            if (clipped.Width >= MinChildExtentPixels && clipped.Height >= MinChildExtentPixels)
            {
                context.Results.Add(new ChildWindowCandidate(childHwnd, className, clipped));
            }

            return 1;
        }
        catch
        {
            return 0;
        }
    }

    private static bool ContainsPoint(PixelRect rect, int x, int y)
    {
        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }

    private sealed class ChildEnumContext(PixelRect clipBounds)
    {
        public PixelRect ClipBounds { get; } = clipBounds;

        public List<ChildWindowCandidate> Results { get; } = [];
    }
}

/// <summary>
/// 基于零 NuGet 纯 COM <c>IUIAutomation2</c> 的无状态子区域探测器工厂。
/// 本身不持有任何线程或 COM 对象；仅在截屏会话活跃期创建 <see cref="Win32SubRegionProbeSession"/>。
/// </summary>
public sealed class Win32SubRegionDetector : ISubRegionDetector
{
    private readonly Win32WindowDetector _windowDetector;

    public Win32SubRegionDetector()
        : this(new Win32WindowDetector())
    {
    }

    public Win32SubRegionDetector(Win32WindowDetector windowDetector)
    {
        ArgumentNullException.ThrowIfNull(windowDetector);
        _windowDetector = windowDetector;
    }

    public IReadOnlyList<WindowProbeTarget> CaptureProbeTargets()
    {
        return _windowDetector.GetProbeableWindowTargets();
    }

    public ISubRegionProbeSession CreateSession(IReadOnlyList<WindowProbeTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return new Win32SubRegionProbeSession(targets);
    }
}
