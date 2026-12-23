using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ScreenshotApp.Core.Pinning;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 活贴图原地内联炭黑标记编辑条（按 K 或菜单展开，无模态弹窗，按需懒创建、收起即彻底销毁）。
/// </summary>
public sealed partial class PinWindow
{
    private static readonly SolidColorBrush MarkerEditorBgBrush = CreateFrozenBrush(Color.FromArgb(0xF2, 0x18, 0x18, 0x1B));
    private static readonly SolidColorBrush MarkerEditorBorderBrush = CreateFrozenBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush MarkerEditorDividerBrush = CreateFrozenBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush MarkerEditorInputBgBrush = CreateFrozenBrush(Color.FromRgb(0x0D, 0x0D, 0x10));
    private static readonly SolidColorBrush MarkerEditorInputBorderBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush MarkerEditorButtonBgBrush = CreateFrozenBrush(Color.FromRgb(0x24, 0x24, 0x2B));
    private static readonly SolidColorBrush MarkerEditorTextBrush = CreateFrozenBrush(Color.FromRgb(0xF4, 0xF4, 0xF6));
    private static readonly SolidColorBrush MarkerEditorMutedBrush = CreateFrozenBrush(Color.FromRgb(0x88, 0x88, 0x94));
    private static readonly SolidColorBrush MarkerEditorConfirmBgBrush = CreateFrozenBrush(Color.FromRgb(0x3B, 0x6E, 0xF0));
    private static readonly SolidColorBrush MarkerSwatchActiveRingBrush = CreateFrozenBrush(Color.FromRgb(0xF4, 0xF4, 0xF6));
    private static readonly SolidColorBrush MarkerSwatchIdleRingBrush = CreateFrozenBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

    private bool _isMarkerEditorOpen;
    private bool _swallowNextOpeningKeyChar;
    private int _swallowOpeningKeyToken;
    private PinMarkerColor _markerDraftColor;
    private int? _markerDraftNumber;
    private TextBox? _markerBookmarkTextBox;
    private TextBlock? _markerPlaceholderText;
    private Button? _markerAutoNumberButton;
    private Button? _markerClearNumberButton;
    private readonly List<(PinMarkerColor Color, Border RingBorder)> _markerSwatchRings = [];

    internal bool IsMarkerEditorOpen => _isMarkerEditorOpen;

    internal TextBox? MarkerBookmarkTextBoxControl => _markerBookmarkTextBox;

    public bool OpenMarkerEditor(bool swallowOpeningKeyText = false)
    {
        if (_isClosed || _isBatchHidden || IsDocked || _isAnnotationEditMode || _isRulerMode)
        {
            return false;
        }

        if (_isThumbnailCollapsed)
        {
            ExpandFromThumbnail();
        }

        if (_isClickThrough)
        {
            SetClickThrough(false, showBadge: false);
        }

        DismissComparePrompt();
        CancelPendingLeftDrag();

        if (_isMarkerEditorOpen)
        {
            ArmOpeningKeyTextSwallow(swallowOpeningKeyText);
            FocusMarkerBookmarkTextBox(selectAll: true);
            return true;
        }

        _markerDraftColor = _marker.Color;
        _markerDraftNumber = _marker.Number;

        Border bar = BuildMarkerEditorBar(_marker.Bookmark ?? string.Empty);
        MarkerEditorHost.Children.Clear();
        MarkerEditorHost.Children.Add(bar);
        MarkerEditorHost.Visibility = Visibility.Visible;
        _isMarkerEditorOpen = true;

        UpdateHoverControlsVisibility(isPointerInside: false);
        SyncMarkerEditorDraftVisuals();

        if (IsVisible)
        {
            Activate();
        }

        ArmOpeningKeyTextSwallow(swallowOpeningKeyText);
        FocusMarkerBookmarkTextBox(selectAll: false);
        return true;
    }

    public void CloseMarkerEditor(bool commit)
    {
        if (!_isMarkerEditorOpen)
        {
            return;
        }

        string bookmarkText = _markerBookmarkTextBox?.Text ?? string.Empty;
        PinMarkerColor draftColor = _markerDraftColor;
        int? draftNumber = _markerDraftNumber;

        DestroyMarkerEditorVisuals();

        if (commit && !_isClosed)
        {
            PinMarker updated = new()
            {
                Color = draftColor,
                Number = draftNumber,
                Bookmark = bookmarkText
            };
            SetMarker(updated, showBadge: true);
        }

        if (!_isClosed)
        {
            UpdateHoverControlsVisibility(IsMouseOver);
            if (IsVisible)
            {
                _ = Focus();
            }
        }
    }

    private bool TryHandleMarkerEditorKeyDown(KeyEventArgs e)
    {
        if (!_isMarkerEditorOpen)
        {
            return false;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            CloseMarkerEditor(commit: false);
            e.Handled = true;
            return true;
        }

        if (key == Key.Enter)
        {
            CloseMarkerEditor(commit: true);
            e.Handled = true;
            return true;
        }

        // 编辑条处于输入态时阻断所有贴图单键快捷键（E/B/T/R/H/M/D/O/Space/K），但保留 TextBox 正常输入。
        return true;
    }

    private void CleanupMarkerEditorOnClose()
    {
        DestroyMarkerEditorVisuals();
    }

    private void DestroyMarkerEditorVisuals()
    {
        if (_markerBookmarkTextBox is not null)
        {
            _markerBookmarkTextBox.PreviewTextInput -= OnMarkerBookmarkPreviewTextInput;
            _markerBookmarkTextBox.TextChanged -= OnMarkerBookmarkTextChanged;
        }

        _isMarkerEditorOpen = false;
        _swallowNextOpeningKeyChar = false;
        _swallowOpeningKeyToken++;
        _markerBookmarkTextBox = null;
        _markerPlaceholderText = null;
        _markerAutoNumberButton = null;
        _markerClearNumberButton = null;
        _markerSwatchRings.Clear();
        MarkerEditorHost.Children.Clear();
        MarkerEditorHost.Visibility = Visibility.Collapsed;
    }

    private void SyncMarkerEditorFromExternalMarker(PinMarker marker)
    {
        if (!_isMarkerEditorOpen)
        {
            return;
        }

        _markerDraftColor = marker.Color;
        _markerDraftNumber = marker.Number;
        if (_markerBookmarkTextBox is not null)
        {
            string updatedBookmark = marker.Bookmark ?? string.Empty;
            if (!string.Equals(_markerBookmarkTextBox.Text, updatedBookmark, StringComparison.Ordinal))
            {
                _markerBookmarkTextBox.Text = updatedBookmark;
                _markerBookmarkTextBox.CaretIndex = updatedBookmark.Length;
            }
        }

        SyncMarkerEditorDraftVisuals();
    }

    private void ArmOpeningKeyTextSwallow(bool swallowOpeningKeyText)
    {
        _swallowOpeningKeyToken++;
        if (!swallowOpeningKeyText)
        {
            _swallowNextOpeningKeyChar = false;
            return;
        }

        int token = _swallowOpeningKeyToken;
        _swallowNextOpeningKeyChar = true;
        // Background 优先级严格晚于已入队的 Win32 WM_CHAR，既吞掉开窗同帧漏入的 'k'/'K'，又在无 WM_CHAR 时自动复位不误吞后续输入。
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_swallowOpeningKeyToken == token)
            {
                _swallowNextOpeningKeyChar = false;
            }
        });
    }

    private void OnMarkerBookmarkPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (!_swallowNextOpeningKeyChar)
        {
            return;
        }

        _swallowNextOpeningKeyChar = false;
        if (string.Equals(e.Text, "k", StringComparison.OrdinalIgnoreCase))
        {
            e.Handled = true;
        }
    }

    private Border BuildMarkerEditorBar(string initialBookmark)
    {
        _markerSwatchRings.Clear();
        WrapPanel content = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        StackPanel swatches = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 1)
        };
        for (int i = 0; i < PinMarkerVisuals.PaletteColors.Count; i++)
        {
            swatches.Children.Add(CreateColorSwatchButton(PinMarkerVisuals.PaletteColors[i]));
        }

        swatches.Children.Add(CreateColorSwatchButton(PinMarkerColor.None));
        content.Children.Add(swatches);
        content.Children.Add(CreateEditorDivider());

        StackPanel numberGroup = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 1)
        };
        _markerAutoNumberButton = CreateEditorChipButton("#", "自动分配序号", (_, _) =>
        {
            _markerDraftNumber = AllocateNextMarkerNumberForSelf();
            SyncMarkerEditorDraftVisuals();
            FocusMarkerBookmarkTextBox(selectAll: false);
        });
        Button minusBtn = CreateEditorChipButton("−", "减小序号", (_, _) =>
        {
            AdjustDraftNumber(-1);
            FocusMarkerBookmarkTextBox(selectAll: false);
        });
        Button plusBtn = CreateEditorChipButton("+", "增大序号", (_, _) =>
        {
            AdjustDraftNumber(1);
            FocusMarkerBookmarkTextBox(selectAll: false);
        });
        _markerClearNumberButton = CreateEditorChipButton("×", "清除序号", (_, _) =>
        {
            _markerDraftNumber = null;
            SyncMarkerEditorDraftVisuals();
            FocusMarkerBookmarkTextBox(selectAll: false);
        });

        numberGroup.Children.Add(_markerAutoNumberButton);
        numberGroup.Children.Add(minusBtn);
        numberGroup.Children.Add(plusBtn);
        numberGroup.Children.Add(_markerClearNumberButton);
        content.Children.Add(numberGroup);
        content.Children.Add(CreateEditorDivider());

        Grid inputGrid = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 4, 1)
        };
        _markerBookmarkTextBox = new TextBox
        {
            Text = initialBookmark,
            MaxLength = PinMarker.MaxBookmarkLength,
            MinWidth = 96,
            MaxWidth = 148,
            Height = 22,
            Background = MarkerEditorInputBgBrush,
            Foreground = MarkerEditorTextBrush,
            CaretBrush = Brushes.White,
            BorderBrush = MarkerEditorInputBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1, 6, 1),
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 11.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        _markerBookmarkTextBox.PreviewTextInput += OnMarkerBookmarkPreviewTextInput;
        _markerBookmarkTextBox.TextChanged += OnMarkerBookmarkTextChanged;

        _markerPlaceholderText = new TextBlock
        {
            Text = "输入书签...",
            Foreground = MarkerEditorMutedBrush,
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 11,
            Margin = new Thickness(8, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(initialBookmark) ? Visibility.Visible : Visibility.Collapsed
        };

        inputGrid.Children.Add(_markerBookmarkTextBox);
        inputGrid.Children.Add(_markerPlaceholderText);
        content.Children.Add(inputGrid);

        Button confirmBtn = CreateEditorChipButton("✓", "保存标记 (Enter)", (_, _) => CloseMarkerEditor(commit: true));
        confirmBtn.Background = MarkerEditorConfirmBgBrush;
        confirmBtn.Foreground = Brushes.White;
        confirmBtn.Margin = new Thickness(0, 1, 0, 1);
        content.Children.Add(confirmBtn);

        return new Border
        {
            Background = MarkerEditorBgBrush,
            BorderBrush = MarkerEditorBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 5, 7, 5),
            Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.Arrow,
            Child = content
        };
    }

    private Button CreateColorSwatchButton(PinMarkerColor color)
    {
        UIElement inner = color == PinMarkerColor.None
            ? new TextBlock
            {
                Text = "∅",
                Foreground = MarkerEditorMutedBrush,
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
            : new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = PinMarkerVisuals.GetAccentBrush(color)
            };

        Border ring = new()
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            BorderBrush = MarkerSwatchIdleRingBrush,
            BorderThickness = new Thickness(1.5),
            Child = inner
        };
        _markerSwatchRings.Add((color, ring));

        Button button = new()
        {
            Content = ring,
            Style = (Style)FindResource("PinMarkerSwatchButtonStyle"),
            Margin = new Thickness(1.5, 0, 1.5, 0),
            ToolTip = PinMarkerVisuals.GetDisplayName(color)
        };
        button.Click += (_, _) =>
        {
            _markerDraftColor = color;
            SyncMarkerEditorDraftVisuals();
            FocusMarkerBookmarkTextBox(selectAll: false);
        };
        return button;
    }

    private Button CreateEditorChipButton(string text, string toolTip, RoutedEventHandler onClick)
    {
        Button button = new()
        {
            Content = text,
            Style = (Style)FindResource("PinMarkerChipButtonStyle"),
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            MinWidth = 22,
            Height = 22,
            Padding = new Thickness(5, 0, 5, 0),
            Margin = new Thickness(1.5, 0, 1.5, 0),
            ToolTip = toolTip
        };
        button.Click += onClick;
        return button;
    }

    private static Border CreateEditorDivider()
    {
        return new Border
        {
            Width = 1,
            Height = 14,
            Background = MarkerEditorDividerBrush,
            Margin = new Thickness(5, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void AdjustDraftNumber(int delta)
    {
        if (!_markerDraftNumber.HasValue)
        {
            _markerDraftNumber = delta > 0 ? PinMarker.MinNumber : null;
        }
        else
        {
            int next = _markerDraftNumber.Value + delta;
            _markerDraftNumber = next < PinMarker.MinNumber
                ? null
                : Math.Min(next, PinMarker.MaxNumber);
        }

        SyncMarkerEditorDraftVisuals();
    }

    private void SyncMarkerEditorDraftVisuals()
    {
        for (int i = 0; i < _markerSwatchRings.Count; i++)
        {
            (PinMarkerColor swatchColor, Border ring) = _markerSwatchRings[i];
            ring.BorderBrush = swatchColor == _markerDraftColor
                ? MarkerSwatchActiveRingBrush
                : MarkerSwatchIdleRingBrush;
        }

        if (_markerAutoNumberButton is not null)
        {
            _markerAutoNumberButton.Content = _markerDraftNumber.HasValue
                ? string.Format(CultureInfo.InvariantCulture, "#{0}", _markerDraftNumber.Value)
                : "#";
        }

        if (_markerClearNumberButton is not null)
        {
            _markerClearNumberButton.IsEnabled = _markerDraftNumber.HasValue;
            _markerClearNumberButton.Opacity = _markerDraftNumber.HasValue ? 1.0 : 0.4;
        }
    }

    private void FocusMarkerBookmarkTextBox(bool selectAll)
    {
        if (_markerBookmarkTextBox is null)
        {
            return;
        }

        _ = _markerBookmarkTextBox.Focus();
        Keyboard.Focus(_markerBookmarkTextBox);
        if (selectAll)
        {
            _markerBookmarkTextBox.SelectAll();
        }
        else
        {
            _markerBookmarkTextBox.CaretIndex = _markerBookmarkTextBox.Text.Length;
        }
    }

    private void OnMarkerBookmarkTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_markerPlaceholderText is not null && _markerBookmarkTextBox is not null)
        {
            _markerPlaceholderText.Visibility = string.IsNullOrEmpty(_markerBookmarkTextBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }
}
