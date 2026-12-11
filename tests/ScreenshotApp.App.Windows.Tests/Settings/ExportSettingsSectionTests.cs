using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class ExportSettingsSectionTests
{
    [Fact]
    public void CaptureAndExportTab_FormatQualityTemplateDirectoryAutoSaveAndCleanup_SyncEndToEnd()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            AppSettingsSnapshot snapshot = new()
            {
                ExportPreferences = new ExportPreferences
                {
                    DefaultFormat = ExportImageFormat.Png,
                    LossyQuality = 90,
                    FileNameTemplate = ExportPreferences.DefaultFileNameTemplate,
                    QuickSaveDirectory = null,
                    AutoSaveOnCopy = false
                },
                DefaultQuickSaveDirectoryPath = @"C:\Users\Demo\Pictures\SnapLoom"
            };

            List<ExportPreferences> updatedPrefs = [];
            int browseCount = 0;
            int openDirCount = 0;

            SettingsWindowBridge? bridge = null;
            bridge = new SettingsWindowBridge
            {
                GetSnapshot = () => snapshot,
                TryApplyCaptureHotkey = static _ => (true, "已生效"),
                SetIdleDestroyTimeout = static _ => { },
                DestroyWarmWindowsNow = static () => { },
                SetStartupEnabled = static _ => (true, null),
                TogglePrivilegeMode = static () => { },
                OpenConfigDirectory = static () => { },
                UpdateQueuePreferences = static _ => { },
                ShowQueueDock = static () => { },
                ClearQueue = static () => { },
                UpdateScrollingPreferences = static _ => { },
                UpdatePinPreferences = static _ => { },
                SavePinWorkspace = static () => { },
                RestorePinWorkspace = static () => { },
                ClearPinWorkspace = static () => { },
                DockAllPins = static () => { },
                UndockAllPins = static () => { },
                DisableAllPinClickThrough = static () => { },
                UpdatePrivacyPreferences = static _ => { },
                UpdateExportPreferences = prefs =>
                {
                    updatedPrefs.Add(prefs);
                    snapshot = snapshot with { ExportPreferences = prefs };
                    bridge!.NotifyStateChanged();
                },
                BrowseQuickSaveDirectory = () =>
                {
                    browseCount++;
                    return @"D:\Exports\SnapLoom";
                },
                OpenQuickSaveDirectory = () => openDirCount++
            };

            SettingsWindow window = new(bridge, SettingsNavigationSection.Capture);
            try
            {
                window.Show();

                // 1. 严格维持 7 页签，第 2 页签已升级为「采拍与导出」，默认版本徽章为 v1.9.0
                Assert.Equal(7, window.NavigationStack.Children.Count);
                Assert.Equal("采拍与导出", window.PageTitleText.Text);
                Assert.Equal("v1.9.0", window.VersionBadgeText.Text);

                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                ExportSettingsSection export = Assert.IsType<ExportSettingsSection>(capture.ExportSection);
                export.SamplePreviewTimestampOverrideForTesting = new DateTimeOffset(2026, 12, 11, 14, 30, 25, TimeSpan.FromHours(8));
                export.ApplySnapshot(snapshot);

                // 2. PNG 默认态：质量滑块置灰，模板预览正确，快速保存目录展示回退路径
                Assert.True(export.FormatPngRadio.IsChecked);
                Assert.False(export.QualitySlider.IsEnabled);
                Assert.Equal("无损", export.QualityValueText.Text);
                Assert.Equal("SnapLoom_20261211_143025.png", export.FileNamePreviewText.Text);
                Assert.Contains(@"C:\Users\Demo\Pictures\SnapLoom", export.QuickSaveDirectoryText.Text, StringComparison.Ordinal);
                Assert.False(export.ResetQuickSaveDirectoryButton.IsEnabled);
                Assert.False(export.AutoSaveOnCopyToggle.IsChecked);

                // 3. 切为 WebP + 拉高至 100% -> 启用质量滑块并显示编码上限 95% 说明
                export.FormatWebpRadio.IsChecked = true;
                Assert.Equal(ExportImageFormat.Webp, updatedPrefs[^1].DefaultFormat);
                Assert.True(export.QualitySlider.IsEnabled);
                Assert.Contains("95%", export.QualityHintText.Text, StringComparison.Ordinal);
                Assert.EndsWith(".webp", export.FileNamePreviewText.Text, StringComparison.Ordinal);

                export.QualitySlider.Value = 100;
                Assert.Equal(100, updatedPrefs[^1].LossyQuality);
                Assert.Contains("95%", export.QualityValueText.Text, StringComparison.Ordinal);

                // 4. 切为 JPEG + 调整质量为 82%
                export.FormatJpegRadio.IsChecked = true;
                export.QualitySlider.Value = 82;
                Assert.Equal(ExportImageFormat.Jpeg, updatedPrefs[^1].DefaultFormat);
                Assert.Equal(82, updatedPrefs[^1].LossyQuality);
                Assert.Equal("82%", export.QualityValueText.Text);
                Assert.EndsWith(".jpg", export.FileNamePreviewText.Text, StringComparison.Ordinal);

                // 5. 修改文件名模板 -> 样例实时预览同步 + 「重置默认」恢复
                export.FileNameTemplateTextBox.Text = "Cap_{window}_{w}x{h}";
                Assert.Equal("Cap_Visual Studio Code_1920x1080.jpg", export.FileNamePreviewText.Text);
                Assert.Equal("Cap_{window}_{w}x{h}", updatedPrefs[^1].FileNameTemplate);
                Assert.True(export.ResetTemplateButton.IsEnabled);

                Click(export.ResetTemplateButton);
                Assert.Equal(ExportPreferences.DefaultFileNameTemplate, export.FileNameTemplateTextBox.Text);
                Assert.Equal("SnapLoom_20261211_143025.jpg", export.FileNamePreviewText.Text);

                // 6. 选择快速保存目录 -> 打开目录 -> 重置默认
                Click(export.BrowseQuickSaveDirectoryButton);
                Assert.Equal(1, browseCount);
                Assert.Equal(@"D:\Exports\SnapLoom", updatedPrefs[^1].QuickSaveDirectory);
                Assert.Equal(@"D:\Exports\SnapLoom", export.QuickSaveDirectoryText.Text);
                Assert.True(export.ResetQuickSaveDirectoryButton.IsEnabled);

                Click(export.OpenQuickSaveDirectoryButton);
                Assert.Equal(1, openDirCount);

                Click(export.ResetQuickSaveDirectoryButton);
                Assert.Null(updatedPrefs[^1].QuickSaveDirectory);
                Assert.False(export.ResetQuickSaveDirectoryButton.IsEnabled);

                // 7. 开启「复制时自动静默保存」
                export.AutoSaveOnCopyToggle.IsChecked = true;
                Assert.True(updatedPrefs[^1].AutoSaveOnCopy);
            }
            finally
            {
                window.Close();
            }

            // 8. 关窗零残留
            Assert.False(bridge.HasStateChangedSubscribers);
            Assert.Null(window.CurrentCaptureView);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }
}
