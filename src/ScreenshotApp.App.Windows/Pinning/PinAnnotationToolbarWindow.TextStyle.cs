using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Text;
using ScreenshotApp.Core.Annotations;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图伴生工具条的文字样式栏（TextStyleHost）：
/// 在 WS_EX_NOACTIVATE 非激活模式下安全展开字体与自由字号炭黑浮层，绝不抢焦、绝不中断贴图内联文字编辑。
/// </summary>
public sealed partial class PinAnnotationToolbarWindow
{
    private readonly NoActivatePopupGuard _fontFamilyPopupGuard = new();
    private readonly NoActivatePopupGuard _fontSizePopupGuard = new();

    private bool _isSyncingTextStyleControls;
    private bool _fontCatalogRequested;
    private IReadOnlyList<SystemFontOption> _loadedSystemFonts = [];
    private string _displayedFontFamilyKey = AnnotationStyleMetrics.DefaultTextFontFamily;
    private float _displayedLogicalFontSize = AnnotationStyleMetrics.DefaultLogicalFontSize;

    internal bool IsSizePresetHostVisible => SizePresetHost.Visibility == Visibility.Visible;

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

        _fontFamilyPopupGuard.Detach();
        _fontSizePopupGuard.Detach();
        return closed;
    }

    internal void CloseTextStylePopups()
    {
        _ = TryCloseOpenTextStylePopups();
    }

    private void SyncTextStyleControls(AnnotationSessionState session, double styleDpiScale)
    {
        float logicalSize = session.GetDisplayTextLogicalFontSize(styleDpiScale);
        string familyKey = session.GetDisplayTextFontFamily();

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
            FontSizePopupCurrentText.Text = $"{sizeText} px";
            FontSizeDecrementButton.IsEnabled = logicalSize > AnnotationStyleMetrics.MinLogicalFontSize;
            FontSizeIncrementButton.IsEnabled = logicalSize < AnnotationStyleMetrics.MaxLogicalFontSize;
            FontSizeSlider.Value = roundedSize;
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
                if (_isClosing || _isClosed)
                {
                    return;
                }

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
                if (_isClosing || _isClosed)
                {
                    return;
                }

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
            FontFamilyListBox.ItemsSource = null;
            return;
        }

        FontLoadingText.Visibility = Visibility.Collapsed;
        List<FontPickerItemViewModel> items = new(_loadedSystemFonts.Count);
        FontPickerItemViewModel? selectedVm = null;

        for (int i = 0; i < _loadedSystemFonts.Count; i++)
        {
            SystemFontOption option = _loadedSystemFonts[i];
            bool isSelected = string.Equals(option.FamilyKey, _displayedFontFamilyKey, StringComparison.OrdinalIgnoreCase);
            FontPickerItemViewModel vm = new(option.FamilyKey, option.DisplayName, isSelected, option.IsCommon);
            items.Add(vm);
            if (isSelected)
            {
                selectedVm = vm;
            }
        }

        FontFamilyListBox.ItemsSource = items;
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
        _fontFamilyPopupGuard.Attach(FontFamilyPopup);
        EnsureSystemFontsRequestedAsync();
        RefreshFontFamilyListItems();
    }

    private void OnFontFamilyPopupClosed(object? sender, EventArgs e)
    {
        _fontFamilyPopupGuard.Detach();
    }

    private void OnFontFamilyItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string familyKey })
        {
            FontFamilyPopup.IsOpen = false;
            _ownerPin.HandleToolbarSetTextFontFamily(familyKey);
        }
    }

    private void OnFontSizeDecrementButtonClick(object sender, RoutedEventArgs e)
    {
        _ownerPin.HandleToolbarStepTextFontSize(-1);
    }

    private void OnFontSizeIncrementButtonClick(object sender, RoutedEventArgs e)
    {
        _ownerPin.HandleToolbarStepTextFontSize(1);
    }

    private void OnFontSizeValueButtonClick(object sender, RoutedEventArgs e)
    {
        bool openNext = !FontSizePopup.IsOpen;
        FontFamilyPopup.IsOpen = false;
        FontSizePopup.IsOpen = openNext;
    }

    private void OnFontSizePopupOpened(object? sender, EventArgs e)
    {
        _fontSizePopupGuard.Attach(FontSizePopup);
        int rounded = (int)Math.Round(_displayedLogicalFontSize, MidpointRounding.AwayFromZero);
        _isSyncingTextStyleControls = true;
        try
        {
            FontSizeSlider.Value = rounded;
            FontSizePopupCurrentText.Text = $"{rounded.ToString(CultureInfo.InvariantCulture)} px";
            SyncFontSizePresetChips(rounded);
        }
        finally
        {
            _isSyncingTextStyleControls = false;
        }
    }

    private void OnFontSizePopupClosed(object? sender, EventArgs e)
    {
        _fontSizePopupGuard.Detach();
    }

    private void OnFontSizeChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int logicalSize))
        {
            FontSizePopup.IsOpen = false;
            _ownerPin.HandleToolbarSetTextFontSize(logicalSize);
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

        _ownerPin.HandleToolbarSetTextFontSize(logicalSize);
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

        _ownerPin.HandleToolbarStepTextFontSize(steps, stepPixels: 1f);
        e.Handled = true;
    }
}
