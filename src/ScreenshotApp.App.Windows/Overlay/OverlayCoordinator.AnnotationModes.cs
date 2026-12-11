using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Selection;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层协调器的标注大类、子类型与涂抹/拉框模式切换及偏好持久化通知（按职责拆分为 partial class）。
/// </summary>
public sealed partial class OverlayCoordinator
{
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
}
