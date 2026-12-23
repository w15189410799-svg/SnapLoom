using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class ExportSettingsSection : UserControl
{
    private readonly SettingsWindowBridge _bridge;
    private AppSettingsSnapshot? _lastSnapshot;
    private ExportPreferences _currentPreferences = new();
    private bool _isBinding;

    public ExportSettingsSection(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
    }

    internal DateTimeOffset? SamplePreviewTimestampOverrideForTesting { get; set; }

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _lastSnapshot = snapshot;
        _currentPreferences = (snapshot.ExportPreferences ?? new ExportPreferences()).Normalize();

        bool canEdit = _bridge.UpdateExportPreferences is not null;

        _isBinding = true;
        try
        {
            FormatPngRadio.IsChecked = _currentPreferences.DefaultFormat == ExportImageFormat.Png;
            FormatJpegRadio.IsChecked = _currentPreferences.DefaultFormat == ExportImageFormat.Jpeg;
            FormatWebpRadio.IsChecked = _currentPreferences.DefaultFormat == ExportImageFormat.Webp;
            FormatPngRadio.IsEnabled = canEdit;
            FormatJpegRadio.IsEnabled = canEdit;
            FormatWebpRadio.IsEnabled = canEdit;

            ApplyQualityControlState(_currentPreferences, canEdit);

            FileNameTemplateTextBox.IsEnabled = canEdit;
            ResetTemplateButton.IsEnabled = canEdit &&
                !string.Equals(
                    _currentPreferences.FileNameTemplate,
                    ExportPreferences.DefaultFileNameTemplate,
                    StringComparison.Ordinal);

            if (!FileNameTemplateTextBox.IsKeyboardFocusWithin)
            {
                FileNameTemplateTextBox.Text = _currentPreferences.FileNameTemplate;
            }

            UpdateTemplatePreview(
                FileNameTemplateTextBox.IsKeyboardFocusWithin
                    ? FileNameTemplateTextBox.Text
                    : _currentPreferences.FileNameTemplate,
                _currentPreferences.DefaultFormat);

            ApplyQuickSaveDirectoryPresentation(_currentPreferences, snapshot, canEdit);

            DefaultSaveToQuickSaveToggle.IsChecked = _currentPreferences.DefaultSaveToQuickSaveDirectory;
            DefaultSaveToQuickSaveToggle.IsEnabled = canEdit;

            AutoSaveOnCopyToggle.IsChecked = _currentPreferences.AutoSaveOnCopy;
            AutoSaveOnCopyToggle.IsEnabled = canEdit;
        }
        finally
        {
            _isBinding = false;
        }
    }

    public void Cleanup()
    {
        SamplePreviewTimestampOverrideForTesting = null;
        _lastSnapshot = null;
    }

    private void ApplyQualityControlState(ExportPreferences preferences, bool canEdit)
    {
        ExportImageFormat format = preferences.DefaultFormat;
        if (format == ExportImageFormat.Png)
        {
            QualitySliderContainer.Visibility = Visibility.Collapsed;
            QualitySlider.IsEnabled = false;
            QualityValueText.Text = "无损";
            QualityValueText.Foreground = (Brush)FindResource("SettingsTextMutedBrush");
            QualityHintText.Text = "PNG 采用无损编码，无需调整压缩质量。";
            return;
        }

        QualitySliderContainer.Visibility = Visibility.Visible;
        QualitySlider.IsEnabled = canEdit;
        QualitySlider.Minimum = ExportPreferences.MinLossyQuality;
        QualitySlider.Maximum = format == ExportImageFormat.Webp
            ? ExportPreferences.MaxWebpLossyQuality
            : ExportPreferences.MaxLossyQuality;

        int effectiveQuality = preferences.GetEffectiveQuality(format);
        QualitySlider.Value = effectiveQuality;
        UpdateLossyQualityTexts(format, effectiveQuality);
    }

    private void UpdateLossyQualityTexts(ExportImageFormat format, int quality)
    {
        QualityValueText.Foreground = (Brush)FindResource("SettingsAccentBrush");
        QualityValueText.Text = string.Create(CultureInfo.InvariantCulture, $"{quality}%");

        if (format == ExportImageFormat.Webp)
        {
            QualityLabelText.Text = "WebP 有损压缩质量 (50% ~ 95%)";
            QualityHintText.Text = "WebP 仅走高效有损路径（50% ~ 95%），独立记忆质量并保障瞬时无卡顿导出。";
        }
        else
        {
            QualityLabelText.Text = "JPEG 有损压缩质量 (50% ~ 100%)";
            QualityHintText.Text = "JPEG 有损压缩质量（50% ~ 100%），推荐 85% ~ 92% 兼顾画质与体积。";
        }
    }

    private void UpdateTemplatePreview(string? templateText, ExportImageFormat format)
    {
        string preview = ExportFileNameTemplate.FormatSamplePreview(
            templateText,
            format,
            SamplePreviewTimestampOverrideForTesting);
        FileNamePreviewText.Text = preview;
        FileNamePreviewText.ToolTip = preview;
    }

    private void ApplyQuickSaveDirectoryPresentation(
        ExportPreferences prefs,
        AppSettingsSnapshot snapshot,
        bool canEdit)
    {
        bool hasCustomDir = !string.IsNullOrWhiteSpace(prefs.QuickSaveDirectory);
        if (hasCustomDir)
        {
            QuickSaveDirectoryText.Text = prefs.QuickSaveDirectory;
            QuickSaveDirectoryText.ToolTip = prefs.QuickSaveDirectory;
            QuickSaveDirectoryText.Foreground = (Brush)FindResource("SettingsTextPrimaryBrush");
        }
        else
        {
            string fallbackDir = !string.IsNullOrWhiteSpace(snapshot.DefaultQuickSaveDirectoryPath)
                ? snapshot.DefaultQuickSaveDirectoryPath
                : App.ResolveQuickSaveDirectory(prefs, lastSaveDirectory: null);
            QuickSaveDirectoryText.Text = $"默认回退：{fallbackDir}";
            QuickSaveDirectoryText.ToolTip = fallbackDir;
            QuickSaveDirectoryText.Foreground = (Brush)FindResource("SettingsTextSecondaryBrush");
        }

        BrowseQuickSaveDirectoryButton.IsEnabled = canEdit && _bridge.BrowseQuickSaveDirectory is not null;
        ResetQuickSaveDirectoryButton.IsEnabled = canEdit && hasCustomDir;
        OpenQuickSaveDirectoryButton.IsEnabled = _bridge.OpenQuickSaveDirectory is not null;
    }

    private void OnFormatChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        ExportImageFormat nextFormat = FormatJpegRadio.IsChecked == true
            ? ExportImageFormat.Jpeg
            : FormatWebpRadio.IsChecked == true
                ? ExportImageFormat.Webp
                : ExportImageFormat.Png;

        ExportPreferences next = (_currentPreferences with { DefaultFormat = nextFormat }).Normalize();
        _isBinding = true;
        try
        {
            ApplyQualityControlState(next, _bridge.UpdateExportPreferences is not null);
            UpdateTemplatePreview(FileNameTemplateTextBox.Text, nextFormat);
        }
        finally
        {
            _isBinding = false;
        }

        PublishPreferences(next);
    }

    private void OnQualitySliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isBinding || (!IsLoaded && _lastSnapshot is null))
        {
            return;
        }

        ExportImageFormat format = _currentPreferences.DefaultFormat;
        if (format == ExportImageFormat.Png)
        {
            return;
        }

        int maxQuality = format == ExportImageFormat.Webp
            ? ExportPreferences.MaxWebpLossyQuality
            : ExportPreferences.MaxLossyQuality;
        int quality = Math.Clamp(
            (int)Math.Round(e.NewValue, MidpointRounding.AwayFromZero),
            ExportPreferences.MinLossyQuality,
            maxQuality);
        UpdateLossyQualityTexts(format, quality);

        if (format == ExportImageFormat.Webp)
        {
            if (quality != _currentPreferences.GetEffectiveWebpQuality() || !_currentPreferences.WebpQuality.HasValue)
            {
                PublishPreferences(_currentPreferences with { WebpQuality = quality });
            }
        }
        else if (quality != _currentPreferences.GetEffectiveJpegQuality() || !_currentPreferences.JpegQuality.HasValue)
        {
            PublishPreferences(_currentPreferences with { JpegQuality = quality });
        }
    }

    private void OnTemplateTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        string raw = FileNameTemplateTextBox.Text ?? string.Empty;
        UpdateTemplatePreview(raw, _currentPreferences.DefaultFormat);

        if (string.IsNullOrWhiteSpace(raw))
        {
            ResetTemplateButton.IsEnabled = _bridge.UpdateExportPreferences is not null;
            return;
        }

        string normalized = ExportPreferences.NormalizeFileNameTemplate(raw);
        ResetTemplateButton.IsEnabled = _bridge.UpdateExportPreferences is not null &&
            !string.Equals(normalized, ExportPreferences.DefaultFileNameTemplate, StringComparison.Ordinal);

        if (!string.Equals(normalized, _currentPreferences.FileNameTemplate, StringComparison.Ordinal))
        {
            PublishPreferences(_currentPreferences with { FileNameTemplate = normalized });
        }
    }

    private void OnTemplateLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        string normalized = ExportPreferences.NormalizeFileNameTemplate(FileNameTemplateTextBox.Text);
        _isBinding = true;
        try
        {
            FileNameTemplateTextBox.Text = normalized;
            UpdateTemplatePreview(normalized, _currentPreferences.DefaultFormat);
            ResetTemplateButton.IsEnabled = _bridge.UpdateExportPreferences is not null &&
                !string.Equals(normalized, ExportPreferences.DefaultFileNameTemplate, StringComparison.Ordinal);
        }
        finally
        {
            _isBinding = false;
        }

        if (!string.Equals(normalized, _currentPreferences.FileNameTemplate, StringComparison.Ordinal))
        {
            PublishPreferences(_currentPreferences with { FileNameTemplate = normalized });
        }
    }

    private void OnResetTemplateClick(object sender, RoutedEventArgs e)
    {
        _isBinding = true;
        try
        {
            FileNameTemplateTextBox.Text = ExportPreferences.DefaultFileNameTemplate;
            UpdateTemplatePreview(ExportPreferences.DefaultFileNameTemplate, _currentPreferences.DefaultFormat);
            ResetTemplateButton.IsEnabled = false;
        }
        finally
        {
            _isBinding = false;
        }

        PublishPreferences(_currentPreferences with { FileNameTemplate = ExportPreferences.DefaultFileNameTemplate });
    }

    private void OnBrowseQuickSaveDirectoryClick(object sender, RoutedEventArgs e)
    {
        string? selected = _bridge.BrowseQuickSaveDirectory?.Invoke();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        PublishPreferences(_currentPreferences with { QuickSaveDirectory = selected.Trim() });
    }

    private void OnResetQuickSaveDirectoryClick(object sender, RoutedEventArgs e)
    {
        PublishPreferences(_currentPreferences with { QuickSaveDirectory = null });
    }

    private void OnOpenQuickSaveDirectoryClick(object sender, RoutedEventArgs e)
    {
        _bridge.OpenQuickSaveDirectory?.Invoke();
    }

    private void OnDefaultSaveToQuickSaveChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        PublishPreferences(_currentPreferences with
        {
            DefaultSaveToQuickSaveDirectory = DefaultSaveToQuickSaveToggle.IsChecked == true
        });
    }

    private void OnAutoSaveOnCopyChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        PublishPreferences(_currentPreferences with { AutoSaveOnCopy = AutoSaveOnCopyToggle.IsChecked == true });
    }

    private void PublishPreferences(ExportPreferences next)
    {
        _currentPreferences = next.Normalize();
        _bridge.UpdateExportPreferences?.Invoke(_currentPreferences);
    }
}
