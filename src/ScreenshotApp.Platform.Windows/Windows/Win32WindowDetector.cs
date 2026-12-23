using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;
using ScreenshotApp.Platform.Windows.Monitors;

namespace ScreenshotApp.Platform.Windows.Windows;

internal enum WindowCandidateDecision
{
    Skip,
    Accept,
    StopEnumeration
}

internal readonly record struct WindowCandidateMetadata(
    uint ProcessId,
    string ClassName,
    bool IsVisible,
    bool IsIconic,
    bool IsCloaked,
    uint ExStyle,
    bool IsFullyTransparentLayered,
    PixelRect Bounds,
    bool HasDesktopDefView = false,
    nint WindowHandle = 0);

internal static class WindowCandidateFilter
{
    private const uint NonOpaqueOrAuxiliaryExStyles =
        NativeMethods.WsExLayered |
        NativeMethods.WsExTransparent |
        NativeMethods.WsExNoActivate |
        NativeMethods.WsExToolWindow;

    private static readonly HashSet<string> TaskbarClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd"
    };

    private static readonly HashSet<string> IgnoredShellClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "DummyDWMListenerWindow",
        "EdgeUiInputTopWndClass",
        "MSCTFIME UI",
        "Default IME",
        "Shell_InputSwitchTopLevelWindow",
        "ForegroundStaging",
        "Shell_LightDismissOverlay",
        "Shell_Dim",
        "Windows.Internal.Shell.TabProxyWindow"
    };

    public static bool IsTaskbarClass(string className)
    {
        return TaskbarClassNames.Contains(className);
    }

    public static bool IsDesktopHost(in WindowCandidateMetadata candidate)
    {
        if (!candidate.IsVisible || candidate.IsIconic || candidate.IsCloaked)
        {
            return false;
        }

        if (string.Equals(candidate.ClassName, "Progman", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return candidate.HasDesktopDefView &&
               string.Equals(candidate.ClassName, "WorkerW", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryAcceptCandidate(
        in WindowCandidateMetadata candidate,
        uint excludedProcessId,
        PixelRect virtualScreenBounds,
        out PixelRect acceptedBounds)
    {
        return EvaluateCandidate(
            in candidate,
            excludedProcessId,
            virtualScreenBounds,
            monitors: [],
            out acceptedBounds) == WindowCandidateDecision.Accept;
    }

    public static WindowCandidateDecision EvaluateCandidate(
        in WindowCandidateMetadata candidate,
        uint excludedProcessId,
        PixelRect virtualScreenBounds,
        IReadOnlyList<MonitorInfo> monitors,
        out PixelRect acceptedBounds)
    {
        acceptedBounds = PixelRect.Empty;

        if (!candidate.IsVisible || candidate.IsIconic || candidate.IsCloaked)
        {
            return WindowCandidateDecision.Skip;
        }

        if (IsDesktopHost(in candidate))
        {
            // EnumWindows 按 Z-order 自顶向下枚举；到达桌面宿主（Progman 或含 SHELLDLL_DefView 的 WorkerW）
            // 后下方仅剩壁纸层/桌面渲染层，立即停止枚举以兼容各类动态壁纸窗口。
            return WindowCandidateDecision.StopEnumeration;
        }

        if (excludedProcessId != 0 && candidate.ProcessId == excludedProcessId)
        {
            return WindowCandidateDecision.Skip;
        }

        if (candidate.IsFullyTransparentLayered)
        {
            return WindowCandidateDecision.Skip;
        }

        if (IgnoredShellClassNames.Contains(candidate.ClassName))
        {
            return WindowCandidateDecision.Skip;
        }

        bool isTaskbar = IsTaskbarClass(candidate.ClassName);
        if (!isTaskbar)
        {
            bool isClickThroughOverlay = (candidate.ExStyle & NativeMethods.WsExTransparent) != 0 &&
                ((candidate.ExStyle & NativeMethods.WsExLayered) != 0 || (candidate.ExStyle & NativeMethods.WsExNoActivate) != 0);

            if (isClickThroughOverlay)
            {
                return WindowCandidateDecision.Skip;
            }
        }

        PixelRect clamped = ClampRect(candidate.Bounds, virtualScreenBounds);
        if (clamped.Width <= 1 || clamped.Height <= 1)
        {
            return WindowCandidateDecision.Skip;
        }

        if (!isTaskbar && IsFullscreenOrDesktopWallpaperOverlay(clamped, candidate.ExStyle, virtualScreenBounds, monitors))
        {
            return WindowCandidateDecision.Skip;
        }

        acceptedBounds = clamped;
        return WindowCandidateDecision.Accept;
    }

    private static bool IsFullscreenOrDesktopWallpaperOverlay(
        PixelRect clampedBounds,
        uint exStyle,
        PixelRect virtualScreenBounds,
        IReadOnlyList<MonitorInfo> monitors)
    {
        if (CoversRect(clampedBounds, virtualScreenBounds))
        {
            return true;
        }

        bool isNonActivatableOrToolWindow = (exStyle & (NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow)) != 0;
        foreach (MonitorInfo monitor in monitors)
        {
            if (!monitor.PhysicalBounds.IsEmpty && CoversRect(clampedBounds, monitor.PhysicalBounds))
            {
                return true;
            }

            if (isNonActivatableOrToolWindow &&
                !monitor.WorkAreaBounds.IsEmpty &&
                CoversRect(clampedBounds, monitor.WorkAreaBounds))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryGetOpaqueFullscreenOcclusionBounds(
        in WindowCandidateMetadata candidate,
        uint excludedProcessId,
        PixelRect virtualScreenBounds,
        IReadOnlyList<MonitorInfo> monitors,
        out PixelRect occluderBounds)
    {
        occluderBounds = PixelRect.Empty;

        if (!candidate.IsVisible || candidate.IsIconic || candidate.IsCloaked)
        {
            return false;
        }

        if (excludedProcessId != 0 && candidate.ProcessId == excludedProcessId)
        {
            return false;
        }

        if (candidate.IsFullyTransparentLayered ||
            IgnoredShellClassNames.Contains(candidate.ClassName) ||
            IsTaskbarClass(candidate.ClassName))
        {
            return false;
        }

        // 透明/分层/无激活/工具辅助覆盖窗不建立不透明遮挡，避免误杀后层可见应用窗。
        if ((candidate.ExStyle & NonOpaqueOrAuxiliaryExStyles) != 0)
        {
            return false;
        }

        PixelRect clamped = ClampRect(candidate.Bounds, virtualScreenBounds);
        if (clamped.Width <= 1 || clamped.Height <= 1)
        {
            return false;
        }

        if (CoversRect(clamped, virtualScreenBounds))
        {
            occluderBounds = clamped;
            return true;
        }

        foreach (MonitorInfo monitor in monitors)
        {
            if (!monitor.PhysicalBounds.IsEmpty && CoversRect(clamped, monitor.PhysicalBounds))
            {
                occluderBounds = clamped;
                return true;
            }
        }

        return false;
    }

    public static bool CoversRect(PixelRect candidate, PixelRect target)
    {
        return !candidate.IsEmpty &&
               !target.IsEmpty &&
               candidate.Left <= target.Left &&
               candidate.Top <= target.Top &&
               candidate.Right >= target.Right &&
               candidate.Bottom >= target.Bottom;
    }

    public static PixelRect ClampRect(PixelRect rect, PixelRect container)
    {
        if (rect.IsEmpty || container.IsEmpty)
        {
            return PixelRect.Empty;
        }

        int left = Math.Max(rect.Left, container.Left);
        int top = Math.Max(rect.Top, container.Top);
        int right = Math.Min(rect.Right, container.Right);
        int bottom = Math.Min(rect.Bottom, container.Bottom);

        if (right <= left || bottom <= top)
        {
            return PixelRect.Empty;
        }

        return new PixelRect(left, top, right - left, bottom - top);
    }
}

internal sealed class WindowCandidateCollector
{
    private readonly uint _excludedProcessId;
    private readonly PixelRect _virtualBounds;
    private readonly IReadOnlyList<MonitorInfo> _monitors;
    private readonly bool[] _occludedMonitors;
    private bool _allOccluded;

    public WindowCandidateCollector(
        uint excludedProcessId,
        PixelRect virtualBounds,
        IReadOnlyList<MonitorInfo> monitors)
    {
        _excludedProcessId = excludedProcessId;
        _virtualBounds = virtualBounds;
        _monitors = monitors;
        _occludedMonitors = new bool[monitors.Count];
    }

    public List<PixelRect> Results { get; } = [];

    public List<WindowProbeTarget> ProbeTargets { get; } = [];

    public WindowCandidateDecision ProcessCandidate(in WindowCandidateMetadata candidate)
    {
        if (_allOccluded)
        {
            return WindowCandidateDecision.StopEnumeration;
        }

        WindowCandidateDecision decision = WindowCandidateFilter.EvaluateCandidate(
            in candidate,
            _excludedProcessId,
            _virtualBounds,
            _monitors,
            out PixelRect accepted);

        if (decision == WindowCandidateDecision.StopEnumeration)
        {
            return WindowCandidateDecision.StopEnumeration;
        }

        if (decision == WindowCandidateDecision.Skip)
        {
            if (WindowCandidateFilter.TryGetOpaqueFullscreenOcclusionBounds(
                in candidate,
                _excludedProcessId,
                _virtualBounds,
                _monitors,
                out PixelRect occluderBounds))
            {
                AddUnoccludedProbeTargets(candidate.WindowHandle, candidate.ClassName, occluderBounds, isFullscreenWindow: true);
                MarkOccludedMonitors(occluderBounds);
                if (_allOccluded)
                {
                    return WindowCandidateDecision.StopEnumeration;
                }
            }

            return WindowCandidateDecision.Skip;
        }

        if (!HasAnyOccludedMonitor() || !IntersectsAnyOccludedMonitor(accepted))
        {
            AddUnique(accepted);
            AddProbeTarget(candidate.WindowHandle, candidate.ClassName, accepted, isFullscreenWindow: false);
            return WindowCandidateDecision.Accept;
        }

        // 候选窗落入已被不透明全屏窗遮挡的显示器：完全被遮挡则跳过，跨屏窗仅保留未遮挡屏幕侧的可见区域。
        List<PixelRect> visibleSlices = CollectUnoccludedSlices(accepted);
        if (visibleSlices.Count == 0)
        {
            return WindowCandidateDecision.Skip;
        }

        PixelRect merged = ComputeUnion(visibleSlices);
        if (!IntersectsAnyOccludedMonitor(merged))
        {
            if (merged.Width > 1 && merged.Height > 1)
            {
                AddUnique(merged);
                AddProbeTarget(candidate.WindowHandle, candidate.ClassName, merged, isFullscreenWindow: false);
                return WindowCandidateDecision.Accept;
            }

            return WindowCandidateDecision.Skip;
        }

        bool addedAny = false;
        foreach (PixelRect slice in visibleSlices)
        {
            if (slice.Width > 1 && slice.Height > 1)
            {
                AddUnique(slice);
                AddProbeTarget(candidate.WindowHandle, candidate.ClassName, slice, isFullscreenWindow: false);
                addedAny = true;
            }
        }

        return addedAny ? WindowCandidateDecision.Accept : WindowCandidateDecision.Skip;
    }

    private void MarkOccludedMonitors(PixelRect occluderBounds)
    {
        if (WindowCandidateFilter.CoversRect(occluderBounds, _virtualBounds))
        {
            Array.Fill(_occludedMonitors, true);
            _allOccluded = true;
            return;
        }

        if (_monitors.Count == 0)
        {
            return;
        }

        bool allNowOccluded = true;
        for (int i = 0; i < _monitors.Count; i++)
        {
            if (!_occludedMonitors[i] &&
                !_monitors[i].PhysicalBounds.IsEmpty &&
                WindowCandidateFilter.CoversRect(occluderBounds, _monitors[i].PhysicalBounds))
            {
                _occludedMonitors[i] = true;
            }

            if (!_occludedMonitors[i])
            {
                allNowOccluded = false;
            }
        }

        _allOccluded = allNowOccluded;
    }

    private bool HasAnyOccludedMonitor()
    {
        for (int i = 0; i < _occludedMonitors.Length; i++)
        {
            if (_occludedMonitors[i])
            {
                return true;
            }
        }

        return false;
    }

    private bool IntersectsAnyOccludedMonitor(PixelRect rect)
    {
        for (int i = 0; i < _monitors.Count; i++)
        {
            if (_occludedMonitors[i] && !WindowCandidateFilter.ClampRect(rect, _monitors[i].PhysicalBounds).IsEmpty)
            {
                return true;
            }
        }

        return false;
    }

    private List<PixelRect> CollectUnoccludedSlices(PixelRect rect)
    {
        List<PixelRect> slices = [];
        for (int i = 0; i < _monitors.Count; i++)
        {
            if (_occludedMonitors[i])
            {
                continue;
            }

            PixelRect overlap = WindowCandidateFilter.ClampRect(rect, _monitors[i].PhysicalBounds);
            if (!overlap.IsEmpty)
            {
                slices.Add(overlap);
            }
        }

        return slices;
    }

    private static PixelRect ComputeUnion(IReadOnlyList<PixelRect> rects)
    {
        int left = rects[0].Left;
        int top = rects[0].Top;
        int right = rects[0].Right;
        int bottom = rects[0].Bottom;

        for (int i = 1; i < rects.Count; i++)
        {
            left = Math.Min(left, rects[i].Left);
            top = Math.Min(top, rects[i].Top);
            right = Math.Max(right, rects[i].Right);
            bottom = Math.Max(bottom, rects[i].Bottom);
        }

        return new PixelRect(left, top, right - left, bottom - top);
    }

    private void AddUnique(PixelRect accepted)
    {
        if (Results.Count == 0 || Results[^1] != accepted)
        {
            Results.Add(accepted);
        }
    }

    private void AddUnoccludedProbeTargets(nint hwnd, string className, PixelRect bounds, bool isFullscreenWindow)
    {
        if (!HasAnyOccludedMonitor() || !IntersectsAnyOccludedMonitor(bounds))
        {
            AddProbeTarget(hwnd, className, bounds, isFullscreenWindow);
            return;
        }

        List<PixelRect> visibleSlices = CollectUnoccludedSlices(bounds);
        if (visibleSlices.Count == 0)
        {
            return;
        }

        PixelRect merged = ComputeUnion(visibleSlices);
        if (!IntersectsAnyOccludedMonitor(merged))
        {
            AddProbeTarget(hwnd, className, merged, isFullscreenWindow);
            return;
        }

        foreach (PixelRect slice in visibleSlices)
        {
            AddProbeTarget(hwnd, className, slice, isFullscreenWindow);
        }
    }

    private void AddProbeTarget(nint hwnd, string className, PixelRect bounds, bool isFullscreenWindow)
    {
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        WindowProbeTarget target = new(hwnd, className ?? string.Empty, bounds, isFullscreenWindow);
        if (ProbeTargets.Count == 0 || ProbeTargets[^1] != target)
        {
            ProbeTargets.Add(target);
        }
    }
}

/// <summary>
/// 基于 EnumWindows + DWMWA_EXTENDED_FRAME_BOUNDS 的顶层可见窗口物理边界探测器。
/// 自动剔除隐藏/Cloaked 窗口、最小化窗口、本进程窗口与 DWM 隐形阴影，保留任务栏以符合自然吸附手感。
/// </summary>
public sealed class Win32WindowDetector : IWindowDetector
{
    private readonly IMonitorService _monitorService;
    private readonly uint _excludedProcessId;

    public Win32WindowDetector()
        : this(new Win32MonitorService(), (uint)Environment.ProcessId)
    {
    }

    public Win32WindowDetector(IMonitorService monitorService, uint? excludedProcessId = null)
    {
        ArgumentNullException.ThrowIfNull(monitorService);
        _monitorService = monitorService;
        _excludedProcessId = excludedProcessId ?? (uint)Environment.ProcessId;
    }

    public IReadOnlyList<PixelRect> GetVisibleWindowBounds()
    {
        EnumerationContext? context = EnumerateCandidates();
        return context is not null ? context.Results : [];
    }

    public IReadOnlyList<WindowProbeTarget> GetProbeableWindowTargets()
    {
        EnumerationContext? context = EnumerateCandidates();
        return context is not null ? context.ProbeTargets : [];
    }

    private unsafe EnumerationContext? EnumerateCandidates()
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        PixelRect virtualBounds = monitors.Count > 0
            ? MonitorTopologyCalculator.ComputeVirtualBounds(monitors)
            : _monitorService.GetVirtualScreenBounds();
        if (virtualBounds.IsEmpty)
        {
            return null;
        }

        EnumerationContext context = new(_excludedProcessId, virtualBounds, monitors);
        GCHandle handle = GCHandle.Alloc(context);
        try
        {
            _ = NativeMethods.EnumWindows(&EnumWindowCallback, GCHandle.ToIntPtr(handle));

            if (context.CapturedException is not null)
            {
                ExceptionDispatchInfo.Capture(context.CapturedException).Throw();
            }

            return context;
        }
        finally
        {
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int EnumWindowCallback(nint hwnd, nint lParam)
    {
        GCHandle handle = GCHandle.FromIntPtr(lParam);
        if (handle.Target is not EnumerationContext context)
        {
            return 0;
        }

        try
        {
            bool isVisible = NativeMethods.IsWindowVisible(hwnd);
            if (!isVisible)
            {
                return 1;
            }

            bool isIconic = NativeMethods.IsIconic(hwnd);
            if (isIconic)
            {
                return 1;
            }

            _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
            if (context.ExcludedProcessId != 0 && processId == context.ExcludedProcessId)
            {
                return 1;
            }

            int cloaked = 0;
            bool isCloaked = NativeMethods.DwmGetWindowAttribute(
                hwnd,
                NativeMethods.DwmwaCloaked,
                &cloaked,
                sizeof(int)) == 0 && cloaked != 0;

            if (isCloaked)
            {
                return 1;
            }

            string className = ReadClassName(hwnd);
            bool hasDesktopDefView = string.Equals(className, "WorkerW", StringComparison.OrdinalIgnoreCase) &&
                NativeMethods.FindWindowExW(hwnd, nint.Zero, "SHELLDLL_DefView", null) != nint.Zero;

            if (string.Equals(className, "Progman", StringComparison.OrdinalIgnoreCase) || hasDesktopDefView)
            {
                // 到达桌面宿主层，停止继续向下枚举（截断下方所有壁纸/桌面渲染窗）。
                return 0;
            }

            uint exStyle = unchecked((uint)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle));

            bool isFullyTransparentLayered = false;
            if ((exStyle & NativeMethods.WsExLayered) != 0 &&
                NativeMethods.GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags) &&
                (flags & NativeMethods.LwaAlpha) != 0 &&
                alpha == 0)
            {
                isFullyTransparentLayered = true;
            }

            PixelRect bounds = QueryPhysicalWindowBounds(hwnd);
            WindowCandidateMetadata metadata = new(
                processId,
                className,
                isVisible,
                isIconic,
                isCloaked,
                exStyle,
                isFullyTransparentLayered,
                bounds,
                hasDesktopDefView,
                hwnd);

            WindowCandidateDecision decision = context.Collector.ProcessCandidate(in metadata);
            if (decision == WindowCandidateDecision.StopEnumeration)
            {
                return 0;
            }

            return 1;
        }
        catch (Exception ex)
        {
            context.CapturedException = ex;
            return 0;
        }
    }

    private static unsafe string ReadClassName(nint hwnd)
    {
        char* buffer = stackalloc char[128];
        int length = NativeMethods.GetClassNameW(hwnd, buffer, 128);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }

    private static unsafe PixelRect QueryPhysicalWindowBounds(nint hwnd)
    {
        NativeRect dwmRect = default;
        int hr = NativeMethods.DwmGetWindowAttribute(
            hwnd,
            NativeMethods.DwmwaExtendedFrameBounds,
            &dwmRect,
            sizeof(NativeRect));

        if (hr == 0)
        {
            PixelRect rect = dwmRect.ToPixelRect();
            if (!rect.IsEmpty)
            {
                return rect;
            }
        }

        if (NativeMethods.GetWindowRect(hwnd, out NativeRect rawRect))
        {
            return rawRect.ToPixelRect();
        }

        return PixelRect.Empty;
    }

    private sealed class EnumerationContext(uint excludedProcessId, PixelRect virtualBounds, IReadOnlyList<MonitorInfo> monitors)
    {
        public uint ExcludedProcessId { get; } = excludedProcessId;

        public WindowCandidateCollector Collector { get; } = new(excludedProcessId, virtualBounds, monitors);

        public List<PixelRect> Results => Collector.Results;

        public List<WindowProbeTarget> ProbeTargets => Collector.ProbeTargets;

        public Exception? CapturedException { get; set; }
    }
}
