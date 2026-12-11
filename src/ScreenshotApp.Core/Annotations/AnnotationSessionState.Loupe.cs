using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注状态机的局部放大镜（LoupeAnnotation）创建、倍率切换与双态微调扩展（partial class）。
/// </summary>
public sealed partial class AnnotationSessionState
{
    private bool _loupeDraggedBeyondClickThreshold;

    public float LoupeZoomFactor { get; private set; } = LoupeAnnotation.DefaultZoomFactor;

    public bool SetLoupeZoomFactor(float zoomFactor)
    {
        if (!float.IsFinite(zoomFactor) || zoomFactor <= 0f)
        {
            return false;
        }

        float normalized = AnnotationLoupeMath.NormalizeZoomPreset(zoomFactor);
        if (IsHistoricalSelectionActive)
        {
            return ApplyLoupeZoomFactorToActive(normalized);
        }

        bool changed = MathF.Abs(LoupeZoomFactor - normalized) > 0.001f;
        LoupeZoomFactor = normalized;

        if (InProgressItem is LoupeAnnotation inProgress && MathF.Abs(inProgress.ZoomFactor - normalized) > 0.001f)
        {
            InProgressItem = inProgress with { ZoomFactor = normalized };
        }

        _ = ApplyLoupeZoomFactorToActive(normalized);
        return changed;
    }

    private bool BeginLoupeStroke(PixelPoint clamped, PixelRect selectionBounds, double dpiScale)
    {
        _loupeDraggedBeyondClickThreshold = false;
        float defaultRadius = AnnotationLoupeMath.ComputeDefaultClickRadius(selectionBounds, dpiScale);
        float borderWidth = AnnotationStyleMetrics.GetLoupeBorderWidth(dpiScale);
        InProgressItem = new LoupeAnnotation(
            clamped,
            clamped,
            defaultRadius,
            LoupeZoomFactor,
            Color,
            borderWidth);
        return true;
    }

    private bool UpdateLoupeStroke(LoupeAnnotation loupe, PixelPoint rawCursor)
    {
        float dx = rawCursor.X - _strokeStart.X;
        float dy = rawCursor.Y - _strokeStart.Y;
        float dist = MathF.Sqrt((dx * dx) + (dy * dy));

        if (!_loupeDraggedBeyondClickThreshold)
        {
            if (dist < AnnotationLoupeMath.ClickPlaceDragThresholdPixels)
            {
                return false;
            }

            _loupeDraggedBeyondClickThreshold = true;
        }

        float nextRadius = Math.Clamp(dist, LoupeAnnotation.MinRadius, LoupeAnnotation.MaxRadius);
        if (MathF.Abs(nextRadius - loupe.Radius) < 0.05f)
        {
            return false;
        }

        InProgressItem = loupe with { Radius = nextRadius };
        return true;
    }

    private bool ApplyLoupeZoomFactorToActive(float zoomFactor)
    {
        return CommitDiscreteActiveEdit(active =>
            active is LoupeAnnotation loupe && MathF.Abs(loupe.ZoomFactor - zoomFactor) > 0.001f
                ? loupe with { ZoomFactor = zoomFactor }
                : null);
    }

    private bool TryApplyLoupeHandleEdit(
        AnnotationItem initialItem,
        PixelPoint rawCursor,
        int dx,
        int dy,
        PixelRect selectionBounds,
        out AnnotationItem? updated)
    {
        if (initialItem is not LoupeAnnotation initialLoupe)
        {
            updated = null;
            return false;
        }

        switch (_activeEditHandle)
        {
            case AnnotationEditHandle.Body:
                {
                    (PixelPoint nextLens, PixelPoint nextSource) = AnnotationEditMath.TranslateLoupeBodyClamped(
                        initialLoupe,
                        dx,
                        dy,
                        selectionBounds);
                    updated = initialLoupe with { LensCenter = nextLens, SourceCenter = nextSource };
                    return true;
                }

            case AnnotationEditHandle.LoupeSource:
                {
                    PixelPoint nextSource = AnnotationEditMath.MoveLoupeSourceClamped(
                        initialLoupe,
                        dx,
                        dy,
                        selectionBounds);
                    updated = initialLoupe with { SourceCenter = nextSource };
                    return true;
                }

            case AnnotationEditHandle.Top:
            case AnnotationEditHandle.Bottom:
            case AnnotationEditHandle.Left:
            case AnnotationEditHandle.Right:
                {
                    float nextRadius = AnnotationEditMath.ResizeLoupeRadius(initialLoupe, _activeEditHandle, rawCursor);
                    updated = initialLoupe with { Radius = nextRadius };
                    return true;
                }

            default:
                updated = null;
                return false;
        }
    }

    private void ResetLoupeStrokeState()
    {
        _loupeDraggedBeyondClickThreshold = false;
    }
}
