using System.IO;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Primitives;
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

                // 1. 严格维持 7 页签，第 2 页签已升级为「采拍与导出」，默认版本徽章为 v2.0.0
                Assert.Equal(7, window.NavigationStack.Children.OfType<RadioButton>().Count());
                Assert.Equal("采拍与导出", window.PageTitleText.Text);
                Assert.Equal("v2.0.0", window.VersionBadgeText.Text);

                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                ExportSettingsSection export = Assert.IsType<ExportSettingsSection>(capture.ExportSection);
                export.SamplePreviewTimestampOverrideForTesting = new DateTimeOffset(2026, 12, 11, 14, 30, 25, TimeSpan.FromHours(8));
                export.ApplySnapshot(snapshot);

                // 2. PNG 默认态：质量滑块容器直接 Collapsed 隐藏，模板预览正确，快速保存目录展示回退路径
                Assert.True(export.FormatPngRadio.IsChecked);
                Assert.Equal(Visibility.Collapsed, export.QualitySliderContainer.Visibility);
                Assert.False(export.QualitySlider.IsEnabled);
                Assert.Equal("SnapLoom_20261211_143025.png", export.FileNamePreviewText.Text);
                Assert.Contains(@"C:\Users\Demo\Pictures\SnapLoom", export.QuickSaveDirectoryText.Text, StringComparison.Ordinal);
                Assert.False(export.ResetQuickSaveDirectoryButton.IsEnabled);
                Assert.False(export.AutoSaveOnCopyToggle.IsChecked);

                // 3. 切为 JPEG（上限 100%）并设置 82%
                export.FormatJpegRadio.IsChecked = true;
                Assert.Equal(ExportImageFormat.Jpeg, updatedPrefs[^1].DefaultFormat);
                Assert.Equal(Visibility.Visible, export.QualitySliderContainer.Visibility);
                Assert.True(export.QualitySlider.IsEnabled);
                Assert.Equal(100.0, export.QualitySlider.Maximum);
                Assert.Equal(90.0, export.QualitySlider.Value);

                export.QualitySlider.Value = 82;
                Assert.Equal(82, updatedPrefs[^1].JpegQuality);
                Assert.Equal(82, updatedPrefs[^1].GetEffectiveJpegQuality());
                Assert.Equal("82%", export.QualityValueText.Text);
                Assert.EndsWith(".jpg", export.FileNamePreviewText.Text, StringComparison.Ordinal);

                // 4. 切为 WebP（上限直接为 95%）并设置 74% -> 与 JPEG 相互独立
                export.FormatWebpRadio.IsChecked = true;
                Assert.Equal(ExportImageFormat.Webp, updatedPrefs[^1].DefaultFormat);
                Assert.Equal(Visibility.Visible, export.QualitySliderContainer.Visibility);
                Assert.Equal(95.0, export.QualitySlider.Maximum);
                Assert.Equal(90.0, export.QualitySlider.Value);
                Assert.EndsWith(".webp", export.FileNamePreviewText.Text, StringComparison.Ordinal);

                export.QualitySlider.Value = 74;
                Assert.Equal(74, updatedPrefs[^1].WebpQuality);
                Assert.Equal(82, updatedPrefs[^1].JpegQuality);
                Assert.Equal("74%", export.QualityValueText.Text);

                // 5. 切回 JPEG 恢复 82%，切回 WebP 恢复 74%，再切回 PNG 隐藏滑块，再回到 JPEG 验证模板
                export.FormatJpegRadio.IsChecked = true;
                Assert.Equal(100.0, export.QualitySlider.Maximum);
                Assert.Equal(82.0, export.QualitySlider.Value);
                Assert.Equal("82%", export.QualityValueText.Text);

                export.FormatWebpRadio.IsChecked = true;
                Assert.Equal(95.0, export.QualitySlider.Maximum);
                Assert.Equal(74.0, export.QualitySlider.Value);
                Assert.Equal("74%", export.QualityValueText.Text);

                export.FormatPngRadio.IsChecked = true;
                Assert.Equal(Visibility.Collapsed, export.QualitySliderContainer.Visibility);

                export.FormatJpegRadio.IsChecked = true;
                Assert.Equal(82.0, export.QualitySlider.Value);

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

    [Fact]
    public void QuickSaveImageCore_UsesIndependentJpegAndWebpQualities()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_IndQuality_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            const int w = 96;
            const int h = 64;
            byte[] pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 4;
                    pixels[idx] = (byte)((x * 13 + y * 7) % 256);
                    pixels[idx + 1] = (byte)((x * 5 + y * 19) % 256);
                    pixels[idx + 2] = (byte)((x * 23 + y * 3) % 256);
                    pixels[idx + 3] = 255;
                }
            }

            CapturedImage image = new(new PixelRect(0, 0, w, h), w, h, w * 4, pixels);
            DateTimeOffset ts = new(2026, 12, 23, 10, 0, 0, TimeSpan.FromHours(8));

            ExportPreferences lowWebpHighJpeg = new()
            {
                DefaultFormat = ExportImageFormat.Webp,
                LossyQuality = 90,
                JpegQuality = 98,
                WebpQuality = 55,
                QuickSaveDirectory = tempDir
            };
            ExportPreferences highWebp = lowWebpHighJpeg with { WebpQuality = 95 };

            ImageExportResult webp55 = App.QuickSaveImageCore(image, lowWebpHighJpeg, null, "Test", ts);
            ImageExportResult webp95 = App.QuickSaveImageCore(image, highWebp, null, "Test", ts);
            byte[] bytes55 = File.ReadAllBytes(webp55.FilePath!);
            byte[] bytes95 = File.ReadAllBytes(webp95.FilePath!);
            Assert.NotEqual(bytes55, bytes95);
            Assert.Equal(ImageExporter.Encode(image, ExportImageFormat.Webp, 55), bytes55);

            ImageExportResult jpeg98 = App.QuickSaveImageCore(
                image,
                lowWebpHighJpeg with { DefaultFormat = ExportImageFormat.Jpeg },
                null,
                "Test",
                ts);
            Assert.Equal(ImageExporter.Encode(image, ExportImageFormat.Jpeg, 98), File.ReadAllBytes(jpeg98.FilePath!));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
