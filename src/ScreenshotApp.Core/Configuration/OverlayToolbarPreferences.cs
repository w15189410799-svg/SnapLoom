using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 截图浮窗工具栏单项持久化条目（缺省 visible 字段时按 true 处理）。
/// </summary>
public sealed record OverlayToolbarItemEntry
{
    [JsonConverter(typeof(LenientOverlayToolbarItemIdJsonConverter))]
    public OverlayToolbarItemId Id { get; init; } = OverlayToolbarCatalog.UnknownItemSentinel;

    public bool Visible { get; init; } = true;

    public OverlayToolbarItemEntry()
    {
    }

    public OverlayToolbarItemEntry(OverlayToolbarItemId id, bool visible = true)
    {
        Id = id;
        Visible = visible;
    }
}

/// <summary>
/// 截图浮窗主工具条分组显隐与排序持久化配置（纯 net8.0，零 UI 依赖）。
/// </summary>
public sealed record OverlayToolbarPreferences
{
    private static readonly IReadOnlyList<OverlayToolbarItemEntry> DefaultAnnotationEntries =
        Array.AsReadOnly(
            OverlayToolbarCatalog.AnnotationItems
                .Select(static d => new OverlayToolbarItemEntry(d.Id, visible: true))
                .ToArray());

    private static readonly IReadOnlyList<OverlayToolbarItemEntry> DefaultActionEntries =
        Array.AsReadOnly(
            OverlayToolbarCatalog.ActionItems
                .Select(static d => new OverlayToolbarItemEntry(d.Id, visible: true))
                .ToArray());

    private static readonly OverlayToolbarPreferences DefaultInstance = new()
    {
        AnnotationItems = DefaultAnnotationEntries,
        ActionItems = DefaultActionEntries
    };

    public IReadOnlyList<OverlayToolbarItemEntry> AnnotationItems { get; init; } = DefaultAnnotationEntries;

    public IReadOnlyList<OverlayToolbarItemEntry> ActionItems { get; init; } = DefaultActionEntries;

    public static OverlayToolbarPreferences CreateDefault() => DefaultInstance;

    public OverlayToolbarPreferences Normalize()
    {
        IReadOnlyList<OverlayToolbarItemEntry> normalizedAnnotations =
            NormalizeGroup(AnnotationItems, OverlayToolbarGroup.Annotation);
        IReadOnlyList<OverlayToolbarItemEntry> normalizedActions =
            NormalizeGroup(ActionItems, OverlayToolbarGroup.Action);

        return new OverlayToolbarPreferences
        {
            AnnotationItems = normalizedAnnotations,
            ActionItems = normalizedActions
        };
    }

    public bool IsDefault() => Normalize().Equals(DefaultInstance);

    public IReadOnlyList<OverlayToolbarItemEntry> GetGroupItems(OverlayToolbarGroup group)
    {
        OverlayToolbarPreferences normalized = Normalize();
        return group switch
        {
            OverlayToolbarGroup.Annotation => normalized.AnnotationItems,
            OverlayToolbarGroup.Action => normalized.ActionItems,
            _ => []
        };
    }

    public int GetGroupVisibleCount(OverlayToolbarGroup group)
    {
        IReadOnlyList<OverlayToolbarItemEntry> items = GetGroupItems(group);
        int count = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Visible)
            {
                count++;
            }
        }

        return count;
    }

    public int GetVisibleCount()
    {
        OverlayToolbarPreferences normalized = Normalize();
        int count = 0;
        for (int i = 0; i < normalized.AnnotationItems.Count; i++)
        {
            if (normalized.AnnotationItems[i].Visible)
            {
                count++;
            }
        }

        for (int i = 0; i < normalized.ActionItems.Count; i++)
        {
            if (normalized.ActionItems[i].Visible)
            {
                count++;
            }
        }

        return count;
    }

    public bool IsItemVisible(OverlayToolbarItemId id)
    {
        if (!OverlayToolbarCatalog.TryGetDescriptor(id, out OverlayToolbarItemDescriptor descriptor))
        {
            return false;
        }

        IReadOnlyList<OverlayToolbarItemEntry> items = GetGroupItems(descriptor.Group);
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Id == id)
            {
                return items[i].Visible;
            }
        }

        return false;
    }

    public OverlayToolbarPreferences SetItemVisible(OverlayToolbarItemId id, bool visible)
    {
        OverlayToolbarPreferences normalized = Normalize();
        if (!OverlayToolbarCatalog.TryGetDescriptor(id, out OverlayToolbarItemDescriptor descriptor))
        {
            return normalized;
        }

        bool effectiveVisible = descriptor.IsRequired || visible;
        IReadOnlyList<OverlayToolbarItemEntry> source = descriptor.Group == OverlayToolbarGroup.Annotation
            ? normalized.AnnotationItems
            : normalized.ActionItems;

        int index = FindIndex(source, id);
        if (index < 0 || source[index].Visible == effectiveVisible)
        {
            return normalized;
        }

        OverlayToolbarItemEntry[] updated = [.. source];
        updated[index] = updated[index] with { Visible = effectiveVisible };
        return ReplaceGroup(normalized, descriptor.Group, Array.AsReadOnly(updated));
    }

    public OverlayToolbarPreferences MoveItem(OverlayToolbarGroup group, OverlayToolbarItemId id, int delta)
    {
        OverlayToolbarPreferences normalized = Normalize();
        if (delta == 0 ||
            !OverlayToolbarCatalog.TryGetDescriptor(id, out OverlayToolbarItemDescriptor descriptor) ||
            descriptor.Group != group)
        {
            return normalized;
        }

        IReadOnlyList<OverlayToolbarItemEntry> source = group == OverlayToolbarGroup.Annotation
            ? normalized.AnnotationItems
            : normalized.ActionItems;
        int currentIndex = FindIndex(source, id);
        if (currentIndex < 0)
        {
            return normalized;
        }

        long rawTarget = (long)currentIndex + delta;
        if (rawTarget < 0 || rawTarget >= source.Count)
        {
            return normalized;
        }

        return MoveAtIndex(normalized, group, source, currentIndex, (int)rawTarget);
    }

    public OverlayToolbarPreferences MoveItemToIndex(OverlayToolbarGroup group, OverlayToolbarItemId id, int targetIndex)
    {
        OverlayToolbarPreferences normalized = Normalize();
        if (!OverlayToolbarCatalog.TryGetDescriptor(id, out OverlayToolbarItemDescriptor descriptor) ||
            descriptor.Group != group)
        {
            return normalized;
        }

        IReadOnlyList<OverlayToolbarItemEntry> source = group == OverlayToolbarGroup.Annotation
            ? normalized.AnnotationItems
            : normalized.ActionItems;
        int currentIndex = FindIndex(source, id);
        if (currentIndex < 0)
        {
            return normalized;
        }

        int clampedTarget = Math.Clamp(targetIndex, 0, source.Count - 1);
        if (clampedTarget == currentIndex)
        {
            return normalized;
        }

        return MoveAtIndex(normalized, group, source, currentIndex, clampedTarget);
    }

    public bool Equals(OverlayToolbarPreferences? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        IReadOnlyList<OverlayToolbarItemEntry> leftAnnotations = AnnotationItems ?? [];
        IReadOnlyList<OverlayToolbarItemEntry> rightAnnotations = other.AnnotationItems ?? [];
        IReadOnlyList<OverlayToolbarItemEntry> leftActions = ActionItems ?? [];
        IReadOnlyList<OverlayToolbarItemEntry> rightActions = other.ActionItems ?? [];

        return leftAnnotations.SequenceEqual(rightAnnotations) &&
               leftActions.SequenceEqual(rightActions);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        if (AnnotationItems is not null)
        {
            for (int i = 0; i < AnnotationItems.Count; i++)
            {
                hash.Add(AnnotationItems[i]);
            }
        }

        hash.Add(0x5A5A);
        if (ActionItems is not null)
        {
            for (int i = 0; i < ActionItems.Count; i++)
            {
                hash.Add(ActionItems[i]);
            }
        }

        return hash.ToHashCode();
    }

    private static ReadOnlyCollection<OverlayToolbarItemEntry> NormalizeGroup(
        IReadOnlyList<OverlayToolbarItemEntry>? source,
        OverlayToolbarGroup group)
    {
        IReadOnlyList<OverlayToolbarItemDescriptor> catalog = OverlayToolbarCatalog.GetGroupDescriptors(group);
        List<OverlayToolbarItemEntry> result = new(catalog.Count);
        HashSet<OverlayToolbarItemId> seen = [];

        if (source is not null)
        {
            for (int i = 0; i < source.Count; i++)
            {
                OverlayToolbarItemEntry? entry = source[i];
                if (entry is null ||
                    !OverlayToolbarCatalog.TryGetDescriptor(entry.Id, out OverlayToolbarItemDescriptor descriptor) ||
                    descriptor.Group != group ||
                    !seen.Add(entry.Id))
                {
                    continue;
                }

                bool effectiveVisible = descriptor.IsRequired || entry.Visible;
                result.Add(new OverlayToolbarItemEntry(entry.Id, effectiveVisible));
            }
        }

        for (int i = 0; i < catalog.Count; i++)
        {
            OverlayToolbarItemDescriptor descriptor = catalog[i];
            if (seen.Add(descriptor.Id))
            {
                result.Add(new OverlayToolbarItemEntry(descriptor.Id, visible: true));
            }
        }

        return Array.AsReadOnly(result.ToArray());
    }

    private static int FindIndex(IReadOnlyList<OverlayToolbarItemEntry> items, OverlayToolbarItemId id)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private static OverlayToolbarPreferences MoveAtIndex(
        OverlayToolbarPreferences normalized,
        OverlayToolbarGroup group,
        IReadOnlyList<OverlayToolbarItemEntry> source,
        int currentIndex,
        int targetIndex)
    {
        List<OverlayToolbarItemEntry> reordered = [.. source];
        OverlayToolbarItemEntry moving = reordered[currentIndex];
        reordered.RemoveAt(currentIndex);
        reordered.Insert(targetIndex, moving);
        return ReplaceGroup(normalized, group, Array.AsReadOnly(reordered.ToArray()));
    }

    private static OverlayToolbarPreferences ReplaceGroup(
        OverlayToolbarPreferences normalized,
        OverlayToolbarGroup group,
        IReadOnlyList<OverlayToolbarItemEntry> updatedGroup)
    {
        return group == OverlayToolbarGroup.Annotation
            ? normalized with { AnnotationItems = updatedGroup }
            : normalized with { ActionItems = updatedGroup };
    }
}
