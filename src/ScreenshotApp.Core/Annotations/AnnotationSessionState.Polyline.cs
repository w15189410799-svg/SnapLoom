using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 连续多点折线与折线箭头的单点定位状态机扩展（ClickPlacingPolyline，partial class）。
/// </summary>
public sealed partial class AnnotationSessionState
{
    public const float MinPolylineSegmentLengthPixels = AnnotationPolylineMath.MinPolylineSegmentLengthPixels;

    private readonly List<PixelPoint> _polylineFixedPoints = [];
    private PixelRect _activeSelectionBounds = PixelRect.Empty;
    private bool _lastStrokeLockAngle;
    private PixelPoint _lastAddedVertexRawCursor;
    private bool _hasLastAddedVertexRawCursor;

    public bool IsClickPlacingPolyline => IsClickPlacingLine;

    public IReadOnlyList<PixelPoint> ClickPlacingFixedPoints => _polylineFixedPoints;

    public int ClickPlacingFixedPointCount => _polylineFixedPoints.Count;

    /// <summary>
    /// 在连续多点定位态下追加新拐点：仅当距上一个固定顶点 >= MinPolylineSegmentLengthPixels 时写入并继续连线预览。
    /// </summary>
    public bool TryAddClickPlacingVertex(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        bool lockAngle = false)
    {
        if (!IsClickPlacingLine ||
            InProgressItem is not PolylineAnnotation polyline ||
            _polylineFixedPoints.Count == 0 ||
            selectionBounds.IsEmpty)
        {
            return false;
        }

        _activeSelectionBounds = selectionBounds;
        _lastStrokeLockAngle = lockAngle;
        PixelPoint rawCursor = new(physicalX, physicalY);
        PixelPoint clamped = ClampToBounds(physicalX, physicalY, selectionBounds);
        _lastRawStrokePoint = clamped;
        _lastUnclampedCursorPoint = rawCursor;

        PixelPoint lastFixed = _polylineFixedPoints[^1];
        PixelPoint candidate = lockAngle
            ? AnnotationStrokeMath.SnapLineEndTo45Degrees(lastFixed, rawCursor, selectionBounds)
            : clamped;

        if (!AnnotationPolylineMath.MeetsMinSegmentLength(lastFixed, candidate, MinPolylineSegmentLengthPixels))
        {
            InProgressItem = polyline with { Points = BuildClickPlacingPreviewPoints(candidate) };
            return false;
        }

        _polylineFixedPoints.Add(candidate);
        _lastAddedVertexRawCursor = rawCursor;
        _hasLastAddedVertexRawCursor = true;
        InProgressItem = polyline with { Points = _polylineFixedPoints.ToArray() };
        return true;
    }

    /// <summary>
    /// 右键 / Enter / 切工具 / 导出前收口连线态：
    /// 若已固定顶点 >= 2，仅提交已固定顶点（不含未落定的悬停预览尾巴）并进入活跃编辑态；若仅 1 个顶点则取消预览。
    /// </summary>
    public bool FinishOrCancelClickPlacingPolyline()
    {
        if (!IsClickPlacingLine || InProgressItem is not PolylineAnnotation polyline)
        {
            return false;
        }

        if (_polylineFixedPoints.Count < 2)
        {
            CancelStroke();
            return false;
        }

        float minLength = polyline is ArrowAnnotation ? MinArrowLengthPixels : MinLineLengthPixels;
        if (AnnotationPolylineMath.ComputeTotalLength(_polylineFixedPoints) < minLength)
        {
            CancelStroke();
            return false;
        }

        PolylineAnnotation committed = polyline with { Points = _polylineFixedPoints.ToArray() };
        InProgressItem = null;
        _activeStrokePoints.Clear();
        ResetClickPlacingPolylineState();
        _strokeExceededDragThreshold = false;

        PushCommitted(committed);
        return true;
    }

    /// <summary>
    /// 选区内左键双击快捷落最后一点并结束折线：按显示器 DPI 缩放去重容差对双击首击已落点去重（含 Shift 锁角场景），绝不写入零长度或错向尾巴。
    /// </summary>
    public bool FinishClickPlacingPolylineAtPoint(
        int physicalX,
        int physicalY,
        PixelRect selectionBounds,
        bool lockAngle = false,
        double dpiScale = 1.0)
    {
        if (!IsClickPlacingLine ||
            InProgressItem is not PolylineAnnotation ||
            _polylineFixedPoints.Count == 0 ||
            selectionBounds.IsEmpty)
        {
            return false;
        }

        PixelPoint rawCursor = new(physicalX, physicalY);
        bool isDuplicateOfLastClick = _hasLastAddedVertexRawCursor &&
                                      AnnotationPolylineMath.IsWithinDoubleClickDedupRadius(_lastAddedVertexRawCursor, rawCursor, dpiScale);
        if (!isDuplicateOfLastClick)
        {
            _ = TryAddClickPlacingVertex(physicalX, physicalY, selectionBounds, lockAngle);
        }

        return FinishOrCancelClickPlacingPolyline();
    }

    /// <summary>
    /// 连线中途 Backspace / Ctrl+Z 回退最后一个已固定拐点；若只剩起点则取消本次预览，绝不误撤更早的已提交标注。
    /// </summary>
    public bool StepBackClickPlacingVertex(PixelRect? selectionBounds = null, bool? lockAngle = null)
    {
        if (!IsClickPlacingLine || InProgressItem is not PolylineAnnotation polyline)
        {
            return false;
        }

        _hasLastAddedVertexRawCursor = false;

        if (_polylineFixedPoints.Count <= 1)
        {
            CancelStroke();
            return true;
        }

        _polylineFixedPoints.RemoveAt(_polylineFixedPoints.Count - 1);
        PixelRect bounds = selectionBounds is { IsEmpty: false } explicitBounds
            ? explicitBounds
            : _activeSelectionBounds;
        bool effectiveLockAngle = lockAngle ?? _lastStrokeLockAngle;
        _lastStrokeLockAngle = effectiveLockAngle;

        PixelPoint hoverPoint;
        if (!bounds.IsEmpty)
        {
            _activeSelectionBounds = bounds;
            PixelPoint lastFixed = _polylineFixedPoints[^1];
            hoverPoint = effectiveLockAngle
                ? AnnotationStrokeMath.SnapLineEndTo45Degrees(lastFixed, _lastUnclampedCursorPoint, bounds)
                : ClampToBounds(_lastUnclampedCursorPoint.X, _lastUnclampedCursorPoint.Y, bounds);
        }
        else
        {
            hoverPoint = _lastRawStrokePoint;
        }

        InProgressItem = polyline with { Points = BuildClickPlacingPreviewPoints(hoverPoint) };
        return true;
    }

    private void EnterClickPlacingPolyline(int physicalX, int physicalY, PixelRect selectionBounds, bool lockAngle)
    {
        _polylineFixedPoints.Clear();
        _polylineFixedPoints.Add(_strokeStart);
        _hasLastAddedVertexRawCursor = false;
        _activeSelectionBounds = selectionBounds;
        _lastStrokeLockAngle = lockAngle;
        IsClickPlacingLine = true;
        _ = UpdateClickPlacingPolylinePreview(physicalX, physicalY, selectionBounds, lockAngle);
    }

    private bool UpdateClickPlacingPolylinePreview(int physicalX, int physicalY, PixelRect selectionBounds, bool lockAngle)
    {
        if (!IsClickPlacingLine ||
            InProgressItem is not PolylineAnnotation polyline ||
            _polylineFixedPoints.Count == 0 ||
            selectionBounds.IsEmpty)
        {
            return false;
        }

        _activeSelectionBounds = selectionBounds;
        _lastStrokeLockAngle = lockAngle;
        PixelPoint rawCursor = new(physicalX, physicalY);
        PixelPoint clamped = ClampToBounds(physicalX, physicalY, selectionBounds);
        _lastRawStrokePoint = clamped;
        _lastUnclampedCursorPoint = rawCursor;

        PixelPoint anchor = _polylineFixedPoints[^1];
        PixelPoint resolvedHover = lockAngle
            ? AnnotationStrokeMath.SnapLineEndTo45Degrees(anchor, rawCursor, selectionBounds)
            : clamped;

        InProgressItem = polyline with { Points = BuildClickPlacingPreviewPoints(resolvedHover) };
        return true;
    }

    private bool UpdateClickPlacingPolylineConstraint(PixelRect selectionBounds, bool lockAngle)
    {
        if (!IsClickPlacingLine ||
            InProgressItem is not PolylineAnnotation polyline ||
            _polylineFixedPoints.Count == 0 ||
            selectionBounds.IsEmpty)
        {
            return false;
        }

        _activeSelectionBounds = selectionBounds;
        _lastStrokeLockAngle = lockAngle;
        PixelPoint anchor = _polylineFixedPoints[^1];
        PixelPoint resolvedHover = lockAngle
            ? AnnotationStrokeMath.SnapLineEndTo45Degrees(anchor, _lastUnclampedCursorPoint, selectionBounds)
            : _lastRawStrokePoint;

        PolylineAnnotation updated = polyline with { Points = BuildClickPlacingPreviewPoints(resolvedHover) };
        if (Equals(updated, polyline))
        {
            return false;
        }

        InProgressItem = updated;
        return true;
    }

    private void ConvertClickPlacingPolylineKind(AnnotationLineKind kind)
    {
        if (!IsClickPlacingLine || InProgressItem is not PolylineAnnotation preview || preview.LineKind == kind)
        {
            return;
        }

        InProgressItem = kind == AnnotationLineKind.Line
            ? new LineAnnotation(preview.Points, preview.Color, preview.StrokeWidth)
            : new ArrowAnnotation(preview.Points, preview.Color, preview.StrokeWidth);
    }

    private void FinalizePendingStrokeBeforeTransition()
    {
        if (IsClickPlacingLine)
        {
            _ = FinishOrCancelClickPlacingPolyline();
            return;
        }

        CancelStroke();
    }

    private void ResetClickPlacingPolylineState()
    {
        IsClickPlacingLine = false;
        _polylineFixedPoints.Clear();
        _hasLastAddedVertexRawCursor = false;
        _lastStrokeLockAngle = false;
    }

    private PixelPoint[] BuildClickPlacingPreviewPoints(PixelPoint hoverPoint)
    {
        if (_polylineFixedPoints.Count == 1)
        {
            return [_polylineFixedPoints[0], hoverPoint];
        }

        if (hoverPoint == _polylineFixedPoints[^1])
        {
            return _polylineFixedPoints.ToArray();
        }

        PixelPoint[] result = new PixelPoint[_polylineFixedPoints.Count + 1];
        _polylineFixedPoints.CopyTo(result);
        result[^1] = hoverPoint;
        return result;
    }
}
