using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 聚合贴边收纳抽屉的缩略预览卡片构建与合成图缩略图生成（partial class）：
/// 始终通过 PinWindow.GetCompositeImageForOutput 生成实时合成缩略图，严禁直接渲染未脱敏底图。
/// </summary>
public sealed partial class PinEdgeShelfWindow
{
    private const double CardThumbnailLogicalMaxWidth = 184.0;
    private const double CardThumbnailLogicalMaxHeight = 68.0;

    private static readonly SolidColorBrush CardIdleBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x1B, 0x24, 0x32));
    private static readonly SolidColorBrush CardHoverBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x24, 0x34, 0x49));
    private static readonly SolidColorBrush CardIdleBorderBrush = CreateFrozenBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardHoverBorderBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush ThumbViewportBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x0B, 0x10, 0x18));
    private static readonly SolidColorBrush CardCloseIdleBgBrush = CreateFrozenBrush(Color.FromArgb(0xCC, 0x12, 0x16, 0x1C));
    private static readonly SolidColorBrush CardCloseHoverBgBrush = CreateFrozenBrush(Color.FromArgb(0xEE, 0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush CardMetaTextBrush = CreateFrozenBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
    private static readonly SolidColorBrush ClickThroughBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0x14, 0xB8, 0xA6));
    private static readonly SolidColorBrush ClickThroughBadgeFgBrush = CreateFrozenBrush(Color.FromRgb(0x5E, 0xEA, 0xD4));
    private static readonly SolidColorBrush AnnotatedBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush AnnotatedBadgeFgBrush = CreateFrozenBrush(Color.FromRgb(0x6E, 0xE7, 0xB7));
    private static readonly SolidColorBrush CollapsedBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0x94, 0xA3, 0xB8));
    private static readonly SolidColorBrush CollapsedBadgeFgBrush = CreateFrozenBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));

    private readonly Dictionary<PinWindow, CapturedImage> _renderedCardThumbnails = [];

    internal CapturedImage? GetRenderedThumbnailForTesting(PinWindow pin)
    {
        return _renderedCardThumbnails.TryGetValue(pin, out CapturedImage? thumb) ? thumb : null;
    }

    private void RebuildDrawerCards()
    {
        ClearDrawerCards();

        int maxThumbPxW = Math.Max(48, (int)Math.Round(CardThumbnailLogicalMaxWidth * _dpiScaleX, MidpointRounding.AwayFromZero));
        int maxThumbPxH = Math.Max(32, (int)Math.Round(CardThumbnailLogicalMaxHeight * _dpiScaleY, MidpointRounding.AwayFromZero));

        for (int i = 0; i < _items.Count; i++)
        {
            PinWindow pin = _items[i];
            Border card = BuildPreviewCard(pin, maxThumbPxW, maxThumbPxH, isLast: i == _items.Count - 1);
            CardsPanel.Children.Add(card);
        }
    }

    private void ClearDrawerCards()
    {
        _renderedCardThumbnails.Clear();
        for (int i = 0; i < CardsPanel.Children.Count; i++)
        {
            if (CardsPanel.Children[i] is Border card)
            {
                ClearCardImageSources(card);
            }
        }

        CardsPanel.Children.Clear();
    }

    private Border BuildPreviewCard(PinWindow pin, int maxThumbPxW, int maxThumbPxH, bool isLast)
    {
        CapturedImage composite = pin.GetCompositeImageForOutput(commitPendingIfEditing: true);
        CapturedImage thumbnail = PinImageTransformer.CreateThumbnail(composite, maxThumbPxW, maxThumbPxH);
        _renderedCardThumbnails[pin] = thumbnail;

        WriteableBitmap bitmap = CreateThumbnailBitmap(thumbnail, _dpiScaleX * 96.0, _dpiScaleY * 96.0);

        Image thumbImage = new()
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(thumbImage, BitmapScalingMode.HighQuality);

        Button closeButton = CreateCardCloseButton(pin);

        Grid previewHost = new()
        {
            Height = CardThumbnailLogicalMaxHeight,
            Background = ThumbViewportBackgroundBrush,
            ClipToBounds = true
        };
        previewHost.Children.Add(thumbImage);
        previewHost.Children.Add(closeButton);

        Border previewFrame = new()
        {
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = previewHost
        };

        DockPanel infoBar = BuildCardInfoBar(pin);

        StackPanel cardStack = new() { Orientation = Orientation.Vertical };
        cardStack.Children.Add(previewFrame);
        cardStack.Children.Add(infoBar);

        Border card = new()
        {
            Tag = pin,
            Background = CardIdleBackgroundBrush,
            BorderBrush = CardIdleBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : PinEdgeShelfMath.DefaultDrawerCardSpacingLogicalPixels),
            Cursor = Cursors.Hand,
            Child = cardStack
        };

        card.MouseEnter += (_, _) =>
        {
            card.Background = CardHoverBackgroundBrush;
            card.BorderBrush = CardHoverBorderBrush;
            closeButton.Visibility = Visibility.Visible;
        };
        card.MouseLeave += (_, _) =>
        {
            card.Background = CardIdleBackgroundBrush;
            card.BorderBrush = CardIdleBorderBrush;
            closeButton.Visibility = Visibility.Collapsed;
        };
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled || IsVisualDescendant(e.OriginalSource as DependencyObject, closeButton))
            {
                return;
            }

            e.Handled = true;
            _suppressDeactivateCollapse = true;
            try
            {
                CollapseDrawer();
                _callbacks.RequestUndockPin(this, pin);
            }
            finally
            {
                _suppressDeactivateCollapse = false;
            }
        };

        return card;
    }

    private Button CreateCardCloseButton(PinWindow pin)
    {
        Border closeChrome = new()
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = CardCloseIdleBgBrush,
            BorderBrush = CardIdleBorderBrush,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = "×",
                Foreground = Brushes.White,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0)
            }
        };

        Button closeButton = new()
        {
            Tag = pin,
            Style = (Style)FindResource("ShelfCardCloseButtonStyle"),
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(3),
            ToolTip = "直接关闭该贴图",
            Content = closeChrome
        };

        closeButton.MouseEnter += (_, _) => closeChrome.Background = CardCloseHoverBgBrush;
        closeButton.MouseLeave += (_, _) => closeChrome.Background = CardCloseIdleBgBrush;
        closeButton.Click += (_, e) =>
        {
            e.Handled = true;
            _suppressDeactivateCollapse = true;
            try
            {
                _callbacks.RequestClosePin(this, pin);
            }
            finally
            {
                _suppressDeactivateCollapse = false;
            }
        };

        return closeButton;
    }
}
