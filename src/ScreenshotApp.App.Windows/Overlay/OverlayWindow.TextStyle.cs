using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Text;
using ScreenshotApp.Core.Annotations;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层文字样式栏（TextStyleHost）：本机字体按需异步加载与搜索、自由字号步进/快捷网格/连续滑块/滚轮及分层 Esc 交互。
/// </summary>
public sealed partial class OverlayWindow
{
    private bool _isSyncingTextStyleControls;
    private bool _fontCatalogRequested;
    private IReadOnlyList<SystemFontOption> _loadedSystemFonts = [];
    private string _displayedFontFamilyKey = AnnotationStyleMetrics.DefaultTextFontFamily;
    private float _displayedLogicalFontSize = AnnotationStyleMetrics.DefaultLogicalFontSize;

    internal bool IsTextStyleHostVisible => TextStyleHost.Visibility == Visibility.Visible;

    internal bool IsFontFamilyPopupOpen => FontFamilyPopup.IsOpen;

    internal bool IsFontSizePopupOpen => FontSizePopup.IsOpen;

    internal string TextFontFamilyDisplayText => TextFontFamilyLabel.Text;

    internal string TextFontSizeDisplayText => FontSizeValueLabel.Text;

    internal Button TextFontFamilyButtonControl => TextFontFamilyButton;

    internal Button FontSizeDecrementButtonControl => FontSizeDecrementButton;

    internal Button FontSizeValueButtonControl => FontSizeValueButton;

    internal Button FontSizeIncrementButtonControl => FontSizeIncrementButton;

    internal Slider FontSizeSliderControl => FontSizeSlider;

    internal TextBox FontSearchTextBoxControl => FontSearchTextBox;

    internal TextBox FontSizeInputTextBoxControl => FontSizeInputTextBox;

    internal ListBox FontFamilyListBoxControl => FontFamilyListBox;

    internal StackPanel TextFontSizeStepperHostControl => TextFontSizeStepperHost;

    internal IReadOnlyList<Button> FontSizePresetButtons =>
        FontSizePresetGrid.Children.OfType<Button>().ToArray();

    internal bool TryCloseOpenTextStylePopups()
    {
        bool closed = false;
        if (FontFamilyPopup.IsOpen)
        {
            FontFamilyPopup.IsOpen = false;
            closed = true;
        }

        if (FontSizePopup.IsOpen)
        {
            FontSizePopup.IsOpen = false;
            closed = true;
        }

        return closed;
    }

    internal void CloseTextStylePopups()
    {
        _ = TryCloseOpenTextStylePopups();
    }

    private bool IsTextStylePopupInputFocused()
    {
        return (FontFamilyPopup.IsOpen && FontSearchTextBox.IsKeyboardFocusWithin) ||
               (FontSizePopup.IsOpen && FontSizeInputTextBox.IsKeyboardFocusWithin);
    }

    private void SyncTextStyleControls(AnnotationSessionState annotations, double styleDpiScale)
    {
        float logicalSize = annotations.GetDisplayTextLogicalFontSize(styleDpiScale);
        string familyKey = annotations.GetDisplayTextFontFamily();

        _displayedLogicalFontSize = logicalSize;
        _displayedFontFamilyKey = familyKey;

        int roundedSize = (int)Math.Round(logicalSize, MidpointRounding.AwayFromZero);
        string sizeText = roundedSize.ToString(CultureInfo.InvariantCulture);
        string displayName = SystemFontCatalog.ResolveDisplayName(familyKey);

        _isSyncingTextStyleControls = true;
        try
        {
            TextFontFamilyLabel.Text = displayName;
            TextFontFamilyButton.ToolTip = string.Equals(displayName, familyKey, StringComparison.OrdinalIgnoreCase)
                ? $"字体：{displayName}"
                : $"字体：{displayName} ({familyKey})";
            FontSizeValueLabel.Text = sizeText;
            FontSizeDecrementButton.IsEnabled = logicalSize > AnnotationStyleMetrics.MinLogicalFontSize;
            FontSizeIncrementButton.IsEnabled = logicalSize < AnnotationStyleMetrics.MaxLogicalFontSize;
            FontSizeSlider.Value = roundedSize;

            if (!FontSizeInputTextBox.IsKeyboardFocusWithin)
            {
                FontSizeInputTextBox.Text = sizeText;
            }

            SyncFontSizePresetChips(roundedSize);
        }
        finally
        {
            _isSyncingTextStyleControls = false;
        }

        if (FontFamilyPopup.IsOpen)
        {
            RefreshFontFamilyListItems();
        }

        EnsureSystemFontsRequestedAsync();
    }

    private void SyncFontSizePresetChips(int currentLogicalSize)
    {
        Style normalChip = (Style)FindResource("TextSizeChipButtonStyle");
        Style activeChip = (Style)FindResource("TextSizeChipActiveButtonStyle");

        foreach (UIElement child in FontSizePresetGrid.Children)
        {
            if (child is Button { Tag: string tag } btn &&
                int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int chipSize))
            {
                btn.Style = chipSize == currentLogicalSize ? activeChip : normalChip;
            }
        }
    }

    private void EnsureSystemFontsRequestedAsync()
    {
        if (SystemFontCatalog.TryGetCachedFonts() is { } cached)
        {
            _loadedSystemFonts = cached;
            _fontCatalogRequested = true;
            return;
        }

        if (_fontCatalogRequested)
        {
            return;
        }

        _fontCatalogRequested = true;
        _ = LoadSystemFontsAsync();
    }

    private async Task LoadSystemFontsAsync()
    {
        try
        {
            IReadOnlyList<SystemFontOption> fonts = await SystemFontCatalog.GetFontsAsync().ConfigureAwait(false);
            _ = Dispatcher.BeginInvoke(() =>
            {
                _loadedSystemFonts = fonts;
                if (TextStyleHost.Visibility == Visibility.Visible)
                {
                    string displayName = SystemFontCatalog.ResolveDisplayName(_displayedFontFamilyKey);
                    TextFontFamilyLabel.Text = displayName;
                    TextFontFamilyButton.ToolTip = string.Equals(displayName, _displayedFontFamilyKey, StringComparison.OrdinalIgnoreCase)
                        ? $"字体：{displayName}"
                        : $"字体：{displayName} ({_displayedFontFamilyKey})";
                }

                if (FontFamilyPopup.IsOpen)
                {
                    RefreshFontFamilyListItems();
                }
            });
        }
        catch
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _fontCatalogRequested = false;
                if (FontFamilyPopup.IsOpen)
                {
                    RefreshFontFamilyListItems();
                }
            });
        }
    }

    private void RefreshFontFamilyListItems()
    {
        if (_loadedSystemFonts.Count == 0 && SystemFontCatalog.TryGetCachedFonts() is { } cached)
        {
            _loadedSystemFonts = cached;
        }

        if (_loadedSystemFonts.Count == 0)
        {
            FontLoadingText.Visibility = Visibility.Visible;
            FontEmptyText.Visibility = Visibility.Collapsed;
            FontFamilyListBox.ItemsSource = null;
            return;
        }

        FontLoadingText.Visibility = Visibility.Collapsed;
        string query = FontSearchTextBox.Text.Trim();
        List<FontPickerItemViewModel> items = new(_loadedSystemFonts.Count);
        FontPickerItemViewModel? selectedVm = null;

        for (int i = 0; i < _loadedSystemFonts.Count; i++)
        {
            SystemFontOption option = _loadedSystemFonts[i];
            if (query.Length > 0 &&
                !option.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !option.FamilyKey.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool isSelected = string.Equals(option.FamilyKey, _displayedFontFamilyKey, StringComparison.OrdinalIgnoreCase);
            FontPickerItemViewModel vm = new(option.FamilyKey, option.DisplayName, isSelected, option.IsCommon);
            items.Add(vm);
            if (isSelected)
            {
                selectedVm = vm;
            }
        }

        FontFamilyListBox.ItemsSource = items;
        FontEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selectedVm is not null)
        {
            FontFamilyListBox.ScrollIntoView(selectedVm);
        }
    }

    private void OnTextFontFamilyButtonClick(object sender, RoutedEventArgs e)
    {
        bool openNext = !FontFamilyPopup.IsOpen;
        FontSizePopup.IsOpen = false;
        FontFamilyPopup.IsOpen = openNext;
    }

    private void OnFontFamilyPopupOpened(object? sender, EventArgs e)
    {
        FontSearchTextBox.Text = string.Empty;
        FontSearchPlaceholder.Visibility = Visibility.Visible;
        EnsureSystemFontsRequestedAsync();
        RefreshFontFamilyListItems();
    }

    private void OnFontSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        FontSearchPlaceholder.Visibility = string.IsNullOrEmpty(FontSearchTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (FontFamilyPopup.IsOpen)
        {
            RefreshFontFamilyListItems();
        }
    }

    private void OnFontSearchTextBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FontFamilyPopup.IsOpen = false;
            _coordinator.RestoreFocusToActiveTextEditor();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && FontFamilyListBox.Items.Count > 0 && FontFamilyListBox.Items[0] is FontPickerItemViewModel first)
        {
            SelectFontFamilyFromPopup(first.FamilyKey);
            e.Handled = true;
        }
    }

    private void OnFontFamilyPopupPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FontFamilyPopup.IsOpen = false;
            _coordinator.RestoreFocusToActiveTextEditor();
            e.Handled = true;
        }
    }

    private void OnFontFamilyItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string familyKey })
        {
            SelectFontFamilyFromPopup(familyKey);
        }
    }

    private void SelectFontFamilyFromPopup(string familyKey)
    {
        FontFamilyPopup.IsOpen = false;
        _coordinator.HandleSetTextFontFamily(familyKey);
    }

    private void OnFontSizeDecrementButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleStepTextFontSize(-1);
    }

    private void OnFontSizeIncrementButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleStepTextFontSize(1);
    }

    private void OnFontSizeValueButtonClick(object sender, RoutedEventArgs e)
    {
        bool openNext = !FontSizePopup.IsOpen;
        FontFamilyPopup.IsOpen = false;
        FontSizePopup.IsOpen = openNext;
    }

    private void OnFontSizePopupOpened(object? sender, EventArgs e)
    {
        int rounded = (int)Math.Round(_displayedLogicalFontSize, MidpointRounding.AwayFromZero);
        _isSyncingTextStyleControls = true;
        try
        {
            FontSizeSlider.Value = rounded;
            FontSizeInputTextBox.Text = rounded.ToString(CultureInfo.InvariantCulture);
            SyncFontSizePresetChips(rounded);
        }
        finally
        {
            _isSyncingTextStyleControls = false;
        }
    }

    private void OnFontSizePopupPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FontSizePopup.IsOpen = false;
            _coordinator.RestoreFocusToActiveTextEditor();
            e.Handled = true;
        }
    }

    private void OnFontSizeChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int logicalSize))
        {
            FontSizePopup.IsOpen = false;
            _coordinator.HandleSetTextFontSize(logicalSize);
        }
    }

    private void OnFontSizeSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingTextStyleControls || !IsInitialized || !FontSizePopup.IsOpen)
        {
            return;
        }

        float logicalSize = AnnotationStyleMetrics.ClampLogicalFontSize((float)e.NewValue);
        if (MathF.Abs(logicalSize - _displayedLogicalFontSize) < 0.5f)
        {
            return;
        }

        _coordinator.HandleSetTextFontSize(logicalSize);
    }

    private void OnFontSizeInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FontSizePopup.IsOpen = false;
            _coordinator.RestoreFocusToActiveTextEditor();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            CommitFontSizeInputText();
            FontSizePopup.IsOpen = false;
            _coordinator.RestoreFocusToActiveTextEditor();
            e.Handled = true;
        }
    }

    private void OnFontSizeInputLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (FontSizePopup.IsOpen)
        {
            CommitFontSizeInputText();
        }
    }

    private void CommitFontSizeInputText()
    {
        if (float.TryParse(FontSizeInputTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
        {
            _coordinator.HandleSetTextFontSize(parsed);
        }
        else
        {
            FontSizeInputTextBox.Text = ((int)Math.Round(_displayedLogicalFontSize, MidpointRounding.AwayFromZero))
                .ToString(CultureInfo.InvariantCulture);
        }
    }

    private void OnTextFontSizeAreaPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0)
        {
            return;
        }

        int steps = e.Delta / Mouse.MouseWheelDeltaForOneLine;
        if (steps == 0)
        {
            steps = Math.Sign(e.Delta);
        }

        _coordinator.HandleStepTextFontSize(steps, stepPixels: 1f);
        e.Handled = true;
    }

    private void OnTextStylePopupClosed(object? sender, EventArgs e)
    {
        if (!FontFamilyPopup.IsOpen && !FontSizePopup.IsOpen)
        {
            _coordinator.RestoreFocusToActiveTextEditor();
        }
    }
}
