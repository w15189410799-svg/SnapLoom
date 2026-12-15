using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Recording;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class RecordingSettingsSection : UserControl
{
    private static readonly SolidColorBrush HardwareBadgeBorderBrush = CreateFrozenBrush(0x55, 0x22, 0xC5, 0x5E);
    private static readonly SolidColorBrush SoftwareBadgeBorderBrush = CreateFrozenBrush(0x4D, 0x00, 0xA8, 0xFF);
    private static readonly SolidColorBrush WarningBadgeBorderBrush = CreateFrozenBrush(0x66, 0xF5, 0x9E, 0x0B);

    private readonly SettingsWindowBridge _bridge;
    private AppSettingsSnapshot? _lastSnapshot;
    private RecordingPreferences _currentPreferences = new();
    private RecordingEnvironmentSnapshot? _cachedEnvironment;
    private bool _isBinding;

    public RecordingSettingsSection(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
    }

    internal DateTimeOffset? SamplePreviewTimestampOverrideForTesting { get; set; }

    internal RecordingEnvironmentSnapshot? CachedEnvironment => _cachedEnvironment;

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _lastSnapshot = snapshot;
        _currentPreferences = (snapshot.RecordingPreferences ?? new RecordingPreferences()).Normalize();

        if (snapshot.RecordingEnvironment.IsProbed)
        {
            _cachedEnvironment = snapshot.RecordingEnvironment;
        }
        else if (_cachedEnvironment is null && _bridge.ProbeRecordingEnvironment is not null)
        {
            _cachedEnvironment = RunEnvironmentProbeSafe();
        }

        bool canEdit = _bridge.UpdateRecordingPreferences is not null;

        _isBinding = true;
        try
        {
            RecordingActiveBanner.Visibility = snapshot.IsRecordingSessionActive
                ? Visibility.Visible
                : Visibility.Collapsed;

            ApplyEnvironmentPresentation(_cachedEnvironment);

            FormatMp4Radio.IsChecked = _currentPreferences.DefaultFormat == RecordingFormat.Mp4;
            FormatGifRadio.IsChecked = _currentPreferences.DefaultFormat == RecordingFormat.Gif;
            FormatMp4Radio.IsEnabled = canEdit;
            FormatGifRadio.IsEnabled = canEdit;

            Mp4Fps30Radio.IsChecked = _currentPreferences.Mp4Fps == RecordingPreferences.DefaultMp4Fps;
            Mp4Fps60Radio.IsChecked = _currentPreferences.Mp4Fps == RecordingPreferences.HighMp4Fps;
            Mp4Fps30Radio.IsEnabled = canEdit;
            Mp4Fps60Radio.IsEnabled = canEdit;

            Mp4QualitySlider.Value = _currentPreferences.Mp4Quality;
            Mp4QualitySlider.IsEnabled = canEdit;
            Mp4QualityValueText.Text = string.Create(CultureInfo.InvariantCulture, $"{_currentPreferences.Mp4Quality}%");

            MaxMp4DurationSlider.Value = _currentPreferences.MaxMp4DurationSeconds;
            MaxMp4DurationSlider.IsEnabled = canEdit;
            MaxMp4DurationValueText.Text = FormatDurationDisplay(_currentPreferences.MaxMp4DurationSeconds);

            GifFps10Radio.IsChecked = _currentPreferences.GifFps == RecordingPreferences.LowGifFps;
            GifFps12Radio.IsChecked = _currentPreferences.GifFps == RecordingPreferences.DefaultGifFps;
            GifFps15Radio.IsChecked = _currentPreferences.GifFps == RecordingPreferences.HighGifFps;
            GifFps10Radio.IsEnabled = canEdit;
            GifFps12Radio.IsEnabled = canEdit;
            GifFps15Radio.IsEnabled = canEdit;

            MaxGifDurationSlider.Value = _currentPreferences.MaxGifDurationSeconds;
            MaxGifDurationSlider.IsEnabled = canEdit;
            MaxGifDurationValueText.Text = FormatDurationDisplay(_currentPreferences.MaxGifDurationSeconds);

            CaptureCursorToggle.IsChecked = _currentPreferences.CaptureCursor;
            CaptureCursorToggle.IsEnabled = canEdit;

            FileNameTemplateTextBox.IsEnabled = canEdit;
            ResetTemplateButton.IsEnabled = canEdit &&
                !string.Equals(
                    _currentPreferences.FileNameTemplate,
                    RecordingPreferences.DefaultFileNameTemplate,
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

            ApplyOutputDirectoryPresentation(_currentPreferences, snapshot, canEdit);
        }
        finally
        {
            _isBinding = false;
        }
    }

    public void Cleanup()
    {
        SamplePreviewTimestampOverrideForTesting = null;
        _cachedEnvironment = null;
        _lastSnapshot = null;
    }

    private RecordingEnvironmentSnapshot RunEnvironmentProbeSafe()
    {
        try
        {
            RecordingEnvironmentSnapshot? probed = _bridge.ProbeRecordingEnvironment?.Invoke();
            return probed is null
                ? new RecordingEnvironmentSnapshot(IsProbed: true, DiagnosticSummary: "未能获取本机编码环境检测结果。")
                : probed with { IsProbed = true };
        }
        catch (Exception ex)
        {
            return new RecordingEnvironmentSnapshot(
                IsProbed: true,
                IsMp4Available: false,
                HasHardwareH264Encoder: false,
                HasSoftwareH264Encoder: false,
                MissingMediaFeaturePack: false,
                DiagnosticSummary: $"本机 H.264 编码环境检测异常：{ex.Message}");
        }
    }

    private void ApplyEnvironmentPresentation(RecordingEnvironmentSnapshot? env)
    {
        ReprobeEnvironmentButton.IsEnabled = _bridge.ProbeRecordingEnvironment is not null;

        if (env is null || !env.IsProbed)
        {
            EnvironmentStatusBadge.Background = (Brush)FindResource("SettingsCardBgBrush");
            EnvironmentStatusBadge.BorderBrush = (Brush)FindResource("SettingsCardBorderBrush");
            EnvironmentStatusBadgeText.Foreground = (Brush)FindResource("SettingsTextSecondaryBrush");
            EnvironmentStatusBadgeText.Text = "尚未检测";
            EnvironmentSummaryText.Text = "仅在进入本页签或点击「重新检测」时按需探测本机 Media Foundation 编码器，静默常驻零开销。";
            return;
        }

        if (env.HasHardwareH264Encoder)
        {
            EnvironmentStatusBadge.Background = (Brush)FindResource("SettingsSuccessBgBrush");
            EnvironmentStatusBadge.BorderBrush = HardwareBadgeBorderBrush;
            EnvironmentStatusBadgeText.Foreground = (Brush)FindResource("SettingsSuccessBrush");
            EnvironmentStatusBadgeText.Text = "H.264 硬件加速就绪";
            EnvironmentSummaryText.Text = string.IsNullOrWhiteSpace(env.DiagnosticSummary)
                ? "已检测到 Media Foundation H.264 硬件编码器，支持高质量 MP4 流畅录制。"
                : env.DiagnosticSummary;
            return;
        }

        if (env.IsMp4Available)
        {
            EnvironmentStatusBadge.Background = (Brush)FindResource("SettingsAccentSoftBrush");
            EnvironmentStatusBadge.BorderBrush = SoftwareBadgeBorderBrush;
            EnvironmentStatusBadgeText.Foreground = (Brush)FindResource("SettingsAccentBrush");
            EnvironmentStatusBadgeText.Text = "H.264 软件编码可用";
            EnvironmentSummaryText.Text = string.IsNullOrWhiteSpace(env.DiagnosticSummary)
                ? "未检测到硬件 H.264 编码器，将自动使用系统软件编码器录制 MP4。"
                : env.DiagnosticSummary;
            return;
        }

        EnvironmentStatusBadge.Background = (Brush)FindResource("SettingsWarningBgBrush");
        EnvironmentStatusBadge.BorderBrush = WarningBadgeBorderBrush;
        EnvironmentStatusBadgeText.Foreground = (Brush)FindResource("SettingsWarningBrush");
        EnvironmentStatusBadgeText.Text = "MP4 不可用（可录 GIF）";

        if (env.MissingMediaFeaturePack)
        {
            string rawSummary = env.DiagnosticSummary?.Trim() ?? string.Empty;
            EnvironmentSummaryText.Text = rawSummary.Contains("Media Feature Pack", StringComparison.OrdinalIgnoreCase)
                ? rawSummary
                : string.IsNullOrEmpty(rawSummary)
                    ? "当前系统可能缺少 Windows Media Feature Pack（Windows N/KN），请在系统可选功能中安装后重试，或直接改用纯托管 GIF 录制。"
                    : $"当前系统可能缺少 Windows Media Feature Pack（Windows N/KN），请安装后重试或改录 GIF。（{rawSummary}）";
        }
        else
        {
            EnvironmentSummaryText.Text = string.IsNullOrWhiteSpace(env.DiagnosticSummary)
                ? "未检测到可用的系统 H.264 编码器，仍可正常使用纯托管高质量 GIF 录制。"
                : env.DiagnosticSummary;
        }
    }

    private void UpdateTemplatePreview(string? templateText, RecordingFormat format)
    {
        string preview = RecordingFileNaming.FormatSamplePreview(
            templateText,
            format,
            SamplePreviewTimestampOverrideForTesting);
        FileNamePreviewText.Text = preview;
        FileNamePreviewText.ToolTip = preview;
    }

    private void ApplyOutputDirectoryPresentation(
        RecordingPreferences prefs,
        AppSettingsSnapshot snapshot,
        bool canEdit)
    {
        bool hasCustomDir = !string.IsNullOrWhiteSpace(prefs.OutputDirectory);
        if (hasCustomDir)
        {
            OutputDirectoryText.Text = prefs.OutputDirectory;
            OutputDirectoryText.ToolTip = prefs.OutputDirectory;
            OutputDirectoryText.Foreground = (Brush)FindResource("SettingsTextPrimaryBrush");
        }
        else
        {
            string? quickSaveDir = ExportPreferences.NormalizeQuickSaveDirectory(snapshot.ExportPreferences?.QuickSaveDirectory);
            bool reusesQuickSaveDir = !string.IsNullOrEmpty(quickSaveDir);
            string fallbackDir = reusesQuickSaveDir
                ? quickSaveDir!
                : (!string.IsNullOrWhiteSpace(snapshot.DefaultRecordingOutputDirectoryPath)
                    ? snapshot.DefaultRecordingOutputDirectoryPath
                    : (prefs with { OutputDirectory = null }).ResolveEffectiveOutputDirectory(snapshot.ExportPreferences));

            OutputDirectoryText.Text = reusesQuickSaveDir
                ? $"默认复用快速保存目录：{fallbackDir}"
                : $"默认回退 Videos\\SnapLoom：{fallbackDir}";
            OutputDirectoryText.ToolTip = fallbackDir;
            OutputDirectoryText.Foreground = (Brush)FindResource("SettingsTextSecondaryBrush");
        }

        BrowseOutputDirectoryButton.IsEnabled = canEdit && _bridge.BrowseRecordingOutputDirectory is not null;
        ResetOutputDirectoryButton.IsEnabled = canEdit && hasCustomDir;
        OpenOutputDirectoryButton.IsEnabled = _bridge.OpenRecordingOutputDirectory is not null;
    }

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        SolidColorBrush brush = new(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
