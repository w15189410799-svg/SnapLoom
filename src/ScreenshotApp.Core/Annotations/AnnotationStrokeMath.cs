using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 单段二次贝塞尔曲线控制点与终点（物理像素坐标）。
/// </summary>
public readonly record struct SmoothQuadSegment(FloatPoint Control, FloatPoint End);

/// <summary>
/// 标准化的平滑手绘路径数据：WPF StreamGeometry 与 SkiaSharp SKPath 共同消费，确保预览与烘焙 1:1 严格一致。
/// </summary>
public sealed record SmoothStrokePath(
    bool IsEmpty,
    bool IsSinglePoint,
    FloatPoint Start,
    IReadOnlyList<SmoothQuadSegment> Curves,
    FloatPoint? FinalLineEnd)
{
    public static SmoothStrokePath Empty { get; } = new(
        IsEmpty: true,
        IsSinglePoint: false,
        Start: new FloatPoint(0f, 0f),
        Curves: [],
        FinalLineEnd: null);
}

/// <summary>
/// 扩展标注纯几何算法：直线 Shift 45° 锁角（保角边界钳位）与自由轨迹中点贝塞尔平滑。
/// </summary>
public static class AnnotationStrokeMath
{
    // tan(22.5°) = sqrt(2) - 1，用于将任意向量划分为 0° / 45° / 90° 三个角度扇区。
    private const double Tan22Point5Degrees = 0.41421356237309505;

    /// <summary>
    /// 将直线终点吸附到水平、垂直或 45° 对角线方向，并在选区边界内保角钳位（完整支持负坐标副屏）。
    /// </summary>
    public static PixelPoint SnapLineEndTo45Degrees(
        PixelPoint start,
        PixelPoint rawEnd,
        PixelRect clipBounds)
    {
        if (clipBounds.IsEmpty)
        {
            return start;
        }

        PixelPoint clampedStart = new(
            Math.Clamp(start.X, clipBounds.Left, clipBounds.Right - 1),
            Math.Clamp(start.Y, clipBounds.Top, clipBounds.Bottom - 1));

        // 必须基于未钳位的原始光标向量判定角度扇区，防止鼠标拖出选区边沿后 45° 射线被矩形钳位压扁误判为水平/垂直。
        long dx = (long)rawEnd.X - clampedStart.X;
        long dy = (long)rawEnd.Y - clampedStart.Y;
        if (dx == 0 && dy == 0)
        {
            return clampedStart;
        }

        double absDx = Math.Abs((double)dx);
        double absDy = Math.Abs((double)dy);

        // 水平锁角（0° / 180°）
        if (absDy <= absDx * Tan22Point5Degrees)
        {
            return new PixelPoint(Math.Clamp(rawEnd.X, clipBounds.Left, clipBounds.Right - 1), clampedStart.Y);
        }

        // 垂直锁角（90° / 270°）
        if (absDx <= absDy * Tan22Point5Degrees)
        {
            return new PixelPoint(clampedStart.X, Math.Clamp(rawEnd.Y, clipBounds.Top, clipBounds.Bottom - 1));
        }

        // 45° 对角线锁角：正交投影长度 (|dx| + |dy|) / 2，再按象限最大允许步数保角钳位。
        int signX = dx >= 0 ? 1 : -1;
        int signY = dy >= 0 ? 1 : -1;
        int maxStepX = signX > 0
            ? (clipBounds.Right - 1) - clampedStart.X
            : clampedStart.X - clipBounds.Left;
        int maxStepY = signY > 0
            ? (clipBounds.Bottom - 1) - clampedStart.Y
            : clampedStart.Y - clipBounds.Top;
        int maxStep = Math.Max(0, Math.Min(maxStepX, maxStepY));

        double desiredStep = Math.Round((absDx + absDy) * 0.5, MidpointRounding.AwayFromZero);
        int step = (int)Math.Clamp(desiredStep, 0.0, maxStep);
        return new PixelPoint(clampedStart.X + (signX * step), clampedStart.Y + (signY * step));
    }

    /// <summary>
    /// 自由画笔 / 记号笔 / 橡皮擦采样点去抖判定：过滤 1~2px 高频鼠标抖动阶梯同时保留流畅细节。
    /// </summary>
    public static bool ShouldAppendStrokePoint(PixelPoint last, PixelPoint next, float strokeWidth)
    {
        int minStep = Math.Clamp((int)MathF.Ceiling(MathF.Max(3f, strokeWidth * 0.65f)), 3, 8);
        int dx = next.X - last.X;
        int dy = next.Y - last.Y;
        return ((dx * dx) + (dy * dy)) >= (minStep * minStep);
    }

    /// <summary>
    /// 将离散物理像素轨迹先经两轮保端点 [0.25, 0.5, 0.25] 低通滤波去抖，再转为全程 C1 连续的二次贝塞尔路径。
    /// WPF 实时预览与 SkiaSharp 导出烘焙 100% 共用此路径，消除高频阶梯毛边并保证所见即所得。
    /// </summary>
    public static SmoothStrokePath ComputeSmoothStrokeSegments(IReadOnlyList<PixelPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        if (points.Count == 0)
        {
            return SmoothStrokePath.Empty;
        }

        List<FloatPoint> deduped = new(points.Count);
        PixelPoint prev = points[0];
        deduped.Add(new FloatPoint(prev.X, prev.Y));

        for (int i = 1; i < points.Count; i++)
        {
            PixelPoint current = points[i];
            if (current != prev)
            {
                deduped.Add(new FloatPoint(current.X, current.Y));
                prev = current;
            }
        }

        FloatPoint start = deduped[0];
        if (deduped.Count == 1)
        {
            return new SmoothStrokePath(
                IsEmpty: false,
                IsSinglePoint: true,
                Start: start,
                Curves: [],
                FinalLineEnd: null);
        }

        if (deduped.Count == 2)
        {
            return new SmoothStrokePath(
                IsEmpty: false,
                IsSinglePoint: false,
                Start: start,
                Curves: [],
                FinalLineEnd: deduped[1]);
        }

        // 两轮保角限幅高斯低通滤波（[0.25, 0.5, 0.25]，单轮最大偏移 <= 2px）：
        // 压平 1~2px 鼠标高频量化毛边，同时严格保留首尾端点与锐角/折返顶点不缩水。
        FloatPoint[] smoothed = ApplyCornerPreservingSmoothing(deduped, passes: 2);

        List<SmoothQuadSegment> curves = new(smoothed.Length - 1);
        FloatPoint cursor = smoothed[0];

        for (int i = 1; i < smoothed.Length - 1; i++)
        {
            FloatPoint current = smoothed[i];
            FloatPoint next = smoothed[i + 1];

            if (IsSharpCorner(smoothed[i - 1], current, next))
            {
                FloatPoint cornerMid = Midpoint(cursor, current);
                curves.Add(new SmoothQuadSegment(cornerMid, current));
                cursor = current;
                continue;
            }

            if (i == smoothed.Length - 2)
            {
                curves.Add(new SmoothQuadSegment(current, next));
                cursor = next;
            }
            else
            {
                FloatPoint midpoint = Midpoint(current, next);
                curves.Add(new SmoothQuadSegment(current, midpoint));
                cursor = midpoint;
            }
        }

        FloatPoint last = smoothed[^1];
        if (cursor != last)
        {
            curves.Add(new SmoothQuadSegment(Midpoint(cursor, last), last));
        }

        return new SmoothStrokePath(
            IsEmpty: false,
            IsSinglePoint: false,
            Start: smoothed[0],
            Curves: curves,
            FinalLineEnd: null);
    }

    private static FloatPoint[] ApplyCornerPreservingSmoothing(IReadOnlyList<FloatPoint> source, int passes)
    {
        const float maxDisplacementPerPass = 2.0f;

        int count = source.Count;
        FloatPoint[] current = new FloatPoint[count];
        for (int i = 0; i < count; i++)
        {
            current[i] = source[i];
        }

        FloatPoint[] next = new FloatPoint[count];
        next[0] = current[0];
        next[count - 1] = current[count - 1];

        for (int pass = 0; pass < passes; pass++)
        {
            for (int i = 1; i < count - 1; i++)
            {
                FloatPoint prev = current[i - 1];
                FloatPoint curr = current[i];
                FloatPoint after = current[i + 1];

                if (IsSharpCorner(prev, curr, after))
                {
                    next[i] = curr;
                    continue;
                }

                float targetX = (0.25f * prev.X) + (0.5f * curr.X) + (0.25f * after.X);
                float targetY = (0.25f * prev.Y) + (0.5f * curr.Y) + (0.25f * after.Y);
                float dx = targetX - curr.X;
                float dy = targetY - curr.Y;
                float distSq = (dx * dx) + (dy * dy);

                if (distSq > maxDisplacementPerPass * maxDisplacementPerPass)
                {
                    float scale = maxDisplacementPerPass / MathF.Sqrt(distSq);
                    dx *= scale;
                    dy *= scale;
                }

                next[i] = new FloatPoint(curr.X + dx, curr.Y + dy);
            }

            (current, next) = (next, current);
            next[0] = current[0];
            next[count - 1] = current[count - 1];
        }

        return current;
    }

    private static bool IsSharpCorner(FloatPoint prev, FloatPoint current, FloatPoint next)
    {
        float inX = current.X - prev.X;
        float inY = current.Y - prev.Y;
        float outX = next.X - current.X;
        float outY = next.Y - current.Y;

        float inLenSq = (inX * inX) + (inY * inY);
        float outLenSq = (outX * outX) + (outY * outY);
        if (inLenSq < 1e-4f || outLenSq < 1e-4f)
        {
            return false;
        }

        float cosAngle = ((inX * outX) + (inY * outY)) / MathF.Sqrt(inLenSq * outLenSq);
        return cosAngle < -0.2f;
    }

    private static FloatPoint Midpoint(FloatPoint a, FloatPoint b)
    {
        return new FloatPoint((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f);
    }
}
