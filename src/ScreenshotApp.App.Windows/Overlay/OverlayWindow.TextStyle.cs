using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Text;
using ScreenshotApp.Core.Annotations;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层文字样式栏（TextStyleHost）：本机字体按需异步加载与搜索、自由字号步进/快捷网格/连续滑块/滚轮及分层 Esc 交互。
/// </summary>
public sealed partial class OverlayWindow
{
    private readonly PopupToggleReopenGuard _fontFamilyPopupReopenGuard = new();
    private readonly PopupToggleReopenGuard _fontSizePopupReopenGuard = new();
    private bool _isSyncingTextStyleControls;
    private bool _isFontSizeSliderDragging;
    private bool _isResettingFontSearchOnOpen;
    private bool _fontCatalogRequested;
    private IReadOnlyList<SystemFontOption> _loadedSystemFonts = [];
    private IReadOnlyList<SystemFontOption>? _lastRenderedFontCatalog;
    private string? _lastRenderedFontQuery;
    private string? _lastRenderedSelectedFontKey;
    private FontPickerItemViewModel? _lastRenderedSelectedFontVm;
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
            CloseFontFamilyPopupProgrammatically();
            closed = true;
        }

        if (FontSizePopup.IsOpen)
        {
            CloseFontSizePopupProgrammatically();
            closed = true;
        }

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
            _lastRenderedFontQuery = null;
            _lastRenderedSelectedFontKey = null;
            _lastRenderedSelectedFontVm = null;
            FontLoadingText.Visibility = Visibility.Visible;
            FontEmptyText.Visibility = Visibility.Collapsed;
            FontFamilyListBox.ItemsSource = null;
            return;
        }

        string query = FontSearchTextBox.Text.Trim();
        bool catalogChanged = !ReferenceEquals(_lastRenderedFontCatalog, _loadedSystemFonts);
        bool queryChanged = !string.Equals(_lastRenderedFontQuery, query, StringComparison.Ordinal);
        bool selectionChanged = !string.Equals(_lastRenderedSelectedFontKey, _displayedFontFamilyKey, StringComparison.OrdinalIgnoreCase);

        if (!catalogChanged && !queryChanged && !selectionChanged && FontFamilyListBox.ItemsSource is not null)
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

        _lastRenderedFontCatalog = _loadedSystemFonts;
        _lastRenderedFontQuery = query;
        _lastRenderedSelectedFontKey = _displayedFontFamilyKey;
        _lastRenderedSelectedFontVm = selectedVm;

        FontFamilyListBox.ItemsSource = items;
        FontEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        _isResettingFontSearchOnOpen = true;
        try
        {
            FontSearchTextBox.Text = string.Empty;
        }
        finally
        {
            _isResettingFontSearchOnOpen = false;
        }

        FontSearchPlaceholder.Visibility = Visibility.Visible;
        EnsureSystemFontsRequestedAsync();
        RefreshFontFamilyListItems(scrollToSelected: true);
    }

    private void OnFontFamilyPopupClosed(object? sender, EventArgs e)
    {
        _fontFamilyPopupReopenGuard.NotifyClosed(TextFontFamilyButton);
        RestoreFocusAfterTextStylePopupsClosed();
    }

    private void OnFontSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        FontSearchPlaceholder.Visibility = string.IsNullOrEmpty(FontSearchTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!_isResettingFontSearchOnOpen && FontFamilyPopup.IsOpen)
        {
            RefreshFontFamilyListItems(scrollToSelected: true);
        }
    }

    private void OnFontSearchTextBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseFontFamilyPopupProgrammatically();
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
            CloseFontFamilyPopupProgrammatically();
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
        CloseFontFamilyPopupProgrammatically();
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

    private void OnFontSizePopupClosed(object? sender, EventArgs e)
    {
        _isFontSizeSliderDragging = false;
        _fontSizePopupReopenGuard.NotifyClosed(FontSizeValueButton);
        _coordinator.HandleCommitTextFontSizePreview(restoreTextEditorFocus: false);
        RestoreFocusAfterTextStylePopupsClosed();
    }

    private void OnFontSizePopupPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseFontSizePopupProgrammatically();
            _coordinator.RestoreFocusToActiveTextEditor();
            e.Handled = true;
        }
    }

    private void OnFontSizeChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int logicalSize))
        {
            CloseFontSizePopupProgrammatically();
            _coordinator.HandleSetTextFontSize(logicalSize, restoreTextEditorFocus: true);
        }
    }

    private void OnFontSizeSliderDragStarted(object sender, DragStartedEventArgs e)
    {
        _isFontSizeSliderDragging = true;
    }

    private void OnFontSizeSliderDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isFontSizeSliderDragging = false;
        _coordinator.HandleCommitTextFontSizePreview(restoreTextEditorFocus: false);
    }

    private void OnFontSizeSliderPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isFontSizeSliderDragging)
        {
            _coordinator.HandleCommitTextFontSizePreview(restoreTextEditorFocus: false);
        }
    }

    private void OnFontSizeSliderPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!_isFontSizeSliderDragging)
        {
            _coordinator.HandleCommitTextFontSizePreview(restoreTextEditorFocus: false);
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

        _coordinator.HandlePreviewTextFontSize(logicalSize);
    }

    private void OnFontSizeInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseFontSizePopupProgrammatically();
            _coordinator.RestoreFocusToActiveTextEditor();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            string rawText = FontSizeInputTextBox.Text;
            CloseFontSizePopupProgrammatically();
            ApplyFontSizeInputText(rawText, restoreTextEditorFocus: true);
            e.Handled = true;
        }
    }

    private void OnFontSizeInputLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (FontSizePopup.IsOpen)
        {
            ApplyFontSizeInputText(FontSizeInputTextBox.Text, restoreTextEditorFocus: false);
        }
    }

    private void ApplyFontSizeInputText(string? rawText, bool restoreTextEditorFocus)
    {
        if (float.TryParse(rawText?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
        {
            _coordinator.HandleSetTextFontSize(parsed, restoreTextEditorFocus);
        }
        else
        {
            FontSizeInputTextBox.Text = ((int)Math.Round(_displayedLogicalFontSize, MidpointRounding.AwayFromZero))
                .ToString(CultureInfo.InvariantCulture);
            if (restoreTextEditorFocus && !FontFamilyPopup.IsOpen && !FontSizePopup.IsOpen)
            {
                _coordinator.RestoreFocusToActiveTextEditor();
            }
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

    private void RestoreFocusAfterTextStylePopupsClosed()
    {
        if (!FontFamilyPopup.IsOpen && !FontSizePopup.IsOpen)
        {
            _coordinator.RestoreFocusToActiveTextEditor();
        }
    }
}
