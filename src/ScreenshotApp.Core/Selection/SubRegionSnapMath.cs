using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Selection;

/// <summary>
/// 窗口子区域嵌套层级归一化纯算法：
/// 负责越界裁剪、小噪点过滤、近重复套壳合并、全屏外框剥离与深度限制（零平台依赖）。
/// </summary>
public static class SubRegionSnapMath
{
    public const int MinSubRegionExtentPixels = 12;
    public const int NearDuplicateDeltaPixels = 4;
    public const int MaxHierarchyDepth = 12;

    private const int FullscreenSubRegionMaxAreaPercent = 92;

    public static IReadOnlyList<PixelRect> NormalizeHierarchy(
        IReadOnlyList<PixelRect> rawInnermostToOutermost,
        PixelRect windowVisibleBounds,
        PixelRect virtualBounds,
        bool isFullscreenWindow,
        IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        PixelRect clipBounds = SelectionMath.Clamp(windowVisibleBounds, virtualBounds);
        if (clipBounds.IsEmpty ||
            clipBounds.Width < MinSubRegionExtentPixels ||
            clipBounds.Height < MinSubRegionExtentPixels)
        {
            return [];
        }

        List<PixelRect> clipped = [];
        if (rawInnermostToOutermost is { Count: > 0 })
        {
            for (int i = 0; i < rawInnermostToOutermost.Count; i++)
            {
                PixelRect rect = SelectionMath.Clamp(rawInnermostToOutermost[i], clipBounds);
                if (rect.IsEmpty ||
                    rect.Width < MinSubRegionExtentPixels ||
                    rect.Height < MinSubRegionExtentPixels)
                {
                    continue;
                }

                clipped.Add(rect);
            }
        }

        // 按面积升序稳定排序，确保严格由内到外（innermost → outermost）。
        List<PixelRect> ordered = [.. clipped.OrderBy(ComputeArea)];

        List<PixelRect> deduped = [];
        for (int i = 0; i < ordered.Count; i++)
        {
            PixelRect candidate = ordered[i];
            int duplicateIndex = FindNearDuplicateIndex(deduped, candidate);
            if (duplicateIndex >= 0)
            {
                // 近重复套壳层保留边界更完整（面积更大）的一层。
                if (ComputeArea(candidate) > ComputeArea(deduped[duplicateIndex]))
                {
                    deduped[duplicateIndex] = candidate;
                }

                continue;
            }

            deduped.Add(candidate);
        }

        bool treatAsFullscreen = isFullscreenWindow || CoversAnyMonitorOrVirtualBounds(clipBounds, virtualBounds, monitors);
        if (treatAsFullscreen)
        {
            long windowArea = ComputeArea(clipBounds);
            bool hasMeaningfulSubRegion = false;
            for (int i = 0; i < deduped.Count; i++)
            {
                PixelRect rect = deduped[i];
                if (!CoversAnyMonitorOrVirtualBounds(rect, virtualBounds, monitors) &&
                    !AreNearDuplicate(rect, clipBounds) &&
                    ComputeArea(rect) * 100L < windowArea * FullscreenSubRegionMaxAreaPercent)
                {
                    hasMeaningfulSubRegion = true;
                    break;
                }
            }

            if (!hasMeaningfulSubRegion)
            {
                return [];
            }

            List<PixelRect> stripped = [];
            for (int i = 0; i < deduped.Count; i++)
            {
                PixelRect rect = deduped[i];
                if (CoversAnyMonitorOrVirtualBounds(rect, virtualBounds, monitors) ||
                    AreNearDuplicate(rect, clipBounds))
                {
                    continue;
                }

                stripped.Add(rect);
            }

            return LimitDepth(stripped);
        }

        // 普通窗口：保证外层可见窗口矩形在层级末尾可达，且近重复的外层壳直接收敛为精准 DWM 窗框。
        int windowDupIndex = FindNearDuplicateIndex(deduped, clipBounds);
        if (windowDupIndex >= 0)
        {
            deduped.RemoveAt(windowDupIndex);
        }

        deduped.Add(clipBounds);
        return LimitDepth(deduped);
    }

    public static bool AreNearDuplicate(PixelRect a, PixelRect b)
    {
        return Math.Abs(a.X - b.X) <= NearDuplicateDeltaPixels &&
               Math.Abs(a.Y - b.Y) <= NearDuplicateDeltaPixels &&
               Math.Abs(a.Width - b.Width) <= NearDuplicateDeltaPixels &&
               Math.Abs(a.Height - b.Height) <= NearDuplicateDeltaPixels;
    }

    internal static bool CoversAnyMonitorOrVirtualBounds(
        PixelRect rect,
        PixelRect virtualBounds,
        IReadOnlyList<MonitorInfo> monitors)
    {
        if (CoversRect(rect, virtualBounds))
        {
            return true;
        }

        for (int i = 0; i < monitors.Count; i++)
        {
            PixelRect monitorBounds = monitors[i].PhysicalBounds;
            if (!monitorBounds.IsEmpty && CoversRect(rect, monitorBounds))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CoversRect(PixelRect candidate, PixelRect target)
    {
        return !candidate.IsEmpty &&
               !target.IsEmpty &&
               candidate.Left <= target.Left &&
               candidate.Top <= target.Top &&
               candidate.Right >= target.Right &&
               candidate.Bottom >= target.Bottom;
    }

    private static int FindNearDuplicateIndex(List<PixelRect> items, PixelRect candidate)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (AreNearDuplicate(items[i], candidate))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<PixelRect> LimitDepth(List<PixelRect> items)
    {
        if (items.Count <= MaxHierarchyDepth)
        {
            return items;
        }

        // 保留最精准内层（0..MaxHierarchyDepth-2）与最外层（末尾），保证双向切层两端可达。
        List<PixelRect> trimmed = new(MaxHierarchyDepth);
        for (int i = 0; i < MaxHierarchyDepth - 1; i++)
        {
            trimmed.Add(items[i]);
        }

        trimmed.Add(items[^1]);
        return trimmed;
    }

    private static long ComputeArea(PixelRect rect)
    {
        return (long)rect.Width * rect.Height;
    }
}
