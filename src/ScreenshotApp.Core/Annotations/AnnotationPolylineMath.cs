using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 活跃矢量标注命中测试的精细结果（支持折线任意顶点索引 0 .. Points.Count - 1）。
/// </summary>
public readonly record struct AnnotationEditHit(AnnotationEditHandle Handle, int VertexIndex = -1)
{
    public static AnnotationEditHit None => new(AnnotationEditHandle.None, -1);
}

/// <summary>
/// 折线箭头的标准化渲染几何：WPF 实时预览与 SkiaSharp 烘焙 1:1 共用，确保颈部严丝合缝且零视觉回退。
/// </summary>
public sealed record PolylineArrowRenderGeometry(
    bool IsEmpty,
    bool IsLegacyTwoPointPolygon,
    IReadOnlyList<FloatPoint> ShaftPoints,
    IReadOnlyList<FloatPoint> FillPolygon)
{
    public static PolylineArrowRenderGeometry Empty { get; } = new(
        IsEmpty: true,
        IsLegacyTwoPointPolygon: false,
        ShaftPoints: [],
        FillPolygon: []);
}

/// <summary>
/// 连续多点折线与折线箭头的纯物理像素几何与编辑算法（零 WPF/Win32 依赖）。
/// </summary>
public static class AnnotationPolylineMath
{
    public const float MinPolylineSegmentLengthPixels = 4f;

    /// <summary>
    /// 移除相邻重复顶点，返回可用于描边绘制的非退化折线顶点序列；若所有点重合返回空。
    /// </summary>
    public static IReadOnlyList<FloatPoint> CleanPolylineVertices(IReadOnlyList<PixelPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        if (points.Count < 2)
        {
            return [];
        }

        List<FloatPoint> cleaned = new(points.Count);
        PixelPoint prev = points[0];
        cleaned.Add(new FloatPoint(prev.X, prev.Y));

        for (int i = 1; i < points.Count; i++)
        {
            PixelPoint current = points[i];
            if (current != prev)
            {
                cleaned.Add(new FloatPoint(current.X, current.Y));
                prev = current;
            }
        }

        return cleaned.Count >= 2 ? cleaned : [];
    }

    /// <summary>
    /// 计算折线箭头的统一渲染几何：
    /// - 2 个有效顶点：100% 复用经典 7 顶点渐细箭头多边形（零视觉回退）；
    /// - >= 3 个有效顶点：前半段+缩短至箭头颈部的圆角拐点杆身 + 沿末段方向的实心箭头头部；
    /// - 末段短于标准箭头长度时按末段长度平滑退化，杆身止于倒数第二个顶点，绝不出现 NaN 或反向畸形。
    /// </summary>
    public static PolylineArrowRenderGeometry ComputePolylineArrowGeometry(
        IReadOnlyList<PixelPoint> points,
        float strokeWidth)
    {
        ArgumentNullException.ThrowIfNull(points);

        IReadOnlyList<FloatPoint> cleaned = CleanPolylineVertices(points);
        if (cleaned.Count < 2)
        {
            return PolylineArrowRenderGeometry.Empty;
        }

        float safeStroke = float.IsFinite(strokeWidth) ? MathF.Max(1.5f, strokeWidth) : 4f;

        if (cleaned.Count == 2)
        {
            PixelPoint start = new((int)cleaned[0].X, (int)cleaned[0].Y);
            PixelPoint end = new((int)cleaned[1].X, (int)cleaned[1].Y);
            IReadOnlyList<FloatPoint> legacyPolygon = AnnotationGeometryMath.ComputeArrowPolygon(start, end, safeStroke);
            if (legacyPolygon.Count < 3)
            {
                return PolylineArrowRenderGeometry.Empty;
            }

            return new PolylineArrowRenderGeometry(
                IsEmpty: false,
                IsLegacyTwoPointPolygon: true,
                ShaftPoints: [],
                FillPolygon: legacyPolygon);
        }

        FloatPoint prev = cleaned[^2];
        FloatPoint tip = cleaned[^1];
        float dx = tip.X - prev.X;
        float dy = tip.Y - prev.Y;
        float lastLen = MathF.Sqrt((dx * dx) + (dy * dy));
        if (!float.IsFinite(lastLen) || lastLen < 1f)
        {
            return PolylineArrowRenderGeometry.Empty;
        }

        float ux = dx / lastLen;
        float uy = dy / lastLen;
        float px = -uy;
        float py = ux;

        float desiredHeadLength = MathF.Max(12f, safeStroke * 4.2f);
        float headLength = MathF.Min(desiredHeadLength, lastLen);
        float shaftRadius = safeStroke * 0.5f;

        // 正常长度保持经典 0.44 宽长比；极短末段（短于头部标准长度）平滑收敛并避免头部窄于杆身半径。
        float headHalfWidth = MathF.Max(0.5f, headLength * 0.44f);
        if (lastLen < desiredHeadLength)
        {
            float minVisualHalfWidth = MathF.Min(shaftRadius * 1.15f, headLength * 0.85f);
            headHalfWidth = MathF.Max(headHalfWidth, minVisualHalfWidth);
        }

        float baseX = tip.X - (ux * headLength);
        float baseY = tip.Y - (uy * headLength);

        List<FloatPoint> shaftPoints = new(cleaned.Count);
        for (int i = 0; i < cleaned.Count - 1; i++)
        {
            shaftPoints.Add(cleaned[i]);
        }

        // 仅当末段长于标准箭头长度时将杆身延伸至箭头颈部基线（Round 端帽自然微探入三角形内部，无缝无毛刺）；
        // 若末段短于或等于头部长度，杆身严格止于倒数第二个拐点，彻底杜绝反向退回穿透。
        if (lastLen > headLength + 0.25f)
        {
            shaftPoints.Add(new FloatPoint(baseX, baseY));
        }

        FloatPoint[] headPolygon =
        [
            new FloatPoint(baseX + (px * headHalfWidth), baseY + (py * headHalfWidth)),
            tip,
            new FloatPoint(baseX - (px * headHalfWidth), baseY - (py * headHalfWidth))
        ];

        return new PolylineArrowRenderGeometry(
            IsEmpty: false,
            IsLegacyTwoPointPolygon: false,
            ShaftPoints: shaftPoints,
            FillPolygon: headPolygon);
    }

    public static float ComputeTotalLength(IReadOnlyList<PixelPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        float total = 0f;
        for (int i = 0; i < points.Count - 1; i++)
        {
            float dx = points[i + 1].X - points[i].X;
            float dy = points[i + 1].Y - points[i].Y;
            total += MathF.Sqrt((dx * dx) + (dy * dy));
        }

        return total;
    }

    public static bool MeetsMinSegmentLength(PixelPoint a, PixelPoint b, float minLength = MinPolylineSegmentLengthPixels)
    {
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        return ((dx * dx) + (dy * dy)) >= (minLength * minLength);
    }

    public static float GetDoubleClickDedupRadius(double dpiScale = 1.0)
    {
        double scale = double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale <= 0d
            ? 1.0
            : Math.Clamp(dpiScale, 0.75, 4.0);
        // 对齐 Windows SM_CXDOUBLECLK/SM_CYDOUBLECLK 随 DPI 缩放的特性，覆盖 100%/150%/200% DPI 下自然双击手抖。
        return (float)Math.Max(5.0, Math.Round(5.0 * scale, 1));
    }

    public static bool IsWithinDoubleClickDedupRadius(PixelPoint a, PixelPoint b, double dpiScale = 1.0)
    {
        float radius = GetDoubleClickDedupRadius(dpiScale);
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        return ((dx * dx) + (dy * dy)) <= (radius * radius);
    }

    /// <summary>
    /// 折线/折线箭头精细命中测试：优先命中距离最近的顶点锚点（0..N-1），其次逐段命中任意线段主体，最后命中箭头头部。
    /// </summary>
    public static AnnotationEditHit HitTestPolyline(
        IReadOnlyList<PixelPoint> points,
        float strokeWidth,
        bool isArrow,
        int px,
        int py,
        float handleRadius,
        float bodyTolerance)
    {
        ArgumentNullException.ThrowIfNull(points);

        if (points.Count < 2)
        {
            return AnnotationEditHit.None;
        }

        float safeStroke = float.IsFinite(strokeWidth) ? MathF.Max(1f, strokeWidth) : 4f;
        float handleRadiusSq = handleRadius * handleRadius;
        int bestVertexIndex = -1;
        float bestDistSq = handleRadiusSq;

        for (int i = 0; i < points.Count; i++)
        {
            float distSq = DistanceSquared(px, py, points[i].X, points[i].Y);
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                bestVertexIndex = i;
            }
        }

        if (bestVertexIndex >= 0)
        {
            AnnotationEditHandle handle = bestVertexIndex == 0
                ? AnnotationEditHandle.LineStart
                : bestVertexIndex == points.Count - 1
                    ? AnnotationEditHandle.LineEnd
                    : AnnotationEditHandle.PolylineVertex;
            return new AnnotationEditHit(handle, bestVertexIndex);
        }

        return HitTestPolylineBody(points, safeStroke, isArrow, px, py, bodyTolerance)
            ? new AnnotationEditHit(AnnotationEditHandle.Body, -1)
            : AnnotationEditHit.None;
    }

    /// <summary>
    /// 折线/折线箭头仅主体命中测试（跳过顶点锚点检测，用于选择工具逆序回选历史未选中标注）。
    /// </summary>
    public static bool HitTestPolylineBody(
        IReadOnlyList<PixelPoint> points,
        float strokeWidth,
        bool isArrow,
        int px,
        int py,
        float bodyTolerance)
    {
        ArgumentNullException.ThrowIfNull(points);

        if (points.Count < 2)
        {
            return false;
        }

        float safeStroke = float.IsFinite(strokeWidth) ? MathF.Max(1f, strokeWidth) : 4f;
        float segTolerance = MathF.Max(bodyTolerance, (safeStroke * 0.5f) + 3f);
        float segToleranceSq = segTolerance * segTolerance;
        for (int i = 0; i < points.Count - 1; i++)
        {
            if (DistanceSquaredToSegment(px, py, points[i].X, points[i].Y, points[i + 1].X, points[i + 1].Y) <= segToleranceSq)
            {
                return true;
            }
        }

        if (isArrow)
        {
            PolylineArrowRenderGeometry arrowGeometry = ComputePolylineArrowGeometry(points, safeStroke);
            if (!arrowGeometry.IsEmpty &&
                arrowGeometry.FillPolygon.Count >= 3 &&
                IsPointInPolygon(px, py, arrowGeometry.FillPolygon))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 整条折线在选区边界内刚性平移（严格保持全部线段长度与夹角不变形）。
    /// </summary>
    public static PixelPoint[] TranslatePolylineClamped(
        IReadOnlyList<PixelPoint> initialPoints,
        int deltaX,
        int deltaY,
        PixelRect clipBounds)
    {
        ArgumentNullException.ThrowIfNull(initialPoints);

        PixelPoint[] result = new PixelPoint[initialPoints.Count];
        if (initialPoints.Count == 0 || clipBounds.IsEmpty)
        {
            for (int i = 0; i < initialPoints.Count; i++)
            {
                result[i] = initialPoints[i];
            }

            return result;
        }

        int minX = initialPoints[0].X;
        int maxX = initialPoints[0].X;
        int minY = initialPoints[0].Y;
        int maxY = initialPoints[0].Y;

        for (int i = 1; i < initialPoints.Count; i++)
        {
            PixelPoint p = initialPoints[i];
            if (p.X < minX)
            {
                minX = p.X;
            }

            if (p.X > maxX)
            {
                maxX = p.X;
            }

            if (p.Y < minY)
            {
                minY = p.Y;
            }

            if (p.Y > maxY)
            {
                maxY = p.Y;
            }
        }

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

        for (int i = 0; i < initialPoints.Count; i++)
        {
            result[i] = ClampPoint(initialPoints[i].X + clampedDx, initialPoints[i].Y + clampedDy, clipBounds);
        }

        return result;
    }

    /// <summary>
    /// 拖动折线任意顶点修改位置：选区内钳位，按住 Shift 时相对相邻顶点执行 0°/45°/90° 保角钳位。
    /// </summary>
    public static PixelPoint[] UpdatePolylineVertex(
        IReadOnlyList<PixelPoint> initialPoints,
        int vertexIndex,
        PixelPoint rawCursor,
        PixelRect clipBounds,
        bool lockAngle)
    {
        ArgumentNullException.ThrowIfNull(initialPoints);

        PixelPoint[] result = new PixelPoint[initialPoints.Count];
        for (int i = 0; i < initialPoints.Count; i++)
        {
            result[i] = initialPoints[i];
        }

        if (initialPoints.Count < 2 || vertexIndex < 0 || vertexIndex >= initialPoints.Count || clipBounds.IsEmpty)
        {
            return result;
        }

        int anchorIndex = GetAdjacentAnchorIndex(vertexIndex, initialPoints.Count);
        PixelPoint anchor = initialPoints[anchorIndex];
        result[vertexIndex] = AnnotationEditMath.ComputeUpdatedLineEndpoint(anchor, rawCursor, clipBounds, lockAngle);
        return result;
    }

    public static int GetAdjacentAnchorIndex(int vertexIndex, int vertexCount)
    {
        if (vertexCount < 2)
        {
            return 0;
        }

        return vertexIndex <= 0 ? 1 : vertexIndex - 1;
    }

    private static bool IsPointInPolygon(float px, float py, IReadOnlyList<FloatPoint> polygon)
    {
        bool inside = false;
        int count = polygon.Count;
        for (int i = 0, j = count - 1; i < count; j = i++)
        {
            float xi = polygon[i].X;
            float yi = polygon[i].Y;
            float xj = polygon[j].X;
            float yj = polygon[j].Y;

            bool intersects = ((yi > py) != (yj > py)) &&
                              (px < (((xj - xi) * (py - yi)) / ((yj - yi) + 1e-6f)) + xi);
            if (intersects)
            {
                inside = !inside;
            }
        }

        return inside;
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
}
