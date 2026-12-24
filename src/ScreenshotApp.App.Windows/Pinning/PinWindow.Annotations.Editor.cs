using System.Windows;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图原地编辑态的工具条命令回调、布局同步与快照辅助（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    private void RefreshAnnotationEditUi(bool repositionToolbar)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        SyncAutoRedactionUxStateBeforeRender();

        _annotationCanvas?.SetInteractionState(
            _pinAnnotationCursorImagePoint,
            _pinHoveredAutoRedactedIndex,
            _isPinAutoRedactionPeekActive);
        _annotationCanvas?.InvalidateVisual();

        SyncInlineTextEditor();
        _annotationToolbar?.SyncState(_editSession, _dpiScaleX, CanSmartRedact, _isSmartRedacting);
        if (repositionToolbar)
        {
            SyncAnnotationToolbarPlacement();
        }

        UpdateAnnotationCursor();
    }

    internal void SyncAnnotationToolbarPlacement()
    {
        if (!_isAnnotationEditMode || _annotationToolbar is null || _isClosed || _isApplyingPhysicalBounds)
        {
            return;
        }

        PixelRect anchorBounds = _currentPhysicalBounds;
        MonitorInfo targetMonitor = ResolveMonitorForBounds(anchorBounds)
            ?? new MonitorInfo("FALLBACK", new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 96, 96, IsPrimary: true);

        (int toolbarW, int toolbarH) = _annotationToolbar.MeasureDesiredPhysicalSize(targetMonitor.ScaleX, targetMonitor.ScaleY);
        int gapPx = Math.Max(4, (int)Math.Round(PinAnnotationMath.DefaultToolbarGapPhysicalPixels * targetMonitor.ScaleY, MidpointRounding.AwayFromZero));
        PixelRect toolbarBounds = PinAnnotationMath.ComputeToolbarBounds(
            anchorBounds,
            toolbarW,
            toolbarH,
            targetMonitor,
            gapPx);
        _annotationToolbar.PresentNoActivate(toolbarBounds);
    }

    private void SyncAnnotationEditVisualsAfterGeometryChange()
    {
        if (!_isAnnotationEditMode || _annotationCanvas is null || _editSession is null)
        {
            return;
        }

        (double expectedW, double expectedH) = ComputeExpectedContentLogicalSize();
        _isAnnotationLayoutPending =
            AnnotationEditHost.ActualWidth <= 0 ||
            AnnotationEditHost.ActualHeight <= 0 ||
            Math.Abs(expectedW - AnnotationEditHost.ActualWidth) > 0.01 ||
            Math.Abs(expectedH - AnnotationEditHost.ActualHeight) > 0.01;
        _annotationCanvas.UpdateGeometry(expectedW, expectedH, _dpiScaleX, ImageScalingMode);
        SyncInlineTextEditor();
        SyncAnnotationToolbarPlacement();
    }

    private void OnAnnotationEditHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isAnnotationEditMode || _annotationCanvas is null || _editSession is null || _isApplyingPhysicalBounds)
        {
            return;
        }

        if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            _isAnnotationLayoutPending = false;
            _annotationCanvas.UpdateGeometry(e.NewSize.Width, e.NewSize.Height, _dpiScaleX, ImageScalingMode);
            SyncInlineTextEditor();
        }
    }

    private void EnsureAnnotationToolbarTopmost()
    {
        if (_isAnnotationEditMode && _annotationToolbar is { IsVisible: true, IsClosingOrClosed: false })
        {
            _annotationToolbar.BringToFrontNoActivate();
        }
    }

    private (double Width, double Height) GetAnnotationContentLogicalSize()
    {
        if (!_isAnnotationLayoutPending && AnnotationEditHost.ActualWidth > 0 && AnnotationEditHost.ActualHeight > 0)
        {
            return (AnnotationEditHost.ActualWidth, AnnotationEditHost.ActualHeight);
        }

        return ComputeExpectedContentLogicalSize();
    }

    private (double Width, double Height) ComputeExpectedContentLogicalSize()
    {
        double borderX = (BorderPhysicalPixels * 2.0) / _dpiScaleX;
        double borderY = (BorderPhysicalPixels * 2.0) / _dpiScaleY;
        return (
            Math.Max(1.0, DpiScaleMath.ToLogicalLength(_currentPhysicalBounds.Width, _dpiScaleX) - borderX),
            Math.Max(1.0, DpiScaleMath.ToLogicalLength(_currentPhysicalBounds.Height, _dpiScaleY) - borderY));
    }

    internal void HandleToolbarSelectToolGroup(AnnotationToolGroup group)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        ClearPendingPinAutoRedactionRemoval();
        _editSession.SelectToolGroup(group);
        RefreshAnnotationEditUi(repositionToolbar: true);
    }

    internal void HandleToolbarSetShapeKind(AnnotationShapeKind kind)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        _ = _editSession.SetShapeKind(kind);
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    internal void HandleToolbarSetShapeFillMode(AnnotationShapeFillMode fillMode)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        _ = _editSession.SetShapeFillMode(fillMode);
        RefreshAnnotationEditUi(repositionToolbar: true);
    }

    internal void HandleToolbarSetLineKind(AnnotationLineKind kind)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        _ = _editSession.SetLineKind(kind);
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    internal void HandleToolbarSetRegionDrawMode(AnnotationRegionDrawMode drawMode)
    {
        if (!_isAnnotationEditMode || _editSession is null ||
            !AnnotationToolMetadata.SupportsRegionDrawMode(_editSession.ActiveTool))
        {
            return;
        }

        _ = _editSession.SetRegionDrawMode(_editSession.ActiveTool, drawMode);
        RefreshAnnotationEditUi(repositionToolbar: true);
    }

    internal void HandleToolbarSetEraserMode(AnnotationEraserMode mode)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        _ = _editSession.SetEraserMode(mode);
        RefreshAnnotationEditUi(repositionToolbar: true);
    }

    internal void HandleToolbarSetSpotlightShape(AnnotationSpotlightShape shape)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        _ = _editSession.SetSpotlightShape(shape);
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    internal void HandleToolbarSetLoupeZoomFactor(float zoomFactor)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        _ = _editSession.SetLoupeZoomFactor(zoomFactor);
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    internal void HandleToolbarStepNumberAdjust(int delta)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        if (_editSession.AdjustActiveOrNextStepNumber(delta))
        {
            RefreshAnnotationEditUi(repositionToolbar: false);
        }
    }

    internal void HandleToolbarStepNumberReset()
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        if (_editSession.ResetActiveOrNextStepNumber())
        {
            RefreshAnnotationEditUi(repositionToolbar: false);
        }
    }

    internal void HandleToolbarSetSizePreset(AnnotationSizePreset preset)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        _editSession.SetSizePreset(preset, _dpiScaleX, ImageLocalBounds);
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    internal void HandleToolbarSetColor(AnnotationColor color)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        _editSession.SetColor(color);
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    private bool _hasPendingPinTextFontSizePreview;
    private float _pinTextFontSizePreviewBaselineSize;
    private string _pinTextFontSizePreviewBaselineFamily = AnnotationStyleMetrics.DefaultTextFontFamily;

    internal bool CanAdjustPinTextFontSizeByWheel()
    {
        return _isAnnotationEditMode &&
               _editSession is not null &&
               (_editSession.IsEditingText ||
                _editSession.ActiveTool == AnnotationTool.Text ||
                _editSession.ActiveAnnotation is TextAnnotation);
    }

    internal void HandleToolbarSetTextFontSize(float logicalFontSize)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        if (_hasPendingPinTextFontSizePreview || _editSession.IsPreviewingTextFontSize)
        {
            HandleToolbarCommitTextFontSizePreview();
        }

        float prevDefaultSize = _editSession.CurrentTextLogicalFontSize;
        string prevDefaultFamily = _editSession.CurrentTextFontFamily;
        _editSession.SetTextFontSize(logicalFontSize, _dpiScaleX, ImageLocalBounds);
        RefreshAnnotationEditUi(repositionToolbar: false);
        PersistPinTextStylePreferenceIfChanged(prevDefaultSize, prevDefaultFamily);
    }

    internal void HandleToolbarPreviewTextFontSize(float logicalFontSize)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        if (!_hasPendingPinTextFontSizePreview)
        {
            _hasPendingPinTextFontSizePreview = true;
            _pinTextFontSizePreviewBaselineSize = _editSession.CurrentTextLogicalFontSize;
            _pinTextFontSizePreviewBaselineFamily = _editSession.CurrentTextFontFamily;
        }

        _editSession.PreviewTextFontSize(logicalFontSize, _dpiScaleX, ImageLocalBounds);
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    internal void HandleToolbarCommitTextFontSizePreview()
    {
        if (!_hasPendingPinTextFontSizePreview && (_editSession is null || !_editSession.IsPreviewingTextFontSize))
        {
            return;
        }

        bool hadPending = _hasPendingPinTextFontSizePreview;
        float baselineSize = _pinTextFontSizePreviewBaselineSize;
        string baselineFamily = _pinTextFontSizePreviewBaselineFamily;
        _hasPendingPinTextFontSizePreview = false;

        if (_editSession is null)
        {
            return;
        }

        bool committedActiveEdit = _editSession.CommitPreviewTextFontSize();
        if (committedActiveEdit && _isAnnotationEditMode)
        {
            RefreshAnnotationEditUi(repositionToolbar: false);
        }

        if (hadPending)
        {
            PersistPinTextStylePreferenceIfChanged(baselineSize, baselineFamily);
        }
    }

    internal void HandleToolbarStepTextFontSize(int deltaSteps, float stepPixels = AnnotationStyleMetrics.DefaultFontSizeStep)
    {
        if (!_isAnnotationEditMode || _editSession is null || deltaSteps == 0)
        {
            return;
        }

        float current = _editSession.GetDisplayTextLogicalFontSize(_dpiScaleX);
        float next = AnnotationStyleMetrics.StepLogicalFontSize(current, deltaSteps, stepPixels);
        HandleToolbarSetTextFontSize(next);
    }

    internal void HandleToolbarSetTextFontFamily(string fontFamily)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        if (_hasPendingPinTextFontSizePreview || _editSession.IsPreviewingTextFontSize)
        {
            HandleToolbarCommitTextFontSizePreview();
        }

        float prevDefaultSize = _editSession.CurrentTextLogicalFontSize;
        string prevDefaultFamily = _editSession.CurrentTextFontFamily;
        _editSession.SetTextFontFamily(fontFamily, ImageLocalBounds);
        RefreshAnnotationEditUi(repositionToolbar: false);
        PersistPinTextStylePreferenceIfChanged(prevDefaultSize, prevDefaultFamily);
    }

    private void PersistPinTextStylePreferenceIfChanged(float previousLogicalSize, string previousFontFamily)
    {
        if (_editSession is null || _callbacks?.UpdateAnnotationPreferences is null)
        {
            return;
        }

        float currentSize = _editSession.CurrentTextLogicalFontSize;
        string currentFamily = _editSession.CurrentTextFontFamily;
        if (MathF.Abs(currentSize - previousLogicalSize) < 0.01f &&
            string.Equals(currentFamily, previousFontFamily, StringComparison.Ordinal))
        {
            return;
        }

        AnnotationPreferences baseline = (_callbacks.GetAnnotationPreferences?.Invoke() ?? new AnnotationPreferences()).Normalize();
        AnnotationPreferences updated = (baseline with
        {
            TextFontSize = currentSize,
            TextFontFamily = currentFamily
        }).Normalize();

        if (updated != baseline)
        {
            _callbacks.UpdateAnnotationPreferences(updated);
        }
    }

    internal void HandleToolbarUndo()
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        ClearPendingPinAutoRedactionRemoval();
        if (_editSession.Undo())
        {
            RefreshAnnotationEditUi(repositionToolbar: true);
        }
    }

    internal void SetPinAutoRedactionPeekActive(bool active)
    {
        bool canPeek = _isAnnotationEditMode &&
            _editSession is { IsEditingText: false, HasAnyAutoRedactedMosaic: true };
        bool next = active && canPeek;
        if (_isPinAutoRedactionPeekActive == next)
        {
            return;
        }

        _isPinAutoRedactionPeekActive = next;
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    private void ResetPinAnnotationInteractionState()
    {
        _pinAnnotationCursorImagePoint = null;
        _pinHoveredAutoRedactedIndex = -1;
        ClearPendingPinAutoRedactionRemoval();
        _isPinAutoRedactionPeekActive = false;
    }

    private void ClearPendingPinAutoRedactionRemoval()
    {
        _pinPendingRemoveAutoRedactedIndex = -1;
        _pinPendingRemoveStartedInNoneMode = false;
    }

    private void HandleAnnotationWindowDeactivated()
    {
        if (!_isAnnotationEditMode)
        {
            return;
        }

        bool changed = _isPinAutoRedactionPeekActive || _pinPendingRemoveAutoRedactedIndex >= 0;
        _isPinAutoRedactionPeekActive = false;
        ClearPendingPinAutoRedactionRemoval();
        ReleaseAnnotationMouseCaptureSilently();

        if (changed)
        {
            RefreshAnnotationEditUi(repositionToolbar: false);
        }
    }

    private void HandleAnnotationMouseLeave()
    {
        if (!_isAnnotationEditMode || _isCapturedForAnnotation)
        {
            return;
        }

        _pinAnnotationCursorImagePoint = null;
        _pinHoveredAutoRedactedIndex = -1;
        RefreshAnnotationEditUi(repositionToolbar: false);
    }

    internal void HandleToolbarRedo()
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        ClearPendingPinAutoRedactionRemoval();
        if (_editSession.Redo())
        {
            RefreshAnnotationEditUi(repositionToolbar: true);
        }
    }
}
