using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Selection;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层协调器的标注大类、子类型与涂抹/拉框模式切换及偏好持久化通知（按职责拆分为 partial class）。
/// </summary>
public sealed partial class OverlayCoordinator
{
    private bool _hasPendingTextFontSizePreview;
    private AnnotationPreferences? _textFontSizePreviewBaseline;

    internal void HandleSelectAnnotationToolGroup(AnnotationToolGroup group)
    {
        if (_activeSession is null || _activeSession.Phase != SelectionPhase.Selected || _activeSession.Selection.IsEmpty)
        {
            return;
        }

        ClearPendingAutoRedactionRemoval();
        _activeAnnotations.SelectToolGroup(group);
        RefreshAllOverlays();
    }

    internal void HandleSetShapeKind(AnnotationShapeKind kind)
    {
        if (_activeSession is null)
        {
            return;
        }

        AnnotationShapeKind previousPreference = _activeAnnotations.ShapeKind;
        _ = _activeAnnotations.SetShapeKind(kind);
        RefreshAllOverlays();
        if (_activeAnnotations.ShapeKind != previousPreference)
        {
            PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
        }
    }

    internal void HandleSetShapeFillMode(AnnotationShapeFillMode fillMode)
    {
        if (_activeSession is null)
        {
            return;
        }

        AnnotationShapeFillMode previousPreference = _activeAnnotations.ShapeFillMode;
        _ = _activeAnnotations.SetShapeFillMode(fillMode);
        RefreshAllOverlays();
        if (_activeAnnotations.ShapeFillMode != previousPreference)
        {
            PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
        }
    }

    internal void HandleSetLineKind(AnnotationLineKind kind)
    {
        if (_activeSession is null)
        {
            return;
        }

        AnnotationLineKind previousPreference = _activeAnnotations.LineKind;
        _ = _activeAnnotations.SetLineKind(kind);
        RefreshAllOverlays();
        if (_activeAnnotations.LineKind != previousPreference)
        {
            PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
        }
    }

    internal void HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode drawMode)
    {
        if (_activeSession is null)
        {
            return;
        }

        AnnotationTool activeTool = _activeAnnotations.ActiveTool;
        if (!AnnotationToolMetadata.SupportsRegionDrawMode(activeTool))
        {
            return;
        }

        HandleSetRegionDrawMode(activeTool, drawMode);
    }

    internal void HandleSetRegionDrawMode(AnnotationTool tool, AnnotationRegionDrawMode drawMode)
    {
        if (_activeSession is null || !AnnotationToolMetadata.SupportsRegionDrawMode(tool))
        {
            return;
        }

        bool changed = _activeAnnotations.SetRegionDrawMode(tool, drawMode);
        RefreshAllOverlays();
        if (changed)
        {
            PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
        }
    }

    internal void HandleSetEraserMode(AnnotationEraserMode mode)
    {
        if (_activeSession is null)
        {
            return;
        }

        bool changed = _activeAnnotations.SetEraserMode(mode);
        RefreshAllOverlays();
        if (changed)
        {
            PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
        }
    }

    internal void HandleSetSpotlightShape(AnnotationSpotlightShape shape)
    {
        if (_activeSession is null)
        {
            return;
        }

        AnnotationSpotlightShape previousPreference = _activeAnnotations.SpotlightShape;
        _ = _activeAnnotations.SetSpotlightShape(shape);
        RefreshAllOverlays();
        if (_activeAnnotations.SpotlightShape != previousPreference)
        {
            PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
        }
    }

    internal void HandleSetLoupeZoomFactor(float zoomFactor)
    {
        if (_activeSession is null)
        {
            return;
        }

        float previousPreference = _activeAnnotations.LoupeZoomFactor;
        _ = _activeAnnotations.SetLoupeZoomFactor(zoomFactor);
        RefreshAllOverlays();
        if (MathF.Abs(_activeAnnotations.LoupeZoomFactor - previousPreference) > 0.001f)
        {
            PreferencesChanged?.Invoke(CurrentAnnotationPreferences);
        }
    }

    internal void HandleStepNumberAdjust(int delta)
    {
        if (_activeSession is null)
        {
            return;
        }

        if (_activeAnnotations.AdjustActiveOrNextStepNumber(delta))
        {
            RefreshAllOverlays();
        }
    }

    internal void HandleStepNumberReset()
    {
        if (_activeSession is null)
        {
            return;
        }

        if (_activeAnnotations.ResetActiveOrNextStepNumber())
        {
            RefreshAllOverlays();
        }
    }

    internal bool CanAdjustTextFontSizeByWheel()
    {
        return _activeSession is { Phase: SelectionPhase.Selected } &&
               (_activeAnnotations.IsEditingText ||
                _activeAnnotations.ActiveTool == AnnotationTool.Text ||
                _activeAnnotations.ActiveAnnotation is TextAnnotation);
    }

    internal void HandleSetTextFontSize(float logicalFontSize, bool restoreTextEditorFocus = true)
    {
        if (_activeSession is null)
        {
            return;
        }

        if (_hasPendingTextFontSizePreview || _activeAnnotations.IsPreviewingTextFontSize)
        {
            HandleCommitTextFontSizePreview(restoreTextEditorFocus: false);
        }

        double dpiScale = ResolveActiveStyleDpiScale();
        AnnotationPreferences previousPreferences = CurrentAnnotationPreferences;
        _activeAnnotations.SetTextFontSize(logicalFontSize, dpiScale, _activeSession.Selection);
        RefreshAllOverlays();
        if (restoreTextEditorFocus && !HasAnyOpenTextStylePopupOnOverlays())
        {
            RestoreFocusToActiveTextEditor();
        }

        AnnotationPreferences updatedPreferences = CurrentAnnotationPreferences;
        if (updatedPreferences != previousPreferences)
        {
            PreferencesChanged?.Invoke(updatedPreferences);
        }
    }

    internal void HandlePreviewTextFontSize(float logicalFontSize)
    {
        if (_activeSession is null)
        {
            return;
        }

        if (!_hasPendingTextFontSizePreview)
        {
            _hasPendingTextFontSizePreview = true;
            _textFontSizePreviewBaseline = CurrentAnnotationPreferences;
        }

        double dpiScale = ResolveActiveStyleDpiScale();
        _activeAnnotations.PreviewTextFontSize(logicalFontSize, dpiScale, _activeSession.Selection);
        RefreshAllOverlays();
    }

    internal void HandleCommitTextFontSizePreview(bool restoreTextEditorFocus = false)
    {
        if (!_hasPendingTextFontSizePreview && !_activeAnnotations.IsPreviewingTextFontSize)
        {
            return;
        }

        AnnotationPreferences? baseline = _textFontSizePreviewBaseline;
        _hasPendingTextFontSizePreview = false;
        _textFontSizePreviewBaseline = null;

        bool committedActiveEdit = _activeAnnotations.CommitPreviewTextFontSize();
        if (committedActiveEdit && _activeSession is not null)
        {
            RefreshAllOverlays();
        }

        if (restoreTextEditorFocus && !HasAnyOpenTextStylePopupOnOverlays())
        {
            RestoreFocusToActiveTextEditor();
        }

        if (baseline is not null)
        {
            AnnotationPreferences updatedPreferences = CurrentAnnotationPreferences;
            if (updatedPreferences != baseline)
            {
                PreferencesChanged?.Invoke(updatedPreferences);
            }
        }
    }

    internal void HandleStepTextFontSize(int deltaSteps, float stepPixels = AnnotationStyleMetrics.DefaultFontSizeStep)
    {
        if (_activeSession is null || deltaSteps == 0)
        {
            return;
        }

        double dpiScale = ResolveActiveStyleDpiScale();
        float current = _activeAnnotations.GetDisplayTextLogicalFontSize(dpiScale);
        float next = AnnotationStyleMetrics.StepLogicalFontSize(current, deltaSteps, stepPixels);
        HandleSetTextFontSize(next);
    }

    internal void HandleSetTextFontFamily(string fontFamily)
    {
        if (_activeSession is null)
        {
            return;
        }

        if (_hasPendingTextFontSizePreview || _activeAnnotations.IsPreviewingTextFontSize)
        {
            HandleCommitTextFontSizePreview(restoreTextEditorFocus: false);
        }

        AnnotationPreferences previousPreferences = CurrentAnnotationPreferences;
        _activeAnnotations.SetTextFontFamily(fontFamily, _activeSession.Selection);
        RefreshAllOverlays();
        if (!HasAnyOpenTextStylePopupOnOverlays())
        {
            RestoreFocusToActiveTextEditor();
        }

        AnnotationPreferences updatedPreferences = CurrentAnnotationPreferences;
        if (updatedPreferences != previousPreferences)
        {
            PreferencesChanged?.Invoke(updatedPreferences);
        }
    }

    internal bool TryCloseOpenTextStylePopupsOnOverlays()
    {
        bool closedAny = false;
        for (int i = 0; i < _overlayWindows.Count; i++)
        {
            if (_overlayWindows[i].TryCloseOpenTextStylePopups())
            {
                closedAny = true;
            }
        }

        if (closedAny)
        {
            RestoreFocusToActiveTextEditor();
        }

        return closedAny;
    }

    private bool HasAnyOpenTextStylePopupOnOverlays()
    {
        for (int i = 0; i < _overlayWindows.Count; i++)
        {
            if (_overlayWindows[i].IsFontFamilyPopupOpen || _overlayWindows[i].IsFontSizePopupOpen)
            {
                return true;
            }
        }

        return false;
    }
}
