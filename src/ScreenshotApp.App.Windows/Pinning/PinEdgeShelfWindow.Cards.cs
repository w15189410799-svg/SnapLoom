using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 聚合贴边收纳抽屉的大图缩略卡片构建、标记视觉呈现与预览/关闭微按钮交互（partial class）：
/// 始终通过 PinWindow.GetCompositeImageForOutput 生成实时合成缩略图，严禁直接渲染未脱敏底图。
/// </summary>
public sealed partial class PinEdgeShelfWindow
{
    private const double CardThumbnailLogicalMaxWidth = 244.0;
    private const double CardThumbnailLogicalMaxHeight = 96.0;

    private static readonly SolidColorBrush CardIdleBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x1A, 0x1A, 0x20));
    private static readonly SolidColorBrush CardHoverBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x23, 0x23, 0x2B));
    private static readonly SolidColorBrush CardActivePreviewBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x22, 0x22, 0x2C));
    private static readonly SolidColorBrush CardIdleBorderBrush = CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardHoverBorderBrush = CreateFrozenBrush(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardActivePreviewBorderBrush = CreateFrozenBrush(Color.FromRgb(0x4B, 0x7B, 0xF5));
    private static readonly SolidColorBrush ThumbViewportBackgroundBrush = CreateFrozenBrush(Color.FromRgb(0x0C, 0x0C, 0x0F));
    private static readonly SolidColorBrush CardActionIdleBgBrush = CreateFrozenBrush(Color.FromArgb(0xDC, 0x14, 0x14, 0x17));
    private static readonly SolidColorBrush CardActionBorderBrush = CreateFrozenBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardPreviewHoverBgBrush = CreateFrozenBrush(Color.FromArgb(0xEE, 0x3B, 0x6E, 0xF0));
    private static readonly SolidColorBrush CardCloseHoverBgBrush = CreateFrozenBrush(Color.FromArgb(0xEE, 0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush CardMetaTextBrush = CreateFrozenBrush(Color.FromRgb(0x9A, 0x9A, 0xA6));
    private static readonly SolidColorBrush CardMarkerBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(0xDC, 0x14, 0x14, 0x17));
    private static readonly SolidColorBrush CardMarkerBadgeTextBrush = CreateFrozenBrush(Color.FromRgb(0xF4, 0xF4, 0xF6));
    private static readonly SolidColorBrush ClickThroughBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(0x26, 0x14, 0xB8, 0xA6));
    private static readonly SolidColorBrush ClickThroughBadgeFgBrush = CreateFrozenBrush(Color.FromRgb(0x5E, 0xEA, 0xD4));
    private static readonly SolidColorBrush AnnotatedBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(0x26, 0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush AnnotatedBadgeFgBrush = CreateFrozenBrush(Color.FromRgb(0x6E, 0xE7, 0xB7));
    private static readonly SolidColorBrush CollapsedBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(0x26, 0x94, 0xA3, 0xB8));
    private static readonly SolidColorBrush CollapsedBadgeFgBrush = CreateFrozenBrush(Color.FromRgb(0xD4, 0xD4, 0xDC));

    private readonly Dictionary<PinWindow, CapturedImage> _renderedCardThumbnails = [];
    private readonly Dictionary<PinWindow, Border> _cardBorders = [];
    private readonly Dictionary<PinWindow, Button> _cardPreviewButtons = [];
    private readonly Dictionary<PinWindow, Button> _cardCloseButtons = [];
    private readonly Dictionary<PinWindow, Border?> _cardMarkerBadges = [];
    private readonly Dictionary<PinWindow, Border?> _cardColorStrips = [];

    internal CapturedImage? GetRenderedThumbnailForTesting(PinWindow pin)
    {
        return _renderedCardThumbnails.TryGetValue(pin, out CapturedImage? thumb) ? thumb : null;
    }

    internal Button? GetCardPreviewButtonForTesting(PinWindow pin)
    {
        return _cardPreviewButtons.TryGetValue(pin, out Button? button) ? button : null;
    }

    internal Button? GetCardCloseButtonForTesting(PinWindow pin)
    {
        return _cardCloseButtons.TryGetValue(pin, out Button? button) ? button : null;
    }

    internal Border? GetCardMarkerBadgeForTesting(PinWindow pin)
    {
        return _cardMarkerBadges.TryGetValue(pin, out Border? badge) ? badge : null;
    }

    internal Border? GetCardColorStripForTesting(PinWindow pin)
    {
        return _cardColorStrips.TryGetValue(pin, out Border? strip) ? strip : null;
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

        UpdateCardPreviewSelectionVisuals();
    }

    private void ClearDrawerCards()
    {
        _renderedCardThumbnails.Clear();
        _cardBorders.Clear();
        _cardPreviewButtons.Clear();
        _cardCloseButtons.Clear();
        _cardMarkerBadges.Clear();
        _cardColorStrips.Clear();

        for (int i = 0; i < CardsPanel.Children.Count; i++)
        {
            if (CardsPanel.Children[i] is Border card)
            {
                ClearCardImageSources(card);
            }
        }

        CardsPanel.Children.Clear();
    }

    private void UpdateCardPreviewSelectionVisuals()
    {
        foreach (KeyValuePair<PinWindow, Border> pair in _cardBorders)
        {
            PinWindow pin = pair.Key;
            Border card = pair.Value;
            bool isPreviewed = ReferenceEquals(pin, _previewedPin) && HasActivePreview;
            bool isHover = card.IsMouseOver;

            card.Background = isPreviewed
                ? CardActivePreviewBackgroundBrush
                : (isHover ? CardHoverBackgroundBrush : CardIdleBackgroundBrush);
            card.BorderBrush = isPreviewed
                ? CardActivePreviewBorderBrush
                : (isHover ? CardHoverBorderBrush : CardIdleBorderBrush);

            if (_cardPreviewButtons.TryGetValue(pin, out Button? previewBtn))
            {
                previewBtn.Visibility = (isHover || isPreviewed) ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private Border BuildPreviewCard(PinWindow pin, int maxThumbPxW, int maxThumbPxH, bool isLast)
    {
        CapturedImage composite = pin.GetCompositeImageForOutput(commitPendingIfEditing: true);
        CapturedImage thumbnail = PinImageTransformer.CreateThumbnail(composite, maxThumbPxW, maxThumbPxH);
        _renderedCardThumbnails[pin] = thumbnail;

        WriteableBitmap bitmap = CreateBitmapFromCapturedImage(thumbnail, _dpiScaleX * 96.0, _dpiScaleY * 96.0);

        Image thumbImage = new()
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(thumbImage, BitmapScalingMode.HighQuality);

        Border card = new()
        {
            Tag = pin,
            Background = CardIdleBackgroundBrush,
            BorderBrush = CardIdleBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : PinEdgeShelfMath.DefaultDrawerCardSpacingLogicalPixels),
            Cursor = Cursors.Hand,
            ClipToBounds = true
        };

        Button previewButton = CreateCardPreviewButton(pin, card);
        Button closeButton = CreateCardCloseButton(pin);
        _cardPreviewButtons[pin] = previewButton;
        _cardCloseButtons[pin] = closeButton;

        StackPanel actionButtons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4)
        };
        actionButtons.Children.Add(previewButton);
        actionButtons.Children.Add(closeButton);

        Grid previewHost = new()
        {
            Height = CardThumbnailLogicalMaxHeight,
            Background = ThumbViewportBackgroundBrush,
            ClipToBounds = true
        };
        previewHost.Children.Add(thumbImage);

        Border? markerBadge = null;
        if (!pin.Marker.IsEmpty)
        {
            markerBadge = BuildCardMarkerBadge(pin.Marker);
            previewHost.Children.Add(markerBadge);
        }

        _cardMarkerBadges[pin] = markerBadge;
        previewHost.Children.Add(actionButtons);

        Border previewFrame = new()
        {
            CornerRadius = new CornerRadius(5),
            ClipToBounds = true,
            Child = previewHost
        };

        DockPanel infoBar = BuildCardInfoBar(pin);

        StackPanel cardStack = new()
        {
            Orientation = Orientation.Vertical,
            Margin = new Thickness(6)
        };
        cardStack.Children.Add(previewFrame);
        cardStack.Children.Add(infoBar);

        Grid cardLayout = new();
        cardLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cardLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Border? colorStrip = null;
        if (pin.Marker.Color != PinMarkerColor.None)
        {
            colorStrip = new Border
            {
                Width = 3,
                Background = PinMarkerVisuals.GetAccentBrush(pin.Marker.Color),
                CornerRadius = new CornerRadius(6, 0, 0, 6),
                IsHitTestVisible = false
            };
            Grid.SetColumn(colorStrip, 0);
            cardLayout.Children.Add(colorStrip);
        }

        _cardColorStrips[pin] = colorStrip;
        Grid.SetColumn(cardStack, 1);
        cardLayout.Children.Add(cardStack);

        card.Child = cardLayout;
        card.ContextMenu = BuildCardContextMenu(pin, card);
        _cardBorders[pin] = card;

        card.MouseEnter += (_, _) =>
        {
            bool isPreviewed = ReferenceEquals(pin, _previewedPin) && HasActivePreview;
            card.Background = isPreviewed ? CardActivePreviewBackgroundBrush : CardHoverBackgroundBrush;
            card.BorderBrush = isPreviewed ? CardActivePreviewBorderBrush : CardHoverBorderBrush;
            previewButton.Visibility = Visibility.Visible;
            closeButton.Visibility = Visibility.Visible;
        };
        card.MouseLeave += (_, _) =>
        {
            bool isPreviewed = ReferenceEquals(pin, _previewedPin) && HasActivePreview;
            card.Background = isPreviewed ? CardActivePreviewBackgroundBrush : CardIdleBackgroundBrush;
            card.BorderBrush = isPreviewed ? CardActivePreviewBorderBrush : CardIdleBorderBrush;
            previewButton.Visibility = isPreviewed ? Visibility.Visible : Visibility.Collapsed;
            closeButton.Visibility = Visibility.Collapsed;
        };
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled ||
                IsVisualDescendant(e.OriginalSource as DependencyObject, previewButton) ||
                IsVisualDescendant(e.OriginalSource as DependencyObject, closeButton))
            {
                return;
            }

            e.Handled = true;
            UndockCardPin(pin);
        };

        return card;
    }

    private Button CreateCardPreviewButton(PinWindow pin, Border card)
    {
        Viewbox iconView = new()
        {
            Width = 11,
            Height = 11,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
            Child = new Path
            {
                Data = (Geometry)FindResource("IconLoupeGeometry"),
                Style = (Style)FindResource("VectorStrokeIcon16Style"),
                Stroke = Brushes.White,
                StrokeThickness = 1.8
            }
        };

        Border previewChrome = new()
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = CardActionIdleBgBrush,
            BorderBrush = CardActionBorderBrush,
            BorderThickness = new Thickness(1),
            Child = iconView
        };

        Button previewButton = new()
        {
            Tag = pin,
            Style = (Style)FindResource("ShelfCardCloseButtonStyle"),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = "放大预览",
            Content = previewChrome
        };

        previewButton.MouseEnter += (_, _) => previewChrome.Background = CardPreviewHoverBgBrush;
        previewButton.MouseLeave += (_, _) => previewChrome.Background = CardActionIdleBgBrush;
        previewButton.Click += (_, e) =>
        {
            e.Handled = true;
            ShowPreviewForPin(pin, ResolveCardCenterYPhysical(card), activatePreview: true);
        };

        return previewButton;
    }

    private Button CreateCardCloseButton(PinWindow pin)
    {
        Border closeChrome = new()
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = CardActionIdleBgBrush,
            BorderBrush = CardActionBorderBrush,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = "×",
                Foreground = Brushes.White,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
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
            ToolTip = "直接关闭该贴图",
            Content = closeChrome
        };

        closeButton.MouseEnter += (_, _) => closeChrome.Background = CardCloseHoverBgBrush;
        closeButton.MouseLeave += (_, _) => closeChrome.Background = CardActionIdleBgBrush;
        closeButton.Click += (_, e) =>
        {
            e.Handled = true;
            CloseCardPin(pin);
        };

        return closeButton;
    }

    private void UndockCardPin(PinWindow pin)
    {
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
    }

    private void CloseCardPin(PinWindow pin)
    {
        _suppressDeactivateCollapse = true;
        try
        {
            _callbacks.RequestClosePin(this, pin);
        }
        finally
        {
            _suppressDeactivateCollapse = false;
        }
    }

    private int ResolveCardCenterYPhysical(Border card)
    {
        if (IsLoaded && card.ActualHeight > 0)
        {
            try
            {
                Point localCenter = card.TranslatePoint(new Point(0, card.ActualHeight / 2.0), this);
                return _currentPhysicalBounds.Top + (int)Math.Round(localCenter.Y * _dpiScaleY, MidpointRounding.AwayFromZero);
            }
            catch (InvalidOperationException)
            {
            }
        }

        return _currentPhysicalBounds.Top + (_currentPhysicalBounds.Height / 2);
    }
}
