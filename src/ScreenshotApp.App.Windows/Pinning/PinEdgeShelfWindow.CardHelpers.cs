using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 聚合贴边收纳抽屉的缩略卡元信息栏、标记胶囊、右键菜单、位图转换与视觉树清理辅助（partial class）。
/// </summary>
public sealed partial class PinEdgeShelfWindow
{
    internal static void AppendStatusMicroBadges(Panel targetPanel, PinWindow pin)
    {
        ArgumentNullException.ThrowIfNull(targetPanel);
        ArgumentNullException.ThrowIfNull(pin);

        if (pin.IsClickThrough)
        {
            targetPanel.Children.Add(CreateMicroBadge("穿透", ClickThroughBadgeBgBrush, ClickThroughBadgeFgBrush));
        }

        if (pin.CommittedAnnotations.Count > 0)
        {
            targetPanel.Children.Add(CreateMicroBadge("标注", AnnotatedBadgeBgBrush, AnnotatedBadgeFgBrush));
        }

        if (pin.IsThumbnailCollapsed)
        {
            targetPanel.Children.Add(CreateMicroBadge("缩略", CollapsedBadgeBgBrush, CollapsedBadgeFgBrush));
        }
    }

    private static DockPanel BuildCardInfoBar(PinWindow pin)
    {
        DockPanel row = new()
        {
            Margin = new Thickness(1, 5, 1, 0),
            LastChildFill = true
        };

        StackPanel badges = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(badges, Dock.Right);
        AppendStatusMicroBadges(badges, pin);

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

    private static Border BuildCardMarkerBadge(PinMarker marker)
    {
        bool hasColor = marker.Color != PinMarkerColor.None;
        string compactLabel = marker.FormatCompactLabel();
        bool hasText = !string.IsNullOrEmpty(compactLabel);

        StackPanel content = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (hasColor)
        {
            content.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = PinMarkerVisuals.GetAccentBrush(marker.Color),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (hasText)
        {
            content.Children.Add(new TextBlock
            {
                Text = compactLabel,
                Foreground = CardMarkerBadgeTextBrush,
                FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = hasColor ? new Thickness(4, 0, 0, 0) : new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        return new Border
        {
            Tag = compactLabel,
            Background = CardMarkerBadgeBgBrush,
            BorderBrush = PinMarkerVisuals.GetBadgeBorderBrush(marker.Color),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = hasText ? new Thickness(6, 1.5, 6, 1.5) : new Thickness(4, 3, 4, 3),
            Margin = new Thickness(5, 5, 0, 0),
            MaxWidth = 176,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = content
        };
    }

    private ContextMenu BuildCardContextMenu(PinWindow pin, Border card)
    {
        Style menuStyle = (Style)FindResource("ShelfContextMenuStyle");
        Style itemStyle = (Style)FindResource("ShelfMenuItemStyle");
        Style subMenuStyle = (Style)FindResource("ShelfSubMenuItemStyle");
        Style checkableStyle = (Style)FindResource("ShelfCheckableMenuItemStyle");
        Style dangerStyle = (Style)FindResource("ShelfDangerMenuItemStyle");
        Style separatorStyle = (Style)FindResource("ShelfMenuSeparatorStyle");

        ContextMenu menu = new() { Style = menuStyle };

        MenuItem undockItem = new() { Header = "展开此贴图", Style = itemStyle };
        undockItem.Click += (_, _) =>
        {
            _isCardContextMenuOpen = false;
            UndockCardPin(pin);
        };

        MenuItem previewItem = new() { Header = "放大预览", Style = itemStyle };
        previewItem.Click += (_, _) =>
        {
            _isCardContextMenuOpen = false;
            ShowPreviewForPin(pin, ResolveCardCenterYPhysical(card), activatePreview: true);
        };

        MenuItem colorSubMenu = new() { Header = "快速设色标", Style = subMenuStyle };
        List<(PinMarkerColor Color, MenuItem Item)> colorItems = [];
        for (int i = 0; i < PinMarkerVisuals.PaletteColors.Count; i++)
        {
            PinMarkerColor color = PinMarkerVisuals.PaletteColors[i];
            MenuItem colorItem = CreateCardColorMenuItem(pin, color, checkableStyle);
            colorSubMenu.Items.Add(colorItem);
            colorItems.Add((color, colorItem));
        }

        MenuItem noneColorItem = CreateCardColorMenuItem(pin, PinMarkerColor.None, checkableStyle);
        colorSubMenu.Items.Add(noneColorItem);
        colorItems.Add((PinMarkerColor.None, noneColorItem));

        MenuItem clearMarkerItem = new() { Header = "清除标记", Style = itemStyle };
        clearMarkerItem.Click += (_, _) =>
        {
            _isCardContextMenuOpen = false;
            pin.ClearMarker(showBadge: false);
        };

        MenuItem closeItem = new() { Header = "关闭此贴图", Style = dangerStyle };
        closeItem.Click += (_, _) =>
        {
            _isCardContextMenuOpen = false;
            CloseCardPin(pin);
        };

        menu.Items.Add(undockItem);
        menu.Items.Add(previewItem);
        menu.Items.Add(new Separator { Style = separatorStyle });
        menu.Items.Add(colorSubMenu);
        menu.Items.Add(clearMarkerItem);
        menu.Items.Add(new Separator { Style = separatorStyle });
        menu.Items.Add(closeItem);

        menu.Opened += (_, _) =>
        {
            _isCardContextMenuOpen = true;
            PinMarker current = pin.Marker;
            for (int i = 0; i < colorItems.Count; i++)
            {
                colorItems[i].Item.IsChecked = current.Color == colorItems[i].Color;
            }

            clearMarkerItem.IsEnabled = !current.IsEmpty;
        };
        menu.Closed += (_, _) =>
        {
            _isCardContextMenuOpen = false;
            ScheduleDeactivateCollapseCheck();
        };

        return menu;
    }

    private MenuItem CreateCardColorMenuItem(PinWindow pin, PinMarkerColor color, Style checkableStyle)
    {
        object header;
        if (color == PinMarkerColor.None)
        {
            header = "无色标";
        }
        else
        {
            StackPanel panel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = PinMarkerVisuals.GetAccentBrush(color),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            panel.Children.Add(new TextBlock
            {
                Text = PinMarkerVisuals.GetDisplayName(color),
                VerticalAlignment = VerticalAlignment.Center
            });
            header = panel;
        }

        MenuItem item = new()
        {
            Header = header,
            Style = checkableStyle,
            IsChecked = pin.Marker.Color == color
        };
        item.Click += (_, _) =>
        {
            _isCardContextMenuOpen = false;
            pin.SetMarker(pin.Marker with { Color = color }, showBadge: false);
        };
        return item;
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

    internal static unsafe WriteableBitmap CreateBitmapFromCapturedImage(CapturedImage image, double dpiX, double dpiY)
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
