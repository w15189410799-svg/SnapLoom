using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图窗外侧物理边磁吸收纳（Edge Tab）形态切换、悬停提亮、点击/拖离展开及快照导出/恢复（partial class）。
/// 复用当前 PinWindow 自身切换形态，严禁创建伴生窗口或安装全局鼠标钩子。
/// </summary>
public sealed partial class PinWindow
{
    private const byte EdgeTabIdleAlphaByte = 212;
    private const byte EdgeTabHoverAlphaByte = 245;

    private static readonly SolidColorBrush EdgeTabIdleBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x14, 0x22, 0x33));
    private static readonly SolidColorBrush EdgeTabHoverBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x1E, 0x3A, 0x5F));
    private static readonly SolidColorBrush EdgeTabIdleAccentBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush EdgeTabHoverAccentBrush = CreateFrozenBrush(Color.FromRgb(0x7D, 0xD3, 0xFC));
    private static readonly SolidColorBrush EdgeTabBorderBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Geometry EdgeTabExpandRightChevron = CreateFrozenGeometry("M 1.5,1.5 L 6.5,6 L 1.5,10.5");
    private static readonly Geometry EdgeTabExpandLeftChevron = CreateFrozenGeometry("M 6.5,1.5 L 1.5,6 L 6.5,10.5");

    private string _pinId = Guid.NewGuid().ToString("N");
    private PinDockEdge _dockEdge = PinDockEdge.None;
    private PixelRect _preDockBounds;
    private double _preDockScale = 1.0;
    private bool _preDockThumbnailCollapsed;
    private bool _isEdgeTabHovered;
    private bool _edgeTabClickCandidate;
    private PixelRect _edgeTabDragStartBounds;

    public string PinId => _pinId;

    public PinDockEdge DockEdge => _dockEdge;

    public bool IsDocked => _dockEdge != PinDockEdge.None;

    internal PixelRect PreDockBounds => _preDockBounds;

    internal double PreDockScale => _preDockScale;

    internal bool PreDockThumbnailCollapsed => _preDockThumbnailCollapsed;

    internal bool IsEdgeTabVisible => EdgeTabRoot.Visibility == Visibility.Visible;

    internal bool IsEdgeTabHovered => _isEdgeTabHovered;

    internal MenuItem DockLeftMenuItemControl => DockLeftMenuItem;

    internal MenuItem DockRightMenuItemControl => DockRightMenuItem;

    internal MenuItem UndockFromEdgeMenuItemControl => UndockFromEdgeMenuItem;

    internal void ApplyEdgeDock(PinDockEdge edge, PixelRect edgeTabPhysicalBounds)
    {
        HideForEdgeShelf(edge, edgeTabPhysicalBounds);
    }

    internal void HideForEdgeShelf(PinDockEdge edge, PixelRect shelfHandleBounds)
    {
        if (_isClosed || edge is not (PinDockEdge.Left or PinDockEdge.Right) || shelfHandleBounds.IsEmpty)
        {
            return;
        }

        if (_isAnnotationEditMode)
        {
            ExitAnnotationEditMode(commitPending: true);
        }

        CloseMarkerEditor(commit: true);
        ExitRulerMode();
        DismissComparePrompt();
        CancelPendingLeftDrag();

        if (!IsDocked)
        {
            if (!_isBatchHidden && IsVisible)
            {
                SyncPhysicalBoundsFromHwnd();
            }

            _preDockBounds = _currentPhysicalBounds;
            _preDockScale = _currentScale;
            _preDockThumbnailCollapsed = _isThumbnailCollapsed;
        }

        _dockEdge = edge;
        _currentPhysicalBounds = shelfHandleBounds;
        _isEdgeTabHovered = false;
        _edgeTabClickCandidate = false;

        HideStatusBadge();
        UpdateMarkerBadgeVisual();
        UpdateHoverControlsVisibility(isPointerInside: false);
        EnsureHandle();
        ApplyWin32OpacityAndClickThrough();

        if (IsVisible)
        {
            Hide();
        }
    }

    internal void PrepareHiddenForEdgeShelf()
    {
        if (_isClosed || !IsDocked)
        {
            return;
        }

        EnsureHandle();
        ApplyWin32OpacityAndClickThrough();
        if (IsVisible)
        {
            Hide();
        }
    }

    internal void SyncDockedShelfBounds(PinDockEdge edge, PixelRect shelfHandleBounds)
    {
        if (_isClosed || !IsDocked || edge is not (PinDockEdge.Left or PinDockEdge.Right) || shelfHandleBounds.IsEmpty)
        {
            return;
        }

        _dockEdge = edge;
        _currentPhysicalBounds = shelfHandleBounds;
    }

    internal void UpdateDockedTabBounds(PixelRect edgeTabPhysicalBounds)
    {
        if (_isClosed || !IsDocked || edgeTabPhysicalBounds.IsEmpty)
        {
            return;
        }

        _currentPhysicalBounds = edgeTabPhysicalBounds;
    }

    internal void ApplyEdgeUndock(PixelRect restoredPhysicalBounds, bool activate = true)
    {
        if (_isClosed || !IsDocked || restoredPhysicalBounds.IsEmpty)
        {
            return;
        }

        _dockEdge = PinDockEdge.None;
        _isEdgeTabHovered = false;
        _edgeTabClickCandidate = false;
        _isThumbnailCollapsed = _preDockThumbnailCollapsed;
        if (_preDockScale > 0d)
        {
            _currentScale = _preDockScale;
        }

        _currentPhysicalBounds = restoredPhysicalBounds;

        UpdateEdgeTabVisual();
        UpdateMarkerBadgeVisual();
        if (_isBatchHidden)
        {
            ApplyScaleVisualAndBounds();
            ApplyWin32OpacityAndClickThrough();
            UpdateBorderVisual();
            return;
        }

        UpdateScalingRenderMode();
        Present(activate: activate);
    }

    internal PinWorkspaceSnapshotItem ExportSnapshotItem(string imageFileName)
    {
        if (!_isBatchHidden && !IsDocked)
        {
            SyncPhysicalBoundsFromHwnd();
        }

        IReadOnlyList<AnnotationItem> snapshotAnnotations = GetAnnotationsForSnapshot();

        return new PinWorkspaceSnapshotItem
        {
            Id = _pinId,
            ImageFileName = imageFileName,
            PhysicalBounds = _currentPhysicalBounds,
            Scale = _currentScale,
            Opacity = _currentOpacity,
            IsClickThrough = _isClickThrough,
            IsThumbnailCollapsed = _isThumbnailCollapsed,
            PreCollapseBounds = _isThumbnailCollapsed && !_preCollapseBounds.IsEmpty ? _preCollapseBounds : null,
            PreCollapseScale = _isThumbnailCollapsed ? _preCollapseScale : null,
            DockEdge = _dockEdge,
            PreDockBounds = IsDocked && !_preDockBounds.IsEmpty ? _preDockBounds : null,
            PreDockScale = IsDocked ? _preDockScale : null,
            PreDockThumbnailCollapsed = IsDocked && _preDockThumbnailCollapsed,
            AnnotationsPayload = PinAnnotationPayloadCodec.Serialize(snapshotAnnotations),
            Marker = _marker.IsEmpty ? null : _marker,
            Image = _baseImage
        };
    }

    internal void RestoreLiveStateFromSnapshot(
        PinWorkspaceSnapshotItem item,
        PixelRect resolvedCurrentBounds,
        PixelRect? resolvedPreCollapseBounds,
        PixelRect? resolvedPreDockBounds,
        PinDockEdge resolvedDockEdge)
    {
        if (!string.IsNullOrWhiteSpace(item.Id))
        {
            _pinId = item.Id;
        }

        _currentOpacity = PinWindowMath.ClampOpacity(item.Opacity);
        _opacityBeforeClickThrough = null;
        _isClickThrough = item.IsClickThrough;

        _currentScale = Math.Clamp(item.Scale, _minScale, PinWindowMath.MaxScale);
        _isThumbnailCollapsed = item.IsThumbnailCollapsed;
        _preCollapseBounds = resolvedPreCollapseBounds ?? PixelRect.Empty;
        _preCollapseScale = item.PreCollapseScale is > 0d
            ? Math.Clamp(item.PreCollapseScale.Value, _minScale, PinWindowMath.MaxScale)
            : _currentScale;

        _dockEdge = resolvedDockEdge;
        _preDockBounds = resolvedDockEdge != PinDockEdge.None
            ? (resolvedPreDockBounds ?? resolvedCurrentBounds)
            : PixelRect.Empty;
        _preDockScale = item.PreDockScale is > 0d
            ? Math.Clamp(item.PreDockScale.Value, _minScale, PinWindowMath.MaxScale)
            : _currentScale;
        _preDockThumbnailCollapsed = resolvedDockEdge != PinDockEdge.None &&
            (item.PreDockThumbnailCollapsed || item.IsThumbnailCollapsed);

        _currentPhysicalBounds = resolvedCurrentBounds;
        _isEdgeTabHovered = false;
        _edgeTabClickCandidate = false;

        ApplyRestoredAnnotations(PinAnnotationPayloadCodec.Deserialize(item.AnnotationsPayload));
        ApplyRestoredMarker(item.Marker);
        UpdateEdgeTabVisual();
        UpdateScalingRenderMode();
        ApplyLogicalSizingForCurrentDpi();
        UpdateBorderVisual();
    }

    private void HandleDragMoveCompleted()
    {
        if (_isClosed)
        {
            return;
        }

        if (_isAnnotationEditMode)
        {
            SyncAnnotationToolbarPlacement();
            return;
        }

        if (IsDocked)
        {
            if (PinEdgeDockingMath.IsDragReleaseUndockTriggered(_dockEdge, _edgeTabDragStartBounds, _currentPhysicalBounds, _dpiScaleX))
            {
                _callbacks?.RequestUndock?.Invoke(this, _currentPhysicalBounds);
            }
            else
            {
                _callbacks?.RealignDockedWindow?.Invoke(this, _currentPhysicalBounds);
            }

            return;
        }

        _callbacks?.HandleDragReleased?.Invoke(this, _currentPhysicalBounds);
    }

    private void SetEdgeTabHovered(bool hovered)
    {
        if (!IsDocked || _isEdgeTabHovered == hovered)
        {
            return;
        }

        _isEdgeTabHovered = hovered;
        UpdateEdgeTabVisual();
        ApplyWin32OpacityAndClickThrough();
    }

    private void UpdateEdgeTabVisual()
    {
        if (!IsDocked)
        {
            EdgeTabRoot.Visibility = Visibility.Collapsed;
            PinImage.Visibility = Visibility.Visible;
            Cursor = Cursors.SizeAll;
            return;
        }

        PinImage.Visibility = Visibility.Collapsed;
        HoverCloseButton.Visibility = Visibility.Collapsed;
        EdgeTabRoot.Visibility = Visibility.Visible;
        Cursor = Cursors.Hand;

        EdgeTabRoot.Background = _isEdgeTabHovered ? EdgeTabHoverBackgroundBrush : EdgeTabIdleBackgroundBrush;
        EdgeTabAccentBar.Background = _isClickThrough
            ? ClickThroughBorderBrush
            : (_isEdgeTabHovered ? EdgeTabHoverAccentBrush : EdgeTabIdleAccentBrush);
        EdgeTabAccentBar.HorizontalAlignment = _dockEdge == PinDockEdge.Left
            ? HorizontalAlignment.Right
            : HorizontalAlignment.Left;
        EdgeTabChevron.Data = _dockEdge == PinDockEdge.Left
            ? EdgeTabExpandRightChevron
            : EdgeTabExpandLeftChevron;
    }

    private void SyncEdgeDockingMenuState()
    {
        if (IsDocked)
        {
            UndockFromEdgeMenuItem.Visibility = Visibility.Visible;
            DockLeftMenuItem.Visibility = Visibility.Collapsed;
            DockRightMenuItem.Visibility = Visibility.Collapsed;
            return;
        }

        UndockFromEdgeMenuItem.Visibility = Visibility.Collapsed;
        DockLeftMenuItem.Visibility = Visibility.Visible;
        DockRightMenuItem.Visibility = Visibility.Visible;
        DockLeftMenuItem.IsEnabled = !_isAnnotationEditMode && (_callbacks?.CanDockToEdge?.Invoke(this, PinDockEdge.Left) ?? false);
        DockRightMenuItem.IsEnabled = !_isAnnotationEditMode && (_callbacks?.CanDockToEdge?.Invoke(this, PinDockEdge.Right) ?? false);
    }

    private void OnDockLeftMenuItemClick(object sender, RoutedEventArgs e)
    {
        _callbacks?.RequestDockToEdge?.Invoke(this, PinDockEdge.Left);
    }

    private void OnDockRightMenuItemClick(object sender, RoutedEventArgs e)
    {
        _callbacks?.RequestDockToEdge?.Invoke(this, PinDockEdge.Right);
    }

    private void OnUndockFromEdgeMenuItemClick(object sender, RoutedEventArgs e)
    {
        _callbacks?.RequestUndock?.Invoke(this, null);
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        Geometry geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}
