using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 活跃矢量标注的命中区域与编辑控制点类型。
/// </summary>
public enum AnnotationEditHandle
{
    None,
    Body,
    LineStart,
    LineEnd,
    PolylineVertex,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left,
    LoupeSource
}

/// <summary>
/// 活跃矢量标注编辑的纯物理像素几何算法（命中容差、8 向缩放与翻转、端点锁角调整、整体平移边界钳位）。
/// 零 WPF/Win32 依赖，完整支持负坐标副屏与混合 DPI 缩放。
/// </summary>
public static partial class AnnotationEditMath
{
    public const int ClickPlaceDragThresholdPixels = 4;

    public static bool SupportsActiveEdit(AnnotationItem? item)
    {
        return item is ShapeAnnotation or PolylineAnnotation or TextAnnotation or StepAnnotation or SpotlightAnnotation or LoupeAnnotation;
    }

    public static float GetHandleHitRadius(double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        return (float)Math.Max(7.0, Math.Round(7.5 * scale, 1));
    }

    public static float GetBodyHitTolerance(double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        return (float)Math.Max(6.0, Math.Round(6.0 * scale, 1));
    }

    public static int GetSelectDragThresholdPixels(double dpiScale = 1.0)
    {
        double scale = NormalizeScale(dpiScale);
        return Math.Max(ClickPlaceDragThresholdPixels, (int)Math.Round(3.0 * scale, MidpointRounding.AwayFromZero));
    }

    public static bool ExceedsClickDragThreshold(PixelPoint start, PixelPoint current)
    {
        long dx = (long)current.X - start.X;
        long dy = (long)current.Y - start.Y;
        const long thresholdSq = (long)ClickPlaceDragThresholdPixels * ClickPlaceDragThresholdPixels;
        return ((dx * dx) + (dy * dy)) >= thresholdSq;
    }

    public static (AnnotationEditHandle Handle, PixelPoint Position)[] GetShapeHandlePoints(PixelRect bounds)
    {
        int midX = bounds.Left + (bounds.Width / 2);
        int midY = bounds.Top + (bounds.Height / 2);

        return
        [
            (AnnotationEditHandle.TopLeft, new PixelPoint(bounds.Left, bounds.Top)),
            (AnnotationEditHandle.TopRight, new PixelPoint(bounds.Right, bounds.Top)),
            (AnnotationEditHandle.BottomRight, new PixelPoint(bounds.Right, bounds.Bottom)),
            (AnnotationEditHandle.BottomLeft, new PixelPoint(bounds.Left, bounds.Bottom)),
            (AnnotationEditHandle.Top, new PixelPoint(midX, bounds.Top)),
            (AnnotationEditHandle.Right, new PixelPoint(bounds.Right, midY)),
            (AnnotationEditHandle.Bottom, new PixelPoint(midX, bounds.Bottom)),
            (AnnotationEditHandle.Left, new PixelPoint(bounds.Left, midY))
        ];
    }

    public static (AnnotationEditHandle Handle, PixelPoint Position)[] GetTextCornerHandlePoints(
        TextAnnotation text,
        double dpiScale = 1.0)
    {
        return GetTextCornerHandlePoints(GetTextFrameBounds(text, dpiScale));
    }

    public static (AnnotationEditHandle Handle, PixelPoint Position)[] GetTextCornerHandlePoints(PixelRect frameBounds)
    {
        return
        [
            (AnnotationEditHandle.TopLeft, new PixelPoint(frameBounds.Left, frameBounds.Top)),
            (AnnotationEditHandle.TopRight, new PixelPoint(frameBounds.Right, frameBounds.Top)),
            (AnnotationEditHandle.BottomRight, new PixelPoint(frameBounds.Right, frameBounds.Bottom)),
            (AnnotationEditHandle.BottomLeft, new PixelPoint(frameBounds.Left, frameBounds.Bottom))
        ];
    }

    public static PixelRect GetTextFrameBounds(TextAnnotation text, double dpiScale = 1.0)
    {
        ArgumentNullException.ThrowIfNull(text);

        PixelRect textBounds = AnnotationTextMetrics.MeasureTextBounds(text);
        double scale = NormalizeScale(dpiScale);
        int padX = Math.Max(3, (int)Math.Round(4.0 * scale, MidpointRounding.AwayFromZero));
        int padY = Math.Max(2, (int)Math.Round(3.0 * scale, MidpointRounding.AwayFromZero));

        return new PixelRect(
            textBounds.Left - padX,
            textBounds.Top - padY,
            textBounds.Width + (padX * 2),
            textBounds.Height + (padY * 2));
    }

    public static bool IsTextCornerHandle(AnnotationEditHandle handle)
    {
        return handle is AnnotationEditHandle.TopLeft
            or AnnotationEditHandle.TopRight
            or AnnotationEditHandle.BottomRight
            or AnnotationEditHandle.BottomLeft;
    }

    public static AnnotationEditHandle HitTest(
        AnnotationItem? item,
        int physicalX,
        int physicalY,
        double dpiScale = 1.0)
    {
        return HitTestDetailed(item, physicalX, physicalY, dpiScale).Handle;
    }

    public static AnnotationEditHit HitTestDetailed(
        AnnotationItem? item,
        int physicalX,
        int physicalY,
        double dpiScale = 1.0)
    {
        if (item is null)
        {
            return AnnotationEditHit.None;
        }

        float handleRadius = GetHandleHitRadius(dpiScale);
        float bodyTolerance = GetBodyHitTolerance(dpiScale);

        return item switch
        {
            PolylineAnnotation polyline => AnnotationPolylineMath.HitTestPolyline(
                polyline.Points,
                polyline.StrokeWidth,
                isArrow: polyline is ArrowAnnotation,
                physicalX,
                physicalY,
                handleRadius,
                bodyTolerance),
            ShapeAnnotation shape => new AnnotationEditHit(HitTestShape(shape, physicalX, physicalY, handleRadius, bodyTolerance)),
            TextAnnotation text => new AnnotationEditHit(HitTestText(text, physicalX, physicalY, handleRadius, bodyTolerance, dpiScale)),
            StepAnnotation step => new AnnotationEditHit(HitTestStep(step, physicalX, physicalY, handleRadius, bodyTolerance)),
            SpotlightAnnotation spotlight => new AnnotationEditHit(HitTestSpotlight(spotlight, physicalX, physicalY, handleRadius, bodyTolerance)),
            LoupeAnnotation loupe => new AnnotationEditHit(HitTestLoupe(loupe, physicalX, physicalY, handleRadius, bodyTolerance)),
            _ => AnnotationEditHit.None
        };
    }

    /// <summary>
    /// 仅检测可编辑矢量标注的本体/边框区域（跳过控制锚点检测，用于选择工具逆序回选历史未选中标注与“选中 + 平移”）。
    /// </summary>
    public static bool HitTestBody(
        AnnotationItem? item,
        int physicalX,
        int physicalY,
        double dpiScale = 1.0)
    {
        if (item is null)
        {
            return false;
        }

        float bodyTolerance = GetBodyHitTolerance(dpiScale);

        return item switch
        {
            PolylineAnnotation polyline => AnnotationPolylineMath.HitTestPolylineBody(
                polyline.Points,
                polyline.StrokeWidth,
                isArrow: polyline is ArrowAnnotation,
                physicalX,
                physicalY,
                bodyTolerance),
            ShapeAnnotation shape => HitTestShapeBody(shape, physicalX, physicalY, bodyTolerance),
            TextAnnotation text => HitTestTextBody(text, physicalX, physicalY, bodyTolerance),
            StepAnnotation step => HitTestStepBody(step, physicalX, physicalY, bodyTolerance),
            SpotlightAnnotation spotlight => HitTestSpotlightBody(spotlight, physicalX, physicalY, bodyTolerance),
            LoupeAnnotation loupe => HitTestLoupeBody(loupe, physicalX, physicalY, bodyTolerance),
            _ => false
        };
    }

    public static PixelRect TranslateRectClamped(PixelRect initial, int deltaX, int deltaY, PixelRect clipBounds)
    {
        if (initial.IsEmpty || clipBounds.IsEmpty)
        {
            return initial;
        }

        int width = Math.Min(initial.Width, clipBounds.Width);
        int height = Math.Min(initial.Height, clipBounds.Height);
        int maxLeft = Math.Max(clipBounds.Left, clipBounds.Right - width);
        int maxTop = Math.Max(clipBounds.Top, clipBounds.Bottom - height);

        int newLeft = Math.Clamp(initial.Left + deltaX, clipBounds.Left, maxLeft);
        int newTop = Math.Clamp(initial.Top + deltaY, clipBounds.Top, maxTop);
        return new PixelRect(newLeft, newTop, width, height);
    }

    public static (PixelPoint Start, PixelPoint End) TranslateLineClamped(
        PixelPoint initialStart,
        PixelPoint initialEnd,
        int deltaX,
        int deltaY,
        PixelRect clipBounds)
    {
        if (clipBounds.IsEmpty)
        {
            return (initialStart, initialEnd);
        }

        int minX = Math.Min(initialStart.X, initialEnd.X);
        int maxX = Math.Max(initialStart.X, initialEnd.X);
        int minY = Math.Min(initialStart.Y, initialEnd.Y);
        int maxY = Math.Max(initialStart.Y, initialEnd.Y);

        int minAllowedDx = clipBounds.Left - minX;
        int maxAllowedDx = (clipBounds.Right - 1) - maxX;
        int minAllowedDy = clipBounds.Top - minY;
        int maxAllowedDy = (clipBounds.Bottom - 1) - maxY;

        int clampedDx = minAllowedDx <= maxAllowedDx
            ? Math.Clamp(deltaX, minAllowedDx, maxAllowedDx)
            : minAllowedDx;
        int clampedDy = minAllowedDy <= maxAllowedDy
            ? Math.Clamp(deltaY, minAllowedDy, maxAllowedDy)
            : minAllowedDy;

        PixelPoint nextStart = ClampPoint(initialStart.X + clampedDx, initialStart.Y + clampedDy, clipBounds);
        PixelPoint nextEnd = ClampPoint(initialEnd.X + clampedDx, initialEnd.Y + clampedDy, clipBounds);
        return (nextStart, nextEnd);
    }

    public static PixelPoint TranslateTextAnchorClamped(
        TextAnnotation initialText,
        int deltaX,
        int deltaY,
        PixelRect clipBounds)
    {
        ArgumentNullException.ThrowIfNull(initialText);

        if (clipBounds.IsEmpty)
        {
            return initialText.Anchor;
        }

        PixelRect measured = AnnotationTextMetrics.MeasureTextBounds(initialText);
        int maxLeft = Math.Max(clipBounds.Left, clipBounds.Right - measured.Width);
        int maxTop = Math.Max(clipBounds.Top, clipBounds.Bottom - measured.Height);

        int newX = Math.Clamp(initialText.Anchor.X + deltaX, clipBounds.Left, maxLeft);
        int newY = Math.Clamp(initialText.Anchor.Y + deltaY, clipBounds.Top, maxTop);
        return new PixelPoint(newX, newY);
    }

    /// <summary>
    /// 基于初始文字快照与初始包围盒，按四角控制点拖拽位移计算等比字号缩放（10–144 逻辑 px 钳位），
    /// 重新测量后反推 Anchor 锚定对角固定点不漂移，并执行边界钳位防出选区。
    /// </summary>
    public static TextAnnotation ResizeTextByCornerHandle(
        TextAnnotation initialText,
        PixelRect initialBounds,
        AnnotationEditHandle handle,
        PixelPoint dragStart,
        PixelPoint rawCursor,
        PixelRect clipBounds,
        double styleDpiScale = 1.0)
    {
        ArgumentNullException.ThrowIfNull(initialText);

        if (!IsTextCornerHandle(handle))
        {
            return initialText;
        }

        PixelRect baseBounds = initialBounds.IsEmpty
            ? AnnotationTextMetrics.MeasureTextBounds(initialText)
            : initialBounds;
        double baseWidth = Math.Max(12.0, baseBounds.Width);
        double baseHeight = Math.Max(12.0, baseBounds.Height);

        int dx = rawCursor.X - dragStart.X;
        int dy = rawCursor.Y - dragStart.Y;
        if (dx == 0 && dy == 0)
        {
            return initialText;
        }

        (double signX, double signY) = handle switch
        {
            AnnotationEditHandle.TopLeft => (-1.0, -1.0),
            AnnotationEditHandle.TopRight => (1.0, -1.0),
            AnnotationEditHandle.BottomLeft => (-1.0, 1.0),
            _ => (1.0, 1.0)
        };

        double scaleX = Math.Max(0.0, (baseWidth + (signX * dx)) / baseWidth);
        double scaleY = Math.Max(0.0, (baseHeight + (signY * dy)) / baseHeight);
        double scaleFactor = (scaleX + scaleY) * 0.5;

        double safeDpiScale = NormalizeScale(styleDpiScale);
        double initialLogicalSize = Math.Max(1.0, initialText.FontSize) / safeDpiScale;
        float clampedLogicalSize = AnnotationStyleMetrics.ClampLogicalFontSize((float)(initialLogicalSize * scaleFactor));
        float targetPhysicalSize = AnnotationStyleMetrics.GetPhysicalFontSize(clampedLogicalSize, safeDpiScale);

        if (MathF.Abs(targetPhysicalSize - initialText.FontSize) < 0.01f)
        {
            return initialText;
        }

        TextAnnotation resizedCandidate = initialText with { FontSize = targetPhysicalSize };
        PixelRect nextBounds = AnnotationTextMetrics.MeasureTextBounds(resizedCandidate);

        int anchorX = handle is AnnotationEditHandle.TopLeft or AnnotationEditHandle.BottomLeft
            ? baseBounds.Right - nextBounds.Width
            : baseBounds.Left;
        int anchorY = handle is AnnotationEditHandle.TopLeft or AnnotationEditHandle.TopRight
            ? baseBounds.Bottom - nextBounds.Height
            : baseBounds.Top;

        TextAnnotation positioned = resizedCandidate with { Anchor = new PixelPoint(anchorX, anchorY) };
        if (clipBounds.IsEmpty)
        {
            return positioned;
        }

        PixelPoint clampedAnchor = AnnotationTextMetrics.ClampTextAnchor(positioned, clipBounds);
        return positioned with { Anchor = clampedAnchor };
    }

    public static PixelPoint ComputeUpdatedLineEndpoint(
        PixelPoint fixedAnchor,
        PixelPoint rawCursor,
        PixelRect clipBounds,
        bool lockAngle)
    {
        if (clipBounds.IsEmpty)
        {
            return rawCursor;
        }

        return lockAngle
            ? AnnotationStrokeMath.SnapLineEndTo45Degrees(fixedAnchor, rawCursor, clipBounds)
            : ClampPoint(rawCursor.X, rawCursor.Y, clipBounds);
    }

    public static PixelRect ResizeShapeBounds(
        PixelRect initial,
        AnnotationEditHandle handle,
        PixelPoint rawCursor,
        PixelRect clipBounds,
        bool lockAspectRatio)
    {
        if (initial.IsEmpty || clipBounds.IsEmpty)
        {
            return initial;
        }

        int leftPx = Math.Clamp(initial.Left, clipBounds.Left, clipBounds.Right - 1);
        int rightPx = Math.Clamp(initial.Right - 1, clipBounds.Left, clipBounds.Right - 1);
        int topPx = Math.Clamp(initial.Top, clipBounds.Top, clipBounds.Bottom - 1);
        int bottomPx = Math.Clamp(initial.Bottom - 1, clipBounds.Top, clipBounds.Bottom - 1);

        switch (handle)
        {
            case AnnotationEditHandle.TopLeft:
                return AnnotationShapeMath.ComputeShapeBounds(new PixelPoint(rightPx, bottomPx), rawCursor, clipBounds, lockAspectRatio);

            case AnnotationEditHandle.TopRight:
                return AnnotationShapeMath.ComputeShapeBounds(new PixelPoint(leftPx, bottomPx), rawCursor, clipBounds, lockAspectRatio);

            case AnnotationEditHandle.BottomRight:
                return AnnotationShapeMath.ComputeShapeBounds(new PixelPoint(leftPx, topPx), rawCursor, clipBounds, lockAspectRatio);

            case AnnotationEditHandle.BottomLeft:
                return AnnotationShapeMath.ComputeShapeBounds(new PixelPoint(rightPx, topPx), rawCursor, clipBounds, lockAspectRatio);

            case AnnotationEditHandle.Left:
                return ResizeHorizontalEdge(rightPx, defaultSignX: -1, topPx, bottomPx, rawCursor.X, clipBounds, lockAspectRatio);

            case AnnotationEditHandle.Right:
                return ResizeHorizontalEdge(leftPx, defaultSignX: 1, topPx, bottomPx, rawCursor.X, clipBounds, lockAspectRatio);

            case AnnotationEditHandle.Top:
                return ResizeVerticalEdge(bottomPx, defaultSignY: -1, leftPx, rightPx, rawCursor.Y, clipBounds, lockAspectRatio);

            case AnnotationEditHandle.Bottom:
                return ResizeVerticalEdge(topPx, defaultSignY: 1, leftPx, rightPx, rawCursor.Y, clipBounds, lockAspectRatio);

            default:
                return initial;
        }
    }

    private static PixelRect ResizeHorizontalEdge(
        int fixedX,
        int defaultSignX,
        int topPx,
        int bottomPx,
        int rawCursorX,
        PixelRect clipBounds,
        bool lockAspectRatio)
    {
        if (!lockAspectRatio)
        {
            int clampedX = Math.Clamp(rawCursorX, clipBounds.Left, clipBounds.Right - 1);
            int left = Math.Min(fixedX, clampedX);
            int right = Math.Max(fixedX, clampedX) + 1;
            return new PixelRect(left, topPx, right - left, bottomPx - topPx + 1);
        }

        long dx = (long)rawCursorX - fixedX;
        int signX = dx > 0 ? 1 : (dx < 0 ? -1 : defaultSignX);
        int maxSpanX = signX > 0 ? (clipBounds.Right - 1) - fixedX : fixedX - clipBounds.Left;
        int maxSide = Math.Max(1, Math.Min(maxSpanX + 1, clipBounds.Height));
        int side = (int)Math.Clamp(Math.Abs(dx) + 1L, 1L, maxSide);

        int newLeft = signX > 0 ? fixedX : fixedX - side + 1;
        double centerY = (topPx + bottomPx) * 0.5;
        int idealTop = (int)Math.Round(centerY - ((side - 1) * 0.5), MidpointRounding.AwayFromZero);
        int newTop = Math.Clamp(idealTop, clipBounds.Top, clipBounds.Bottom - side);
        return new PixelRect(newLeft, newTop, side, side);
    }

    private static PixelRect ResizeVerticalEdge(
        int fixedY,
        int defaultSignY,
        int leftPx,
        int rightPx,
        int rawCursorY,
        PixelRect clipBounds,
        bool lockAspectRatio)
    {
        if (!lockAspectRatio)
        {
            int clampedY = Math.Clamp(rawCursorY, clipBounds.Top, clipBounds.Bottom - 1);
            int top = Math.Min(fixedY, clampedY);
            int bottom = Math.Max(fixedY, clampedY) + 1;
            return new PixelRect(leftPx, top, rightPx - leftPx + 1, bottom - top);
        }

        long dy = (long)rawCursorY - fixedY;
        int signY = dy > 0 ? 1 : (dy < 0 ? -1 : defaultSignY);
        int maxSpanY = signY > 0 ? (clipBounds.Bottom - 1) - fixedY : fixedY - clipBounds.Top;
        int maxSide = Math.Max(1, Math.Min(maxSpanY + 1, clipBounds.Width));
        int side = (int)Math.Clamp(Math.Abs(dy) + 1L, 1L, maxSide);

        int newTop = signY > 0 ? fixedY : fixedY - side + 1;
        double centerX = (leftPx + rightPx) * 0.5;
        int idealLeft = (int)Math.Round(centerX - ((side - 1) * 0.5), MidpointRounding.AwayFromZero);
        int newLeft = Math.Clamp(idealLeft, clipBounds.Left, clipBounds.Right - side);
        return new PixelRect(newLeft, newTop, side, side);
    }

    private static AnnotationEditHandle HitTestShape(
        ShapeAnnotation shape,
        int px,
        int py,
        float handleRadius,
        float bodyTolerance)
    {
        if (shape.Bounds.IsEmpty)
        {
            return AnnotationEditHandle.None;
        }

        (AnnotationEditHandle Handle, PixelPoint Position)[] handles = GetShapeHandlePoints(shape.Bounds);
        float handleRadiusSq = handleRadius * handleRadius;

        // 优先命中 4 个角锚点（小图形时避免被边中点遮挡），再命中 4 个边中点。
        AnnotationEditHandle bestHandle = FindClosestHandle(handles, 0, 4, px, py, handleRadiusSq);
        if (bestHandle != AnnotationEditHandle.None)
        {
            return bestHandle;
        }

        bestHandle = FindClosestHandle(handles, 4, 4, px, py, handleRadiusSq);
        if (bestHandle != AnnotationEditHandle.None)
        {
            return bestHandle;
        }

        return HitTestShapeBody(shape, px, py, bodyTolerance)
            ? AnnotationEditHandle.Body
            : AnnotationEditHandle.None;
    }

    private static bool HitTestShapeBody(ShapeAnnotation shape, int px, int py, float bodyTolerance)
    {
        if (shape.Bounds.IsEmpty)
        {
            return false;
        }

        ShapeRenderGeometry geom = AnnotationShapeMath.ComputeShapeRenderGeometry(
            shape.Bounds,
            shape.StrokeWidth,
            shape.FillMode,
            shape.ShapeKind);
        float strokeTol = MathF.Max(bodyTolerance, (shape.StrokeWidth * 0.5f) + 3f);

        switch (shape.ShapeKind)
        {
            case AnnotationShapeKind.Rectangle:
                if (shape.FillMode == AnnotationShapeFillMode.Fill)
                {
                    return px >= shape.Bounds.Left - bodyTolerance &&
                           px <= shape.Bounds.Right + bodyTolerance &&
                           py >= shape.Bounds.Top - bodyTolerance &&
                           py <= shape.Bounds.Bottom + bodyTolerance;
                }

                return DistanceToRectBorder(px, py, geom.Left, geom.Top, geom.Right, geom.Bottom) <= strokeTol;

            case AnnotationShapeKind.RoundedRectangle:
                float sd = SignedDistanceToRoundedRect(px, py, geom);
                return shape.FillMode == AnnotationShapeFillMode.Fill
                    ? sd <= bodyTolerance
                    : MathF.Abs(sd) <= strokeTol;

            case AnnotationShapeKind.Ellipse:
                return HitTestEllipse(px, py, geom, shape.FillMode, bodyTolerance, strokeTol);

            default:
                return false;
        }
    }

    private static AnnotationEditHandle HitTestText(
        TextAnnotation text,
        int px,
        int py,
        float handleRadius,
        float bodyTolerance,
        double dpiScale)
    {
        (AnnotationEditHandle Handle, PixelPoint Position)[] corners = GetTextCornerHandlePoints(text, dpiScale);
        AnnotationEditHandle cornerHit = FindClosestHandle(corners, 0, corners.Length, px, py, handleRadius * handleRadius);
        if (cornerHit != AnnotationEditHandle.None)
        {
            return cornerHit;
        }

        return HitTestTextBody(text, px, py, bodyTolerance)
            ? AnnotationEditHandle.Body
            : AnnotationEditHandle.None;
    }

    private static bool HitTestTextBody(TextAnnotation text, int px, int py, float bodyTolerance)
    {
        PixelRect bounds = AnnotationTextMetrics.MeasureTextBounds(text);
        int pad = (int)MathF.Ceiling(bodyTolerance);
        return px >= bounds.Left - pad &&
               px < bounds.Right + pad &&
               py >= bounds.Top - pad &&
               py < bounds.Bottom + pad;
    }

    private static AnnotationEditHandle FindClosestHandle(
        (AnnotationEditHandle Handle, PixelPoint Position)[] handles,
        int startIndex,
        int count,
        int px,
        int py,
        float maxDistSq)
    {
        AnnotationEditHandle best = AnnotationEditHandle.None;
        float bestDistSq = maxDistSq;

        for (int i = startIndex; i < startIndex + count; i++)
        {
            PixelPoint pos = handles[i].Position;
            float distSq = DistanceSquared(px, py, pos.X, pos.Y);
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                best = handles[i].Handle;
            }
        }

        return best;
    }

    private static float DistanceToRectBorder(float px, float py, float left, float top, float right, float bottom)
    {
        float dTop = DistanceSquaredToSegment(px, py, left, top, right, top);
        float dBottom = DistanceSquaredToSegment(px, py, left, bottom, right, bottom);
        float dLeft = DistanceSquaredToSegment(px, py, left, top, left, bottom);
        float dRight = DistanceSquaredToSegment(px, py, right, top, right, bottom);
        return MathF.Sqrt(MathF.Min(MathF.Min(dTop, dBottom), MathF.Min(dLeft, dRight)));
    }

    private static float SignedDistanceToRoundedRect(float px, float py, ShapeRenderGeometry geom)
    {
        float cx = (geom.Left + geom.Right) * 0.5f;
        float cy = (geom.Top + geom.Bottom) * 0.5f;
        float hx = geom.Width * 0.5f;
        float hy = geom.Height * 0.5f;
        float r = Math.Clamp(geom.CornerRadius, 0f, MathF.Min(hx, hy));

        float qx = MathF.Abs(px - cx) - (hx - r);
        float qy = MathF.Abs(py - cy) - (hy - r);
        float outX = MathF.Max(qx, 0f);
        float outY = MathF.Max(qy, 0f);
        float outsideDist = MathF.Sqrt((outX * outX) + (outY * outY));
        float insideDist = MathF.Min(MathF.Max(qx, qy), 0f);
        return outsideDist + insideDist - r;
    }

    private static bool HitTestEllipse(
        float px,
        float py,
        ShapeRenderGeometry geom,
        AnnotationShapeFillMode fillMode,
        float bodyTolerance,
        float strokeTolerance)
    {
        float cx = (geom.Left + geom.Right) * 0.5f;
        float cy = (geom.Top + geom.Bottom) * 0.5f;
        float rx = MathF.Max(0.5f, geom.Width * 0.5f);
        float ry = MathF.Max(0.5f, geom.Height * 0.5f);
        float dx = px - cx;
        float dy = py - cy;

        float tol = fillMode == AnnotationShapeFillMode.Fill ? bodyTolerance : strokeTolerance;
        float outerRx = rx + tol;
        float outerRy = ry + tol;
        float outerNorm = ((dx * dx) / (outerRx * outerRx)) + ((dy * dy) / (outerRy * outerRy));
        if (outerNorm > 1f)
        {
            return false;
        }

        if (fillMode == AnnotationShapeFillMode.Fill || rx <= strokeTolerance || ry <= strokeTolerance)
        {
            return true;
        }

        float innerRx = rx - strokeTolerance;
        float innerRy = ry - strokeTolerance;
        float innerNorm = ((dx * dx) / (innerRx * innerRx)) + ((dy * dy) / (innerRy * innerRy));
        return innerNorm >= 1f;
    }

    private static float DistanceSquared(float ax, float ay, float bx, float by)
    {
        float dx = ax - bx;
        float dy = ay - by;
        return (dx * dx) + (dy * dy);
    }

    private static float DistanceSquaredToSegment(float px, float py, float ax, float ay, float bx, float by)
    {
        float abx = bx - ax;
        float aby = by - ay;
        float abLenSq = (abx * abx) + (aby * aby);
        if (abLenSq <= 1e-6f)
        {
            return DistanceSquared(px, py, ax, ay);
        }

        float t = Math.Clamp((((px - ax) * abx) + ((py - ay) * aby)) / abLenSq, 0f, 1f);
        float projX = ax + (t * abx);
        float projY = ay + (t * aby);
        return DistanceSquared(px, py, projX, projY);
    }

    private static PixelPoint ClampPoint(int x, int y, PixelRect bounds)
    {
        return new PixelPoint(
            Math.Clamp(x, bounds.Left, bounds.Right - 1),
            Math.Clamp(y, bounds.Top, bounds.Bottom - 1));
    }

    private static double NormalizeScale(double dpiScale)
    {
        if (double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale <= 0d)
        {
            return 1.0;
        }

        return Math.Clamp(dpiScale, 0.75, 4.0);
    }
}
