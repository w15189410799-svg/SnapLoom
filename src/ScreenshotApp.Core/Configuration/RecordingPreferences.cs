using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Recording;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 动态截屏（MP4 / GIF）持久化偏好设置（纯 net8.0，与旧版 config.json 100% 向后兼容）。
/// </summary>
public sealed record RecordingPreferences
{
    public const RecordingFormat DefaultFormatValue = RecordingFormat.Mp4;
    public const int DefaultMp4Fps = 30;
    public const int HighMp4Fps = 60;
    public const int DefaultMp4Quality = 78;
    public const int MinMp4Quality = 55;
    public const int MaxMp4Quality = 95;
    public const int DefaultGifFps = 12;
    public const int LowGifFps = 10;
    public const int HighGifFps = 15;
    public const int DefaultMaxGifDurationSeconds = 30;
    public const int MinMaxGifDurationSeconds = 5;
    public const int MaxMaxGifDurationSeconds = 60;
    public const int DefaultMaxMp4DurationSeconds = 300;
    public const int MinMaxMp4DurationSeconds = 30;
    public const int MaxMaxMp4DurationSeconds = 1800;
    public const bool DefaultCaptureCursor = true;
    public const bool DefaultCaptureSystemAudio = false;
    public const RecordingFormat DefaultAudioOnlyFormatValue = RecordingFormat.M4a;
    public const int DefaultMaxAudioDurationSeconds = 1800;
    public const int MinMaxAudioDurationSeconds = 60;
    public const int MaxMaxAudioDurationSeconds = 7200;
    public const string DefaultFileNameTemplate = "SnapLoom_Rec_{yyyyMMdd}_{HHmmss}";

    public RecordingFormat DefaultFormat { get; init; } = DefaultFormatValue;

    public int Mp4Fps { get; init; } = DefaultMp4Fps;

    public int Mp4Quality { get; init; } = DefaultMp4Quality;

    public int GifFps { get; init; } = DefaultGifFps;

    public int MaxGifDurationSeconds { get; init; } = DefaultMaxGifDurationSeconds;

    public int MaxMp4DurationSeconds { get; init; } = DefaultMaxMp4DurationSeconds;

    public bool CaptureCursor { get; init; } = DefaultCaptureCursor;

    public bool CaptureSystemAudio { get; init; } = DefaultCaptureSystemAudio;

    public RecordingFormat DefaultAudioOnlyFormat { get; init; } = DefaultAudioOnlyFormatValue;

    public int MaxAudioDurationSeconds { get; init; } = DefaultMaxAudioDurationSeconds;

    /// <summary>
    /// 可选全局独立系统内录启停热键；默认 null 表示未绑定（零系统抢键风险）。
    /// </summary>
    public HotkeyConfig? AudioRecordingHotkey { get; init; }

    public string FileNameTemplate { get; init; } = DefaultFileNameTemplate;

    public string? OutputDirectory { get; init; }

    public RecordingPreferences Normalize()
    {
        return new RecordingPreferences
        {
            // 防污染守卫：区域视频录屏默认格式严格限定仅允许 Mp4 / Gif，若 JSON 误写 M4a/Wav 则安全回退 Mp4。
            DefaultFormat = DefaultFormat is RecordingFormat.Mp4 or RecordingFormat.Gif
                ? DefaultFormat
                : DefaultFormatValue,
            Mp4Fps = NormalizeMp4Fps(Mp4Fps),
            Mp4Quality = Math.Clamp(Mp4Quality, MinMp4Quality, MaxMp4Quality),
            GifFps = NormalizeGifFps(GifFps),
            MaxGifDurationSeconds = Math.Clamp(MaxGifDurationSeconds, MinMaxGifDurationSeconds, MaxMaxGifDurationSeconds),
            MaxMp4DurationSeconds = Math.Clamp(MaxMp4DurationSeconds, MinMaxMp4DurationSeconds, MaxMaxMp4DurationSeconds),
            CaptureCursor = CaptureCursor,
            CaptureSystemAudio = CaptureSystemAudio,
            DefaultAudioOnlyFormat = DefaultAudioOnlyFormat is RecordingFormat.M4a or RecordingFormat.Wav
                ? DefaultAudioOnlyFormat
                : DefaultAudioOnlyFormatValue,
            MaxAudioDurationSeconds = Math.Clamp(MaxAudioDurationSeconds, MinMaxAudioDurationSeconds, MaxMaxAudioDurationSeconds),
            AudioRecordingHotkey = NormalizeOptionalAudioRecordingHotkey(AudioRecordingHotkey),
            FileNameTemplate = NormalizeFileNameTemplate(FileNameTemplate),
            OutputDirectory = ExportPreferences.NormalizeQuickSaveDirectory(OutputDirectory)
        };
    }

    private static HotkeyConfig? NormalizeOptionalAudioRecordingHotkey(HotkeyConfig? raw)
    {
        if (raw is null)
        {
            return null;
        }

        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            raw.Modifiers,
            raw.VirtualKey,
            currentCaptureHotkey: null,
            currentHistoryHotkey: null);
        if (!validation.IsValid || validation.Binding is not { } validBinding)
        {
            return null;
        }

        return HotkeyConfig.FromHotkeyBinding(validBinding);
    }

    public static int NormalizeMp4Fps(int fps)
    {
        if (fps <= 0)
        {
            return DefaultMp4Fps;
        }

        return fps >= 45 ? HighMp4Fps : DefaultMp4Fps;
    }

    public static int NormalizeGifFps(int fps)
    {
        if (fps <= 0)
        {
            return DefaultGifFps;
        }

        if (fps <= 11)
        {
            return LowGifFps;
        }

        return fps >= 14 ? HighGifFps : DefaultGifFps;
    }

    public static string NormalizeFileNameTemplate(string? rawTemplate)
    {
        return ExportPreferences.NormalizeFileNameTemplate(rawTemplate, DefaultFileNameTemplate);
    }

    public string ResolveEffectiveOutputDirectory(
        ExportPreferences? exportPreferences = null,
        string? fallbackVideosDirectory = null)
    {
        string? explicitDir = ExportPreferences.NormalizeQuickSaveDirectory(OutputDirectory);
        if (!string.IsNullOrEmpty(explicitDir))
        {
            return explicitDir;
        }

        string? sharedExportDir = ExportPreferences.NormalizeQuickSaveDirectory(exportPreferences?.QuickSaveDirectory);
        if (!string.IsNullOrEmpty(sharedExportDir))
        {
            return sharedExportDir;
        }

        string? normalizedVideosBase = ExportPreferences.NormalizeQuickSaveDirectory(fallbackVideosDirectory);
        if (!string.IsNullOrEmpty(normalizedVideosBase))
        {
            return Path.Combine(normalizedVideosBase, "SnapLoom");
        }

        string videosRoot = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (!string.IsNullOrWhiteSpace(videosRoot))
        {
            return Path.Combine(videosRoot, "SnapLoom");
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            return Path.Combine(userProfile, "Videos", "SnapLoom");
        }

        return Path.Combine(Path.GetTempPath(), "SnapLoom");
    }
}
