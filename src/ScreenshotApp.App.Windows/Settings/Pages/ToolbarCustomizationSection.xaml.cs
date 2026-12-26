using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class ToolbarCustomizationSection : UserControl
{
    private static readonly SolidColorBrush RowBgBrush = FreezeBrush(Color.FromRgb(0x16, 0x16, 0x1A));
    private static readonly SolidColorBrush RowDraggingBgBrush = FreezeBrush(Color.FromRgb(0x1F, 0x22, 0x2D));
    private static readonly SolidColorBrush RowBorderBrush = FreezeBrush(Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush RowDraggingBorderBrush = FreezeBrush(Color.FromArgb(0x99, 0x4B, 0x7B, 0xF5));
    private static readonly SolidColorBrush PreviewDividerBrush = FreezeBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ShortcutBgBrush = FreezeBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ShortcutFgBrush = FreezeBrush(Color.FromRgb(0x9A, 0x9A, 0xA6));
    private static readonly SolidColorBrush RequiredBadgeBgBrush = FreezeBrush(Color.FromArgb(0x1E, 0x4B, 0x7B, 0xF5));
    private static readonly SolidColorBrush RequiredBadgeFgBrush = FreezeBrush(Color.FromRgb(0x93, 0xC5, 0xFD));
    private static readonly SolidColorBrush GripBrush = FreezeBrush(Color.FromRgb(0x67, 0x67, 0x73));
    private static readonly SolidColorBrush PrimaryTextBrush = FreezeBrush(Color.FromRgb(0xF4, 0xF4, 0xF6));
    private static readonly SolidColorBrush DropIndicatorBrush = FreezeBrush(Color.FromRgb(0x4B, 0x7B, 0xF5));
    private static readonly Geometry GripDotsGeometry = CreateFrozenGeometry(
        "M 2.5,2.5 H 4.2 V 4.2 H 2.5 Z M 7.8,2.5 H 9.5 V 4.2 H 7.8 Z " +
        "M 2.5,6.8 H 4.2 V 8.5 H 2.5 Z M 7.8,6.8 H 9.5 V 8.5 H 7.8 Z " +
        "M 2.5,11.1 H 4.2 V 12.8 H 2.5 Z M 7.8,11.1 H 9.5 V 12.8 H 7.8 Z");

    private static readonly Dictionary<OverlayToolbarItemId, (string ResourceKey, bool IsFill)> IconResourceMap = new()
    {
        [OverlayToolbarItemId.Select] = ("IconSelectCursorGeometry", false),
        [OverlayToolbarItemId.Shape] = ("IconRectGeometry", false),
        [OverlayToolbarItemId.Line] = ("IconArrowGeometry", false),
        [OverlayToolbarItemId.Pen] = ("IconPenGeometry", false),
        [OverlayToolbarItemId.Highlighter] = ("IconHighlighterGeometry", false),
        [OverlayToolbarItemId.Mosaic] = ("IconMosaicGeometry", true),
        [OverlayToolbarItemId.Text] = ("IconTextGeometry", false),
        [OverlayToolbarItemId.Eraser] = ("IconEraserGeometry", false),
        [OverlayToolbarItemId.StepCounter] = ("IconStepCounterGeometry", false),
        [OverlayToolbarItemId.Spotlight] = ("IconSpotlightGeometry", false),
        [OverlayToolbarItemId.Loupe] = ("IconLoupeGeometry", false),
        [OverlayToolbarItemId.Undo] = ("IconUndoGeometry", false),
        [OverlayToolbarItemId.Redo] = ("IconRedoGeometry", false),

        [OverlayToolbarItemId.SmartRedact] = ("IconSmartRedactGeometry", false),
        [OverlayToolbarItemId.ExtractText] = ("IconExtractTextGeometry", false),
        [OverlayToolbarItemId.ScrollingCapture] = ("IconScrollingCaptureGeometry", false),
        [OverlayToolbarItemId.Recording] = ("IconRecordingGeometry", false),
        [OverlayToolbarItemId.Pin] = ("IconPinGeometry", false),
        [OverlayToolbarItemId.Beautify] = ("IconBeautifyGeometry", false),
        [OverlayToolbarItemId.Save] = ("IconSaveGeometry", false),
        [OverlayToolbarItemId.QuickSave] = ("IconQuickSaveFolderGeometry", false),
        [OverlayToolbarItemId.Enqueue] = ("IconEnqueueGeometry", false),
        [OverlayToolbarItemId.Cancel] = ("IconCancelGeometry", false),
        [OverlayToolbarItemId.Copy] = ("IconCopyOverlapRectsGeometry", false)
    };

    private readonly SettingsWindowBridge _bridge;
    private readonly List<ToolbarRowControls> _rowControls = [];
    private OverlayToolbarPreferences _preferences = OverlayToolbarPreferences.CreateDefault();
    private OverlayToolbarGroup _activeGroup = OverlayToolbarGroup.Annotation;
    private bool _hasRenderedOnce;
    private bool _isBinding;
    private Border? _previewGroupDivider;

    public ToolbarCustomizationSection(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
    }

    internal OverlayToolbarGroup ActiveGroup => _activeGroup;

    internal TextBlock EnabledCountTextControl => EnabledCountText;

    internal Button ResetDefaultButtonControl => ResetDefaultButton;

    internal RadioButton AnnotationGroupTabControl => AnnotationGroupTab;

    internal RadioButton ActionGroupTabControl => ActionGroupTab;

    internal StackPanel PreviewStripPanelControl => PreviewStripPanel;

    internal StackPanel ItemsListPanelControl => ItemsListPanel;

    internal bool IsPreviewGroupDividerVisible => _previewGroupDivider is { Visibility: Visibility.Visible };

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        OverlayToolbarPreferences incoming =
            (snapshot.OverlayToolbarPreferences ?? OverlayToolbarPreferences.CreateDefault()).Normalize();
        if (_hasRenderedOnce && incoming.Equals(_preferences))
        {
            return;
        }

        _preferences = incoming;
        _hasRenderedOnce = true;
        RebuildAll();
    }

    public void Cleanup()
    {
        ClearDragState();
        DetachAllRowHandlers();
        ItemsListPanel.Children.Clear();
        PreviewStripPanel.Children.Clear();
        _previewGroupDivider = null;
    }

    internal IReadOnlyList<OverlayToolbarItemId> GetPreviewItemIds()
    {
        List<OverlayToolbarItemId> ids = [];
        for (int i = 0; i < PreviewStripPanel.Children.Count; i++)
        {
            if (PreviewStripPanel.Children[i] is FrameworkElement { Tag: OverlayToolbarItemId id })
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    internal IReadOnlyList<OverlayToolbarItemId> GetDisplayedRowItemIds()
    {
        OverlayToolbarItemId[] ids = new OverlayToolbarItemId[_rowControls.Count];
        for (int i = 0; i < _rowControls.Count; i++)
        {
            ids[i] = _rowControls[i].Id;
        }

        return ids;
    }

    internal bool TryGetRowControls(
        OverlayToolbarItemId id,
        out Button moveUpButton,
        out Button moveDownButton,
        out CheckBox visibilityToggle)
    {
        for (int i = 0; i < _rowControls.Count; i++)
        {
            if (_rowControls[i].Id == id)
            {
                moveUpButton = _rowControls[i].MoveUpButton;
                moveDownButton = _rowControls[i].MoveDownButton;
                visibilityToggle = _rowControls[i].VisibilityToggle;
                return true;
            }
        }

        moveUpButton = null!;
        moveDownButton = null!;
        visibilityToggle = null!;
        return false;
    }

    private void RebuildAll()
    {
        _isBinding = true;
        try
        {
            int totalVisible = _preferences.GetVisibleCount();
            int totalItems = OverlayToolbarCatalog.AllItems.Count;
            int annotationVisible = _preferences.GetGroupVisibleCount(OverlayToolbarGroup.Annotation);
            int actionVisible = _preferences.GetGroupVisibleCount(OverlayToolbarGroup.Action);

            EnabledCountText.Text = string.Create(CultureInfo.InvariantCulture, $"{totalVisible} / {totalItems} 项");
            AnnotationGroupTab.Content = string.Create(
                CultureInfo.InvariantCulture,
                $"标注工具 ({annotationVisible}/{OverlayToolbarCatalog.AnnotationItems.Count})");
            ActionGroupTab.Content = string.Create(
                CultureInfo.InvariantCulture,
                $"输出与功能动作 ({actionVisible}/{OverlayToolbarCatalog.ActionItems.Count})");
            AnnotationGroupTab.IsChecked = _activeGroup == OverlayToolbarGroup.Annotation;
            ActionGroupTab.IsChecked = _activeGroup == OverlayToolbarGroup.Action;
            ResetDefaultButton.IsEnabled = !_preferences.IsDefault();

            RebuildPreviewStrip();
            RebuildItemsList();
        }
        finally
        {
            _isBinding = false;
        }
    }

    private void RebuildPreviewStrip()
    {
        PreviewStripPanel.Children.Clear();
        _previewGroupDivider = null;

        int addedAnnotation = AppendPreviewGroup(_preferences.AnnotationItems);
        int actionVisible = _preferences.GetGroupVisibleCount(OverlayToolbarGroup.Action);

        if (addedAnnotation > 0 && actionVisible > 0)
        {
            _previewGroupDivider = new Border
            {
                Width = 1,
                Height = 16,
                Margin = new Thickness(5, 0, 5, 0),
                Background = PreviewDividerBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            _ = PreviewStripPanel.Children.Add(_previewGroupDivider);
        }

        _ = AppendPreviewGroup(_preferences.ActionItems);
    }

    private int AppendPreviewGroup(IReadOnlyList<OverlayToolbarItemEntry> entries)
    {
        int added = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            OverlayToolbarItemEntry entry = entries[i];
            if (!entry.Visible || !OverlayToolbarCatalog.TryGetDescriptor(entry.Id, out OverlayToolbarItemDescriptor descriptor))
            {
                continue;
            }

            Border iconSlot = new()
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0.5, 0, 0.5, 0),
                CornerRadius = new CornerRadius(4),
                Background = Brushes.Transparent,
                Tag = entry.Id,
                ToolTip = $"{descriptor.DisplayName} ({descriptor.ShortcutHint})",
                Child = CreateVectorIconPath(entry.Id, opacity: 1.0)
            };
            _ = PreviewStripPanel.Children.Add(iconSlot);
            added++;
        }

        return added;
    }

    private Path CreateVectorIconPath(OverlayToolbarItemId id, double opacity)
    {
        (string resourceKey, bool isFill) = IconResourceMap[id];
        Path path = new()
        {
            Data = TryFindResource(resourceKey) as Geometry,
            Style = TryFindResource(isFill ? "VectorFillIcon16Style" : "VectorStrokeIcon16Style") as Style,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = opacity
        };
        TextElement.SetForeground(path, PrimaryTextBrush);
        return path;
    }

    private void CommitPreferences(OverlayToolbarPreferences next)
    {
        OverlayToolbarPreferences normalized = next.Normalize();
        if (normalized.Equals(_preferences))
        {
            return;
        }

        _preferences = normalized;
        _hasRenderedOnce = true;
        RebuildAll();
        _bridge.UpdateOverlayToolbarPreferences?.Invoke(normalized);
    }

    private void OnGroupTabChecked(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        OverlayToolbarGroup targetGroup = ReferenceEquals(sender, ActionGroupTab)
            ? OverlayToolbarGroup.Action
            : OverlayToolbarGroup.Annotation;
        if (targetGroup == _activeGroup)
        {
            return;
        }

        _activeGroup = targetGroup;
        _isBinding = true;
        try
        {
            RebuildItemsList();
        }
        finally
        {
            _isBinding = false;
        }
    }

    private void OnResetDefaultClick(object sender, RoutedEventArgs e)
    {
        CommitPreferences(OverlayToolbarPreferences.CreateDefault());
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        Geometry geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }

    private sealed class ToolbarRowControls
    {
        public required OverlayToolbarItemId Id { get; init; }

        public required int RowIndex { get; init; }

        public required Grid OuterHost { get; init; }

        public required Border RowBorder { get; init; }

        public required Border TopDropIndicator { get; init; }

        public required Border BottomDropIndicator { get; init; }

        public required Button MoveUpButton { get; init; }

        public required Button MoveDownButton { get; init; }

        public required CheckBox VisibilityToggle { get; init; }
    }
}
