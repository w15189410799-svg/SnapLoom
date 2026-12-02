namespace ScreenshotApp.Platform.Abstractions.Primitives;

/// <summary>
/// 表示以真实物理像素为单位的矩形区域（Single Source of Truth）。
/// 支持多屏拓扑中的负坐标（例如副屏位于主屏左侧或上方）。
/// </summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Left => X;

    public int Top => Y;

    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static PixelRect Empty => new(0, 0, 0, 0);
}
