using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层主工具条的零重建分组重排、动态显隐与智能分组分隔线控制（partial class）。
/// </summary>
public sealed partial class OverlayWindow
{
    private Dictionary<OverlayToolbarItemId, FrameworkElement>? _toolbarElementMap;
    private Dictionary<OverlayToolbarItemId, Button>? _toolbarButtonMap;
    private OverlayToolbarPreferences? _appliedToolbarPreferences;
    private PixelRect _lastToolbarSelectionRect = PixelRect.Empty;
    private bool _toolbarMeasureDirty;
    private Visibility _lastCustomActionsVisibility = Visibility.Collapsed;

    internal StackPanel AnnotationGroupPanelControl => AnnotationGroupPanel;

    internal StackPanel ActionGroupPanelControl => ActionGroupPanel;

    internal Border ToolbarGroupDividerControl => ToolbarGroupDivider;

    internal bool IsToolbarGroupDividerVisible => ToolbarGroupDivider.Visibility == Visibility.Visible;

    internal OverlayToolbarPreferences AppliedToolbarPreferences =>
        _appliedToolbarPreferences ?? OverlayToolbarPreferences.CreateDefault();

    internal IReadOnlyList<Button> PrimaryToolbarButtons => CollectPrimaryToolbarButtons(visibleOnly: false);

    internal IReadOnlyList<Button> VisiblePrimaryToolbarButtons => CollectPrimaryToolbarButtons(visibleOnly: true);

    private void InitializeToolbarLayout()
    {
        _toolbarElementMap = new Dictionary<OverlayToolbarItemId, FrameworkElement>(24)
        {
            [OverlayToolbarItemId.Select] = SelectToolButton,
            [OverlayToolbarItemId.Shape] = ShapeGroupButton,
            [OverlayToolbarItemId.Line] = LineGroupButton,
            [OverlayToolbarItemId.Pen] = PenToolButton,
            [OverlayToolbarItemId.Highlighter] = HighlighterToolButton,
            [OverlayToolbarItemId.Mosaic] = MosaicToolButton,
            [OverlayToolbarItemId.Text] = TextToolButton,
            [OverlayToolbarItemId.Eraser] = EraserToolButton,
            [OverlayToolbarItemId.StepCounter] = StepCounterToolButton,
            [OverlayToolbarItemId.Spotlight] = SpotlightToolButton,
            [OverlayToolbarItemId.Loupe] = LoupeToolButton,
            [OverlayToolbarItemId.Undo] = UndoButton,
            [OverlayToolbarItemId.Redo] = RedoButton,

            [OverlayToolbarItemId.SmartRedact] = SmartRedactButton,
            [OverlayToolbarItemId.ExtractText] = ExtractTextButton,
            [OverlayToolbarItemId.ScrollingCapture] = ScrollingCaptureButton,
            [OverlayToolbarItemId.Recording] = RecordingButton,
            [OverlayToolbarItemId.Pin] = PinButton,
            [OverlayToolbarItemId.Beautify] = BeautifyButton,
            [OverlayToolbarItemId.Save] = SaveButton,
            [OverlayToolbarItemId.QuickSave] = QuickSaveButton,
            [OverlayToolbarItemId.Enqueue] = QueueExtensionHost,
            [OverlayToolbarItemId.Cancel] = CancelButton,
            [OverlayToolbarItemId.Copy] = CopyButton
        };

        _toolbarButtonMap = new Dictionary<OverlayToolbarItemId, Button>(24)
        {
            [OverlayToolbarItemId.Select] = SelectToolButton,
            [OverlayToolbarItemId.Shape] = ShapeGroupButton,
            [OverlayToolbarItemId.Line] = LineGroupButton,
            [OverlayToolbarItemId.Pen] = PenToolButton,
            [OverlayToolbarItemId.Highlighter] = HighlighterToolButton,
            [OverlayToolbarItemId.Mosaic] = MosaicToolButton,
            [OverlayToolbarItemId.Text] = TextToolButton,
            [OverlayToolbarItemId.Eraser] = EraserToolButton,
            [OverlayToolbarItemId.StepCounter] = StepCounterToolButton,
            [OverlayToolbarItemId.Spotlight] = SpotlightToolButton,
            [OverlayToolbarItemId.Loupe] = LoupeToolButton,
            [OverlayToolbarItemId.Undo] = UndoButton,
            [OverlayToolbarItemId.Redo] = RedoButton,

            [OverlayToolbarItemId.SmartRedact] = SmartRedactButton,
            [OverlayToolbarItemId.ExtractText] = ExtractTextButton,
            [OverlayToolbarItemId.ScrollingCapture] = ScrollingCaptureButton,
            [OverlayToolbarItemId.Recording] = RecordingButton,
            [OverlayToolbarItemId.Pin] = PinButton,
            [OverlayToolbarItemId.Beautify] = BeautifyButton,
            [OverlayToolbarItemId.Save] = SaveButton,
            [OverlayToolbarItemId.QuickSave] = QuickSaveButton,
            [OverlayToolbarItemId.Enqueue] = EnqueueButton,
            [OverlayToolbarItemId.Cancel] = CancelButton,
            [OverlayToolbarItemId.Copy] = CopyButton
        };

        ApplyToolbarPreferences(_coordinator.CurrentOverlayToolbarPreferences);
    }

    internal void ApplyToolbarPreferences(OverlayToolbarPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        if (_toolbarElementMap is null)
        {
            return;
        }

        OverlayToolbarPreferences normalized = preferences.Normalize();
        if (_appliedToolbarPreferences is not null && normalized.Equals(_appliedToolbarPreferences))
        {
            UpdateToolbarGroupDividerVisibility();
            return;
        }

        _appliedToolbarPreferences = normalized;
        ApplyGroupLayout(AnnotationGroupPanel, normalized.AnnotationItems);
        ApplyGroupLayout(ActionGroupPanel, normalized.ActionItems);
        _toolbarMeasureDirty = true;
        UpdateToolbarGroupDividerVisibility();

        if (ActionToolbar.Visibility == Visibility.Visible && !_lastToolbarSelectionRect.IsEmpty)
        {
            RelayoutActionToolbar(_lastToolbarSelectionRect);
        }
    }

    private void ApplyGroupLayout(StackPanel panel, IReadOnlyList<OverlayToolbarItemEntry> entries)
    {
        if (_toolbarElementMap is null)
        {
            return;
        }

        panel.Children.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            OverlayToolbarItemEntry entry = entries[i];
            if (!_toolbarElementMap.TryGetValue(entry.Id, out FrameworkElement? element))
            {
                continue;
            }

            element.Visibility = entry.Visible ? Visibility.Visible : Visibility.Collapsed;
            _ = panel.Children.Add(element);
        }
    }

    private void UpdateToolbarGroupDividerVisibility()
    {
        bool hasVisibleAnnotation = HasVisibleChild(AnnotationGroupPanel);
        bool hasVisibleAction = HasVisibleChild(ActionGroupPanel);
        Visibility customActionsVisibility = CustomActionsExtensionHost.Visibility;
        bool hasVisibleCustomAction = customActionsVisibility == Visibility.Visible;

        Visibility nextAnnotationVisibility = hasVisibleAnnotation ? Visibility.Visible : Visibility.Collapsed;
        Visibility nextActionVisibility = hasVisibleAction ? Visibility.Visible : Visibility.Collapsed;
        Visibility nextDividerVisibility =
            hasVisibleAnnotation && (hasVisibleAction || hasVisibleCustomAction)
                ? Visibility.Visible
                : Visibility.Collapsed;

        bool visibilityChanged =
            AnnotationGroupPanel.Visibility != nextAnnotationVisibility ||
            ActionGroupPanel.Visibility != nextActionVisibility ||
            ToolbarGroupDivider.Visibility != nextDividerVisibility ||
            _lastCustomActionsVisibility != customActionsVisibility;

        AnnotationGroupPanel.Visibility = nextAnnotationVisibility;
        ActionGroupPanel.Visibility = nextActionVisibility;
        ToolbarGroupDivider.Visibility = nextDividerVisibility;
        _lastCustomActionsVisibility = customActionsVisibility;

        if (visibilityChanged)
        {
            _toolbarMeasureDirty = true;
        }
    }

    private void RelayoutActionToolbar(PixelRect selectionRect)
    {
        ActionToolbar.Visibility = Visibility.Visible;
        if (_toolbarMeasureDirty)
        {
            _toolbarMeasureDirty = false;
            InvalidateToolbarMeasureChain();
        }

        ActionToolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = ActionToolbar.DesiredSize.Width > 0 ? ActionToolbar.DesiredSize.Width : 548.0;
        double height = ActionToolbar.DesiredSize.Height > 0 ? ActionToolbar.DesiredSize.Height : 36.0;

        LogicalRect placement = ToolbarPlacementMath.ComputePlacement(
            selectionRect,
            Monitor,
            width,
            height);

        if (placement.IsEmpty)
        {
            ActionToolbar.Visibility = Visibility.Collapsed;
            ActionToolbarPlacement = LogicalRect.Empty;
            HideTransientFeedback();
            return;
        }

        Canvas.SetLeft(ActionToolbar, placement.X);
        Canvas.SetTop(ActionToolbar, placement.Y);
        ActionToolbarPlacement = placement;
        SyncTransientFeedbackPlacement(selectionRect);
    }

    private void InvalidateToolbarMeasureChain()
    {
        AnnotationGroupPanel.InvalidateMeasure();
        ActionGroupPanel.InvalidateMeasure();
        CustomActionsExtensionHost.InvalidateMeasure();
        ToolbarGroupDivider.InvalidateMeasure();
        PrimaryToolbarRow.InvalidateMeasure();
        if (ActionToolbar.Child is UIElement toolbarContent)
        {
            toolbarContent.InvalidateMeasure();
        }

        ActionToolbar.InvalidateMeasure();
    }

    private List<Button> CollectPrimaryToolbarButtons(bool visibleOnly)
    {
        OverlayToolbarPreferences effective = AppliedToolbarPreferences;
        List<Button> buttons = new(24);
        AppendGroupButtons(buttons, effective.AnnotationItems, visibleOnly);
        AppendGroupButtons(buttons, effective.ActionItems, visibleOnly);
        return buttons;
    }

    private void AppendGroupButtons(
        List<Button> destination,
        IReadOnlyList<OverlayToolbarItemEntry> entries,
        bool visibleOnly)
    {
        if (_toolbarButtonMap is null || _toolbarElementMap is null)
        {
            return;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            OverlayToolbarItemEntry entry = entries[i];
            if (!_toolbarElementMap.TryGetValue(entry.Id, out FrameworkElement? hostElement) ||
                !_toolbarButtonMap.TryGetValue(entry.Id, out Button? button))
            {
                continue;
            }

            if (visibleOnly && hostElement.Visibility != Visibility.Visible)
            {
                continue;
            }

            destination.Add(button);
        }
    }

    private static bool HasVisibleChild(Panel panel)
    {
        for (int i = 0; i < panel.Children.Count; i++)
        {
            if (panel.Children[i].Visibility == Visibility.Visible)
            {
                return true;
            }
        }

        return false;
    }
}
