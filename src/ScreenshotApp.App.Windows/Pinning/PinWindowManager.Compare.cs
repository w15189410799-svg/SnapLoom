using System.Globalization;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图右键“对比其他贴图”子菜单候选项。
/// </summary>
public sealed record PinCompareMenuOption(PinWindow Target, string DisplayLabel);

/// <summary>
/// 贴图管理器双贴图重叠对比编排：拖拽重叠提示判定、目标优选、PinCompareWindow 追踪与批量关闭（partial class）。
/// </summary>
public sealed partial class PinWindowManager
{
    private readonly List<PinCompareWindow> _activeCompareWindows = [];
    private readonly Dictionary<PinWindow, long> _pinActivationOrder = [];
    private long _activationSequence;

    public int ActiveCompareCount => _activeCompareWindows.Count;

    internal IReadOnlyList<PinCompareWindow> ActiveCompareWindows => _activeCompareWindows;

    public PinCompareWindow OpenCompareWindow(PinWindow pinA, PinWindow pinB)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(pinA);
        ArgumentNullException.ThrowIfNull(pinB);

        if (ReferenceEquals(pinA, pinB))
        {
            throw new ArgumentException("Cannot compare a pin window with itself.", nameof(pinB));
        }

        pinA.DismissComparePrompt();
        pinB.DismissComparePrompt();

        CapturedImage imageA = pinA.GetCompositeImageForOutput();
        CapturedImage imageB = pinB.GetCompositeImageForOutput();

        PixelRect anchorA = ResolveAnchorBounds(pinA);
        PixelRect anchorB = ResolveAnchorBounds(pinB);
        int anchorX = (anchorA.Left + (anchorA.Width / 2) + anchorB.Left + (anchorB.Width / 2)) / 2;
        int anchorY = (anchorA.Top + (anchorA.Height / 2) + anchorB.Top + (anchorB.Height / 2)) / 2;

        IReadOnlyList<MonitorInfo> monitors = GetEffectiveMonitors();
        MonitorInfo targetMonitor = PinEdgeDockingMath.ResolveTargetMonitor(anchorA, monitors);

        HistoryPinBinding? compareBinding = null;
        if (pinA.HistoryBinding is { IsExcludedFromHistory: true } ||
            pinB.HistoryBinding is { IsExcludedFromHistory: true })
        {
            compareBinding = new HistoryPinBinding();
            compareBinding.MarkExcludedFromHistory();
        }

        PinQueueEnqueueContext compareContext = new(
            SourceWindowTitle: pinA.SourceWindowTitle,
            SourceProcessName: pinA.SourceProcessName,
            HistoryBinding: compareBinding,
            RedactionCount: pinA.CountCurrentRedactions() + pinB.CountCurrentRedactions(),
            AdditionalSources: [new QueueHistorySourceAttribution(pinB.SourceWindowTitle, pinB.SourceProcessName)]);

        PinCompareWindow compareWindow = new(imageA, imageB, targetMonitor, anchorX, anchorY, _windowCallbacks, compareContext);
        compareWindow.Closed += OnCompareWindowClosed;
        _activeCompareWindows.Add(compareWindow);
        compareWindow.Present(activate: true);
        return compareWindow;
    }

    internal IReadOnlyList<PinCompareMenuOption> GetCompareMenuOptions(PinWindow source)
    {
        if (Volatile.Read(ref _disposed) != 0 || _activeWindows.Count <= 1)
        {
            return [];
        }

        List<PinCompareMenuOption> options = [];
        for (int i = 0; i < _activeWindows.Count; i++)
        {
            PinWindow candidate = _activeWindows[i];
            if (ReferenceEquals(candidate, source) || candidate.IsClosed || candidate.IsBatchHidden)
            {
                continue;
            }

            string suffix = candidate.IsDocked
                ? " · 已贴边"
                : (candidate.IsThumbnailCollapsed ? " · 已折叠" : string.Empty);
            string label = string.Format(
                CultureInfo.InvariantCulture,
                "贴图 #{0} ({1}×{2}){3}",
                i + 1,
                candidate.SourceWidth,
                candidate.SourceHeight,
                suffix);
            options.Add(new PinCompareMenuOption(candidate, label));
        }

        return options;
    }

    internal bool HandleComparePinRequested(PinWindow source, PinWindow? explicitTarget)
    {
        if (Volatile.Read(ref _disposed) != 0 || source.IsClosed || !_activeWindows.Contains(source))
        {
            return false;
        }

        PinWindow? target = explicitTarget is not null && IsEligibleCompareTarget(source, explicitTarget)
            ? explicitTarget
            : ResolveDefaultCompareTarget(source);

        if (target is null)
        {
            return false;
        }

        _ = OpenCompareWindow(source, target);
        return true;
    }

    private void EvaluateOverlapComparePromptAfterDrag(PinWindow draggedWindow, PixelRect releasedBounds)
    {
        if (draggedWindow.IsClosed ||
            draggedWindow.IsBatchHidden ||
            draggedWindow.IsDocked ||
            draggedWindow.IsThumbnailCollapsed ||
            draggedWindow.IsAnnotationEditMode ||
            draggedWindow.IsRulerMode)
        {
            draggedWindow.DismissComparePrompt();
            return;
        }

        List<PinOverlapCandidate> candidates = [];
        Dictionary<string, PinWindow> byPinId = new(StringComparer.Ordinal);
        for (int i = 0; i < _activeWindows.Count; i++)
        {
            PinWindow other = _activeWindows[i];
            if (ReferenceEquals(other, draggedWindow) ||
                other.IsClosed ||
                other.IsBatchHidden ||
                other.IsDocked ||
                other.IsThumbnailCollapsed)
            {
                continue;
            }

            candidates.Add(new PinOverlapCandidate(other.PinId, other.CurrentPhysicalBounds));
            byPinId[other.PinId] = other;
        }

        PinOverlapCandidate? best = PinCompareMath.FindBestOverlapCandidate(
            releasedBounds,
            candidates,
            PinCompareMath.DefaultMinOverlapRatio);
        if (best is { } hit && byPinId.TryGetValue(hit.PinId, out PinWindow? targetWindow))
        {
            draggedWindow.ShowComparePrompt(targetWindow);
        }
        else
        {
            draggedWindow.DismissComparePrompt();
        }
    }

    private PinWindow? ResolveDefaultCompareTarget(PinWindow source)
    {
        List<PinWindow> eligible = [];
        List<PinOverlapCandidate> overlapCandidates = [];
        Dictionary<string, PinWindow> byPinId = new(StringComparer.Ordinal);

        for (int i = 0; i < _activeWindows.Count; i++)
        {
            PinWindow candidate = _activeWindows[i];
            if (!IsEligibleCompareTarget(source, candidate))
            {
                continue;
            }

            eligible.Add(candidate);
            if (!candidate.IsDocked && !candidate.IsThumbnailCollapsed)
            {
                overlapCandidates.Add(new PinOverlapCandidate(candidate.PinId, candidate.CurrentPhysicalBounds));
                byPinId[candidate.PinId] = candidate;
            }
        }

        if (eligible.Count == 0)
        {
            return null;
        }

        if (eligible.Count == 1)
        {
            return eligible[0];
        }

        if (!source.IsDocked && !source.IsThumbnailCollapsed && overlapCandidates.Count > 0)
        {
            PinOverlapCandidate? overlapped = PinCompareMath.FindBestOverlapCandidate(
                source.CurrentPhysicalBounds,
                overlapCandidates,
                minOverlapRatio: 0.0001);
            if (overlapped is { } hit && byPinId.TryGetValue(hit.PinId, out PinWindow? hitWindow))
            {
                return hitWindow;
            }
        }

        PinWindow best = eligible[^1];
        long bestOrder = _pinActivationOrder.TryGetValue(best, out long order) ? order : 0;
        for (int i = eligible.Count - 2; i >= 0; i--)
        {
            PinWindow item = eligible[i];
            long itemOrder = _pinActivationOrder.TryGetValue(item, out long candidateOrder) ? candidateOrder : 0;
            if (itemOrder > bestOrder)
            {
                best = item;
                bestOrder = itemOrder;
            }
        }

        return best;
    }

    private bool IsEligibleCompareTarget(PinWindow source, PinWindow candidate)
    {
        return !ReferenceEquals(source, candidate) &&
               !candidate.IsClosed &&
               !candidate.IsBatchHidden &&
               _activeWindows.Contains(candidate);
    }

    private void OnPinWindowActivated(PinWindow window)
    {
        if (_activeWindows.Contains(window))
        {
            _pinActivationOrder[window] = ++_activationSequence;
        }
    }

    private void ClearComparePromptsReferencing(PinWindow target)
    {
        for (int i = 0; i < _activeWindows.Count; i++)
        {
            _activeWindows[i].ClearComparePromptIfTargeting(target);
        }
    }

    private void CloseAllCompareWindows()
    {
        PinCompareWindow[] snapshot = _activeCompareWindows.ToArray();
        _activeCompareWindows.Clear();

        for (int i = 0; i < snapshot.Length; i++)
        {
            PinCompareWindow window = snapshot[i];
            window.Closed -= OnCompareWindowClosed;
            try
            {
                window.Close();
            }
            catch
            {
                // 忽略已关闭对比窗异常，继续清理其余窗口。
            }
        }
    }

    private void OnCompareWindowClosed(object? sender, EventArgs e)
    {
        if (sender is PinCompareWindow window)
        {
            window.Closed -= OnCompareWindowClosed;
            _ = _activeCompareWindows.Remove(window);
        }
    }

    private static PixelRect ResolveAnchorBounds(PinWindow pin)
    {
        return pin.IsDocked && !pin.PreDockBounds.IsEmpty
            ? pin.PreDockBounds
            : pin.CurrentPhysicalBounds;
    }
}
