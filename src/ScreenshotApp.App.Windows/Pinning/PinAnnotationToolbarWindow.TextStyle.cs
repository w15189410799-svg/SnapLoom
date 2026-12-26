using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
    private readonly PopupToggleReopenGuard _fontFamilyPopupReopenGuard = new();
    private readonly PopupToggleReopenGuard _fontSizePopupReopenGuard = new();

    private bool _isSyncingTextStyleControls;
    private bool _isFontSizeSliderDragging;
    private bool _fontCatalogRequested;
    private IReadOnlyList<SystemFontOption> _loadedSystemFonts = [];
    private IReadOnlyList<SystemFontOption>? _lastRenderedFontCatalog;
    private string? _lastRenderedSelectedFontKey;
    private FontPickerItemViewModel? _lastRenderedSelectedFontVm;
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
            CloseFontFamilyPopupProgrammatically();
            closed = true;
        }

        if (FontSizePopup.IsOpen)
        {
            CloseFontSizePopupProgrammatically();
            closed = true;
        }

        _fontFamilyPopupGuard.Detach();
        _fontSizePopupGuard.Detach();
        return closed;
    }

    private void CloseFontFamilyPopupProgrammatically()
    {
        if (!FontFamilyPopup.IsOpen)
        {
            return;
        }

        _fontFamilyPopupReopenGuard.MarkProgrammaticClose();
        FontFamilyPopup.IsOpen = false;
    }

    private void CloseFontSizePopupProgrammatically()
    {
        if (!FontSizePopup.IsOpen)
        {
            return;
        }

        _fontSizePopupReopenGuard.MarkProgrammaticClose();
        FontSizePopup.IsOpen = false;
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
            RefreshFontFamilyListItems(scrollToSelected: false);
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
                    RefreshFontFamilyListItems(scrollToSelected: true);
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
                    RefreshFontFamilyListItems(scrollToSelected: false);
                }
            });
        }
    }

    private void RefreshFontFamilyListItems(bool scrollToSelected)
    {
        if (_loadedSystemFonts.Count == 0 && SystemFontCatalog.TryGetCachedFonts() is { } cached)
        {
            _loadedSystemFonts = cached;
        }

        if (_loadedSystemFonts.Count == 0)
        {
            _lastRenderedFontCatalog = null;
            _lastRenderedSelectedFontKey = null;
            _lastRenderedSelectedFontVm = null;
            FontLoadingText.Visibility = Visibility.Visible;
            FontFamilyListBox.ItemsSource = null;
            return;
        }

        bool catalogChanged = !ReferenceEquals(_lastRenderedFontCatalog, _loadedSystemFonts);
        bool selectionChanged = !string.Equals(_lastRenderedSelectedFontKey, _displayedFontFamilyKey, StringComparison.OrdinalIgnoreCase);

        if (!catalogChanged && !selectionChanged && FontFamilyListBox.ItemsSource is not null)
        {
            if (scrollToSelected && _lastRenderedSelectedFontVm is not null)
            {
                FontFamilyListBox.ScrollIntoView(_lastRenderedSelectedFontVm);
            }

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

        _lastRenderedFontCatalog = _loadedSystemFonts;
        _lastRenderedSelectedFontKey = _displayedFontFamilyKey;
        _lastRenderedSelectedFontVm = selectedVm;

        FontFamilyListBox.ItemsSource = items;
        if (scrollToSelected && selectedVm is not null)
        {
            FontFamilyListBox.ScrollIntoView(selectedVm);
        }
    }

    private void OnTextFontFamilyButtonPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_fontFamilyPopupReopenGuard.ShouldHandleTriggerPreviewMouseLeftButtonDown())
        {
            e.Handled = true;
        }
    }

    private void OnTextFontFamilyButtonClick(object sender, RoutedEventArgs e)
    {
        if (_fontFamilyPopupReopenGuard.ConsumeClickSuppression())
        {
            return;
        }

        bool openNext = !FontFamilyPopup.IsOpen;
        CloseFontSizePopupProgrammatically();
        if (openNext)
        {
            FontFamilyPopup.IsOpen = true;
        }
        else
        {
            CloseFontFamilyPopupProgrammatically();
        }
    }

    private void OnFontFamilyPopupOpened(object? sender, EventArgs e)
    {
        _fontFamilyPopupReopenGuard.NotifyOpened();
        _fontFamilyPopupGuard.Attach(FontFamilyPopup);
        EnsureSystemFontsRequestedAsync();
        RefreshFontFamilyListItems(scrollToSelected: true);
    }

    private void OnFontFamilyPopupClosed(object? sender, EventArgs e)
    {
        _fontFamilyPopupGuard.Detach();
        _fontFamilyPopupReopenGuard.NotifyClosed(TextFontFamilyButton);
    }

    private void OnFontFamilyItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string familyKey })
        {
            CloseFontFamilyPopupProgrammatically();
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

    private void OnFontSizeValueButtonPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_fontSizePopupReopenGuard.ShouldHandleTriggerPreviewMouseLeftButtonDown())
        {
            e.Handled = true;
        }
    }

    private void OnFontSizeValueButtonClick(object sender, RoutedEventArgs e)
    {
        if (_fontSizePopupReopenGuard.ConsumeClickSuppression())
        {
            return;
        }

        bool openNext = !FontSizePopup.IsOpen;
        CloseFontFamilyPopupProgrammatically();
        if (openNext)
        {
            FontSizePopup.IsOpen = true;
        }
        else
        {
            CloseFontSizePopupProgrammatically();
        }
    }

    private void OnFontSizePopupOpened(object? sender, EventArgs e)
    {
        _fontSizePopupReopenGuard.NotifyOpened();
        _isFontSizeSliderDragging = false;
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
        _isFontSizeSliderDragging = false;
        _fontSizePopupGuard.Detach();
        _fontSizePopupReopenGuard.NotifyClosed(FontSizeValueButton);
        _ownerPin.HandleToolbarCommitTextFontSizePreview();
    }

    private void OnFontSizeChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int logicalSize))
        {
            CloseFontSizePopupProgrammatically();
            _ownerPin.HandleToolbarSetTextFontSize(logicalSize);
        }
    }

    private void OnFontSizeSliderDragStarted(object sender, DragStartedEventArgs e)
    {
        _isFontSizeSliderDragging = true;
    }

    private void OnFontSizeSliderDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isFontSizeSliderDragging = false;
        _ownerPin.HandleToolbarCommitTextFontSizePreview();
    }

    private void OnFontSizeSliderPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isFontSizeSliderDragging)
        {
            _ownerPin.HandleToolbarCommitTextFontSizePreview();
        }
    }

    private void OnFontSizeSliderPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!_isFontSizeSliderDragging)
        {
            _ownerPin.HandleToolbarCommitTextFontSizePreview();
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

        _ownerPin.HandleToolbarPreviewTextFontSize(logicalSize);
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
