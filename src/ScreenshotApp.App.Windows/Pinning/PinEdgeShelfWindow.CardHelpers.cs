using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 聚合贴边收纳抽屉的缩略卡元信息栏、位图转换与视觉树清理辅助（partial class）。
/// </summary>
public sealed partial class PinEdgeShelfWindow
{
    private static DockPanel BuildCardInfoBar(PinWindow pin)
    {
        DockPanel row = new()
        {
            Margin = new Thickness(2, 4, 2, 0),
            LastChildFill = true
        };

        StackPanel badges = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(badges, Dock.Right);

        if (pin.IsClickThrough)
        {
            badges.Children.Add(CreateMicroBadge("穿透", ClickThroughBadgeBgBrush, ClickThroughBadgeFgBrush));
        }

        if (pin.CommittedAnnotations.Count > 0)
        {
            badges.Children.Add(CreateMicroBadge("标注", AnnotatedBadgeBgBrush, AnnotatedBadgeFgBrush));
        }

        if (pin.IsThumbnailCollapsed)
        {
            badges.Children.Add(CreateMicroBadge("缩略", CollapsedBadgeBgBrush, CollapsedBadgeFgBrush));
        }

        TextBlock resolutionText = new()
        {
            Text = string.Format(CultureInfo.InvariantCulture, "{0} × {1}", pin.SourceWidth, pin.SourceHeight),
            Foreground = CardMetaTextBrush,
            FontFamily = new FontFamily("Consolas, Segoe UI, Microsoft YaHei UI"),
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        row.Children.Add(badges);
        row.Children.Add(resolutionText);
        return row;
    }

    private static Border CreateMicroBadge(string text, Brush background, Brush foreground)
    {
        return new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 0.5, 4, 0.5),
            Margin = new Thickness(3, 0, 0, 0),
            Child = new TextBlock
            {
                Text = text,
                Foreground = foreground,
                FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold
            }
        };
    }

    private static void ClearCardImageSources(DependencyObject root)
    {
        if (root is Image img)
        {
            img.Source = null;
            return;
        }

        if (root is Decorator decorator && decorator.Child is not null)
        {
            ClearCardImageSources(decorator.Child);
            return;
        }

        if (root is Panel panel)
        {
            for (int i = 0; i < panel.Children.Count; i++)
            {
                ClearCardImageSources(panel.Children[i]);
            }
        }
    }

    private static bool IsVisualDescendant(DependencyObject? source, DependencyObject ancestor)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private static unsafe WriteableBitmap CreateThumbnailBitmap(CapturedImage image, double dpiX, double dpiY)
    {
        WriteableBitmap bitmap = new(
            image.Width,
            image.Height,
            dpiX,
            dpiY,
            PixelFormats.Bgra32,
            null);

        bitmap.Lock();
        try
        {
            ReadOnlySpan<byte> src = image.GetPixelBytes();
            int dstStride = bitmap.BackBufferStride;
            int srcStride = image.Stride;
            byte* dstBase = (byte*)bitmap.BackBuffer;

            fixed (byte* srcBase = src)
            {
                long totalBytes = (long)dstStride * image.Height;
                if (dstStride == srcStride)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, totalBytes, totalBytes);
                }
                else
                {
                    int rowBytes = Math.Min(srcStride, dstStride);
                    for (int row = 0; row < image.Height; row++)
                    {
                        Buffer.MemoryCopy(
                            srcBase + ((long)row * srcStride),
                            dstBase + ((long)row * dstStride),
                            dstStride,
                            rowBytes);
                    }
                }
            }

            bitmap.AddDirtyRect(new Int32Rect(0, 0, image.Width, image.Height));
        }
        finally
        {
            bitmap.Unlock();
        }

        return bitmap;
    }
}
