using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Geometry;

/// <summary>
/// 表示 WPF/展示层使用的逻辑像素矩形。
/// </summary>
public readonly record struct LogicalRect(double X, double Y, double Width, double Height)
{
    public double Left => X;

    public double Top => Y;

    public double Right => X + Width;

    public double Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static LogicalRect Empty => new(0, 0, 0, 0);
}

/// <summary>
/// 高 DPI（特别是 150% 等非整数缩放）下的物理像素与逻辑像素换算工具。
/// 使用 Math.BitIncrement 修正 IEEE-754 除法精度损失，避免截断少 1px 漏边。
/// </summary>
public static class DpiScaleMath
{
    /// <summary>
    /// 将非负物理像素长度换算为逻辑长度，使用 Math.BitIncrement 防止在 150% 等缩放比下反算物理尺寸少 1px。
    /// </summary>
    public static double ToLogicalLength(int physicalLength, double scale)
    {
        ValidateScale(scale);

        if (physicalLength <= 0)
        {
            return 0d;
        }

        double logical = Math.BitIncrement(physicalLength / scale);
        while (logical * scale < physicalLength)
        {
            logical = Math.BitIncrement(logical);
        }

        return logical;
    }

    /// <summary>
    /// 将相对显示器原点的非负物理坐标偏移换算为逻辑坐标。
    /// </summary>
    public static double ToLogicalOffset(int physicalOffset, double scale)
    {
        ValidateScale(scale);

        if (physicalOffset == 0)
        {
            return 0d;
        }

        double logical = physicalOffset / scale;
        if (physicalOffset > 0)
        {
            return Math.BitIncrement(logical);
        }

        return Math.BitDecrement(logical);
    }

    /// <summary>
    /// 将物理像素矩形相对于所在显示器的物理边界转换为该显示器局部逻辑矩形。
    /// 宽高应用 Math.BitIncrement 修正，确保 1:1 像素对齐不漏边。
    /// </summary>
    public static LogicalRect ToLocalLogicalRect(
        PixelRect physicalRect,
        PixelRect monitorPhysicalBounds,
        double scaleX,
        double scaleY)
    {
        ValidateScale(scaleX);
        ValidateScale(scaleY);

        if (physicalRect.IsEmpty)
        {
            return LogicalRect.Empty;
        }

        int localLeft = physicalRect.Left - monitorPhysicalBounds.Left;
        int localTop = physicalRect.Top - monitorPhysicalBounds.Top;

        double x = localLeft / scaleX;
        double y = localTop / scaleY;
        double width = ToLogicalLength(physicalRect.Width, scaleX);
        double height = ToLogicalLength(physicalRect.Height, scaleY);

        return new LogicalRect(x, y, width, height);
    }

    /// <summary>
    /// 将逻辑坐标长度反向映射回最接近的物理像素整数值。
    /// </summary>
    public static int ToPhysicalPixel(double logicalValue, double scale)
    {
        ValidateScale(scale);
        return (int)Math.Round(logicalValue * scale, MidpointRounding.AwayFromZero);
    }

    private static void ValidateScale(double scale)
    {
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "DPI scale must be a positive finite number.");
        }
    }
}
