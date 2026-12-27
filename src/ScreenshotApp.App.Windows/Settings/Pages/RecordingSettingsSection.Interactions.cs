using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class RecordingSettingsSection
{
    internal static string FormatDurationDisplay(int seconds)
    {
        int clamped = Math.Max(0, seconds);
        if (clamped < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{clamped} 秒");
        }

        int minutes = clamped / 60;
        int remainSeconds = clamped % 60;
        return remainSeconds == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes} 分钟 ({clamped} 秒)")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes} 分 {remainSeconds} 秒 ({clamped} 秒)");
    }

    private void OnReprobeEnvironmentClick(object sender, RoutedEventArgs e)
    {
        if (!CanProbeEnvironment || _isProbingEnvironment)
        {
            return;
        }

        StartEnvironmentProbeAsync(forceRefresh: true);
    }

    private void OnFormatChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        RecordingFormat nextFormat = FormatGifRadio.IsChecked == true
            ? RecordingFormat.Gif
            : RecordingFormat.Mp4;

        UpdateTemplatePreview(FileNameTemplateTextBox.Text, nextFormat);
        PublishPreferences(_currentPreferences with { DefaultFormat = nextFormat });
    }

    private void OnMp4FpsChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        int fps = Mp4Fps60Radio.IsChecked == true
            ? RecordingPreferences.HighMp4Fps
            : RecordingPreferences.DefaultMp4Fps;
        if (fps != _currentPreferences.Mp4Fps)
        {
            PublishPreferences(_currentPreferences with { Mp4Fps = fps });
        }
    }

    private void OnMp4QualitySliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isBinding || (!IsLoaded && _lastSnapshot is null))
        {
            return;
        }

        int quality = Math.Clamp(
            (int)Math.Round(e.NewValue, MidpointRounding.AwayFromZero),
            RecordingPreferences.MinMp4Quality,
            RecordingPreferences.MaxMp4Quality);
        Mp4QualityValueText.Text = string.Create(CultureInfo.InvariantCulture, $"{quality}%");

        if (quality != _currentPreferences.Mp4Quality)
        {
            PublishPreferences(_currentPreferences with { Mp4Quality = quality });
        }
    }

    private void OnMaxMp4DurationSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isBinding || (!IsLoaded && _lastSnapshot is null))
        {
            return;
        }

        int seconds = Math.Clamp(
            (int)Math.Round(e.NewValue, MidpointRounding.AwayFromZero),
            RecordingPreferences.MinMaxMp4DurationSeconds,
            RecordingPreferences.MaxMaxMp4DurationSeconds);
        MaxMp4DurationValueText.Text = FormatDurationDisplay(seconds);

        if (seconds != _currentPreferences.MaxMp4DurationSeconds)
        {
            PublishPreferences(_currentPreferences with { MaxMp4DurationSeconds = seconds });
        }
    }

    private void OnGifFpsChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        int fps = GifFps10Radio.IsChecked == true
            ? RecordingPreferences.LowGifFps
            : GifFps15Radio.IsChecked == true
                ? RecordingPreferences.HighGifFps
                : RecordingPreferences.DefaultGifFps;
        if (fps != _currentPreferences.GifFps)
        {
            PublishPreferences(_currentPreferences with { GifFps = fps });
        }
    }

    private void OnMaxGifDurationSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isBinding || (!IsLoaded && _lastSnapshot is null))
        {
            return;
        }

        int seconds = Math.Clamp(
            (int)Math.Round(e.NewValue, MidpointRounding.AwayFromZero),
            RecordingPreferences.MinMaxGifDurationSeconds,
            RecordingPreferences.MaxMaxGifDurationSeconds);
        MaxGifDurationValueText.Text = FormatDurationDisplay(seconds);

        if (seconds != _currentPreferences.MaxGifDurationSeconds)
        {
            PublishPreferences(_currentPreferences with { MaxGifDurationSeconds = seconds });
        }
    }

    private void OnCaptureCursorChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        bool captureCursor = CaptureCursorToggle.IsChecked == true;
        if (captureCursor != _currentPreferences.CaptureCursor)
        {
            PublishPreferences(_currentPreferences with { CaptureCursor = captureCursor });
        }
    }

    private void OnCaptureSystemAudioChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        bool captureSystemAudio = CaptureSystemAudioToggle.IsChecked == true;
        if (captureSystemAudio != _currentPreferences.CaptureSystemAudio)
        {
            PublishPreferences(_currentPreferences with { CaptureSystemAudio = captureSystemAudio });
        }
    }

    private void OnAudioOnlyFormatChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        RecordingFormat nextFormat = AudioFormatWavRadio.IsChecked == true
            ? RecordingFormat.Wav
            : RecordingFormat.M4a;
        if (nextFormat != _currentPreferences.DefaultAudioOnlyFormat)
        {
            PublishPreferences(_currentPreferences with { DefaultAudioOnlyFormat = nextFormat });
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
            ResetTemplateButton.IsEnabled = _bridge.UpdateRecordingPreferences is not null;
            return;
        }

        string normalized = RecordingPreferences.NormalizeFileNameTemplate(raw);
        ResetTemplateButton.IsEnabled = _bridge.UpdateRecordingPreferences is not null &&
            !string.Equals(normalized, RecordingPreferences.DefaultFileNameTemplate, StringComparison.Ordinal);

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

        string normalized = RecordingPreferences.NormalizeFileNameTemplate(FileNameTemplateTextBox.Text);
        _isBinding = true;
        try
        {
            FileNameTemplateTextBox.Text = normalized;
            UpdateTemplatePreview(normalized, _currentPreferences.DefaultFormat);
            ResetTemplateButton.IsEnabled = _bridge.UpdateRecordingPreferences is not null &&
                !string.Equals(normalized, RecordingPreferences.DefaultFileNameTemplate, StringComparison.Ordinal);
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
            FileNameTemplateTextBox.Text = RecordingPreferences.DefaultFileNameTemplate;
            UpdateTemplatePreview(RecordingPreferences.DefaultFileNameTemplate, _currentPreferences.DefaultFormat);
            ResetTemplateButton.IsEnabled = false;
        }
        finally
        {
            _isBinding = false;
        }

        PublishPreferences(_currentPreferences with { FileNameTemplate = RecordingPreferences.DefaultFileNameTemplate });
    }

    private void OnBrowseOutputDirectoryClick(object sender, RoutedEventArgs e)
    {
        string? selected = _bridge.BrowseRecordingOutputDirectory?.Invoke();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        PublishPreferences(_currentPreferences with { OutputDirectory = selected.Trim() });
    }

    private void OnResetOutputDirectoryClick(object sender, RoutedEventArgs e)
    {
        PublishPreferences(_currentPreferences with { OutputDirectory = null });
    }

    private void OnOpenOutputDirectoryClick(object sender, RoutedEventArgs e)
    {
        _bridge.OpenRecordingOutputDirectory?.Invoke();
    }

    private void PublishPreferences(RecordingPreferences next)
    {
        _currentPreferences = next.Normalize();
        _bridge.UpdateRecordingPreferences?.Invoke(_currentPreferences);
    }
}
