using System.Windows;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed partial class RecordingSettingsSectionTests
{
    [Fact]
    public void RecordingSettingsSection_FormatFpsQualityDurationsCursorTemplateAndDirectory_SyncEndToEnd()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            RecordingTestHost host = new(
                new AppSettingsSnapshot
                {
                    ExportPreferences = new ExportPreferences
                    {
                        QuickSaveDirectory = null
                    },
                    RecordingPreferences = new RecordingPreferences
                    {
                        DefaultFormat = RecordingFormat.Mp4,
                        Mp4Fps = 30,
                        Mp4Quality = 78,
                        GifFps = 12,
                        MaxGifDurationSeconds = 30,
                        MaxMp4DurationSeconds = 125, // 自定义 JSON 非整分钟秒数，验证不被舍入丢失
                        CaptureCursor = true,
                        FileNameTemplate = RecordingPreferences.DefaultFileNameTemplate,
                        OutputDirectory = null
                    },
                    DefaultRecordingOutputDirectoryPath = @"C:\Users\Demo\Videos\SnapLoom",
                    IsRecordingSessionActive = true
                },
                probeHandler: () => new RecordingEnvironmentSnapshot(
                    IsProbed: true,
                    IsMp4Available: true,
                    HasHardwareH264Encoder: true,
                    HasSoftwareH264Encoder: true,
                    DiagnosticSummary: "Media Foundation H.264 可用（硬件编码器: 1，软件编码器: 1）。"));

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Capture);
            try
            {
                window.Show();
                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                RecordingSettingsSection section = Assert.IsType<RecordingSettingsSection>(capture.RecordingSection);
                section.SamplePreviewTimestampOverrideForTesting = new DateTimeOffset(2026, 12, 15, 9, 45, 30, TimeSpan.FromHours(8));
                section.ApplySnapshot(host.Snapshot);

                // 1. 初始状态：活跃录制提示、自定义 125 秒精确保留、默认回退 Videos\SnapLoom 展示
                Assert.Equal(Visibility.Visible, section.RecordingActiveBanner.Visibility);
                Assert.True(section.FormatMp4Radio.IsChecked);
                Assert.True(section.Mp4Fps30Radio.IsChecked);
                Assert.Equal("78%", section.Mp4QualityValueText.Text);
                Assert.Equal(125, section.MaxMp4DurationSlider.Value);
                Assert.Equal("2 分 5 秒 (125 秒)", section.MaxMp4DurationValueText.Text);
                Assert.True(section.GifFps12Radio.IsChecked);
                Assert.Equal("30 秒", section.MaxGifDurationValueText.Text);
                Assert.True(section.CaptureCursorToggle.IsChecked);
                Assert.Equal("SnapLoom_Rec_20261215_094530.mp4", section.FileNamePreviewText.Text);
                Assert.Contains("默认回退 Videos\\SnapLoom", section.OutputDirectoryText.Text, StringComparison.Ordinal);
                Assert.Contains(@"C:\Users\Demo\Videos\SnapLoom", section.OutputDirectoryText.Text, StringComparison.Ordinal);
                Assert.False(section.ResetOutputDirectoryButton.IsEnabled);

                // 2. 格式切换 MP4 -> GIF 实时更新样例预览扩展名
                section.FormatGifRadio.IsChecked = true;
                Assert.Equal(RecordingFormat.Gif, host.UpdatedPreferences[^1].DefaultFormat);
                Assert.Equal("SnapLoom_Rec_20261215_094530.gif", section.FileNamePreviewText.Text);
                Assert.Equal(125, host.UpdatedPreferences[^1].MaxMp4DurationSeconds);

                // 3. MP4 帧率 60fps、质量滑块 86%、MP4 最大时长 600 秒
                section.Mp4Fps60Radio.IsChecked = true;
                Assert.Equal(60, host.UpdatedPreferences[^1].Mp4Fps);

                section.Mp4QualitySlider.Value = 86;
                Assert.Equal(86, host.UpdatedPreferences[^1].Mp4Quality);
                Assert.Equal("86%", section.Mp4QualityValueText.Text);

                section.MaxMp4DurationSlider.Value = 600;
                Assert.Equal(600, host.UpdatedPreferences[^1].MaxMp4DurationSeconds);
                Assert.Equal("10 分钟 (600 秒)", section.MaxMp4DurationValueText.Text);

                // 4. GIF 帧率 10 / 15fps 与 GIF 最大保护时长 45 秒
                section.GifFps10Radio.IsChecked = true;
                Assert.Equal(10, host.UpdatedPreferences[^1].GifFps);
                section.GifFps15Radio.IsChecked = true;
                Assert.Equal(15, host.UpdatedPreferences[^1].GifFps);

                section.MaxGifDurationSlider.Value = 45;
                Assert.Equal(45, host.UpdatedPreferences[^1].MaxGifDurationSeconds);
                Assert.Equal("45 秒", section.MaxGifDurationValueText.Text);

                // 5. 光标开关切换
                section.CaptureCursorToggle.IsChecked = false;
                Assert.False(host.UpdatedPreferences[^1].CaptureCursor);

                // 6. 文件名模板修改实时预览 (.gif & .mp4) + 重置默认
                section.FileNameTemplateTextBox.Text = "Demo_{window}_{w}x{h}";
                Assert.Equal("Demo_Visual Studio Code_1920x1080.gif", section.FileNamePreviewText.Text);
                Assert.Equal("Demo_{window}_{w}x{h}", host.UpdatedPreferences[^1].FileNameTemplate);
                Assert.True(section.ResetTemplateButton.IsEnabled);

                section.FormatMp4Radio.IsChecked = true;
                Assert.Equal("Demo_Visual Studio Code_1920x1080.mp4", section.FileNamePreviewText.Text);

                Click(section.ResetTemplateButton);
                Assert.Equal(RecordingPreferences.DefaultFileNameTemplate, section.FileNameTemplateTextBox.Text);
                Assert.Equal("SnapLoom_Rec_20261215_094530.mp4", section.FileNamePreviewText.Text);

                // 7. 录屏输出目录：未自定义但存在快速保存目录 -> 区分展示「默认复用快速保存目录」
                host.Snapshot = host.Snapshot with
                {
                    ExportPreferences = host.Snapshot.ExportPreferences with { QuickSaveDirectory = @"E:\QuickSave" },
                    IsRecordingSessionActive = false
                };
                host.Bridge.NotifyStateChanged();
                Assert.Equal(Visibility.Collapsed, section.RecordingActiveBanner.Visibility);
                Assert.Contains("默认复用快速保存目录", section.OutputDirectoryText.Text, StringComparison.Ordinal);
                Assert.Contains(@"E:\QuickSave", section.OutputDirectoryText.Text, StringComparison.Ordinal);
                Assert.False(section.ResetOutputDirectoryButton.IsEnabled);

                // 8. 选择自定义目录 -> 打开目录 -> 重置默认
                Click(section.BrowseOutputDirectoryButton);
                Assert.Equal(1, host.BrowseDirCalls);
                Assert.Equal(@"D:\Recordings\SnapLoom", host.UpdatedPreferences[^1].OutputDirectory);
                Assert.Equal(@"D:\Recordings\SnapLoom", section.OutputDirectoryText.Text);
                Assert.True(section.ResetOutputDirectoryButton.IsEnabled);

                Click(section.OpenOutputDirectoryButton);
                Assert.Equal(1, host.OpenDirCalls);

                Click(section.ResetOutputDirectoryButton);
                Assert.Null(host.UpdatedPreferences[^1].OutputDirectory);
                Assert.False(section.ResetOutputDirectoryButton.IsEnabled);
                Assert.Contains("默认复用快速保存目录", section.OutputDirectoryText.Text, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }

            Assert.Null(window.CurrentCaptureView);
            Assert.False(host.Bridge.HasStateChangedSubscribers);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Fact]
    public void RecordingSettingsSection_SystemAudioToggleAndAacEnvironmentStatus_SyncBidirectionally()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            RecordingEnvironmentSnapshot[] probes =
            [
                new(
                    IsProbed: true,
                    IsMp4Available: true,
                    HasHardwareH264Encoder: true,
                    HasSoftwareH264Encoder: true,
                    MissingMediaFeaturePack: false,
                    DiagnosticSummary: "Media Foundation H.264 可用（硬件编码器: 1，软件编码器: 1，AAC 编码器: 1）。",
                    IsAacAvailable: true),
                new(
                    IsProbed: true,
                    IsMp4Available: true,
                    HasHardwareH264Encoder: false,
                    HasSoftwareH264Encoder: true,
                    MissingMediaFeaturePack: false,
                    DiagnosticSummary: "Media Foundation H.264 可用（硬件编码器: 0，软件编码器: 1，AAC 编码器: 1）。",
                    IsAacAvailable: true)
            ];
            int probeIdx = 0;

            RecordingTestHost host = new(
                new AppSettingsSnapshot
                {
                    RecordingPreferences = new RecordingPreferences
                    {
                        DefaultFormat = RecordingFormat.Mp4,
                        CaptureSystemAudio = false
                    },
                    DefaultRecordingOutputDirectoryPath = @"C:\Users\Demo\Videos\SnapLoom"
                },
                probeHandler: () => probes[Math.Min(probeIdx++, probes.Length - 1)]);

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Capture);
            try
            {
                window.Show();
                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                RecordingSettingsSection section = Assert.IsType<RecordingSettingsSection>(capture.RecordingSection);
                PumpUntilTaskCompletes(section.ActiveEnvironmentProbeTaskForTesting);

                // 1. 硬件 H.264 + AAC 徽章状态与提示文案
                Assert.Equal("H.264 硬件加速 + AAC 系统内录就绪", section.EnvironmentStatusBadgeText.Text);
                Assert.Contains("WASAPI", section.CaptureSystemAudioHintText.Text, StringComparison.Ordinal);
                Assert.False(section.CaptureSystemAudioToggle.IsChecked);

                // 2. 开启系统内录开关 -> 回写偏好为 true
                section.CaptureSystemAudioToggle.IsChecked = true;
                Assert.True(host.UpdatedPreferences[^1].CaptureSystemAudio);

                // 3. 外部控制条更改偏好回 false -> 设置页实时双向同步
                host.Snapshot = host.Snapshot with
                {
                    RecordingPreferences = host.Snapshot.RecordingPreferences with { CaptureSystemAudio = false }
                };
                host.Bridge.NotifyStateChanged();
                Assert.False(section.CaptureSystemAudioToggle.IsChecked);

                // 4. 重探切换到软件 H.264 + AAC
                Click(section.ReprobeEnvironmentButton);
                PumpUntilTaskCompletes(section.ActiveEnvironmentProbeTaskForTesting);
                Assert.Equal("H.264 软件编码 + AAC 系统内录可用", section.EnvironmentStatusBadgeText.Text);
            }
            finally
            {
                window.Close();
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }
}
