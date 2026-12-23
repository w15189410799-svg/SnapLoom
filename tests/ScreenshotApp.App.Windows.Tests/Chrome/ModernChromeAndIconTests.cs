using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.Chrome;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Chrome;

public sealed class ModernChromeAndIconTests
{
    [Fact]
    public void BrandAssets_EmbeddedLogoAndMultiFrameIco_LoadFrozenAndBindToTrayCleanly()
    {
        int liveDibsBefore = GdiResourceTracker.LiveDIBs;

        BitmapSource logo = Assert.IsAssignableFrom<BitmapSource>(DarkWindowChromeHelper.BrandLogoImage);
        Assert.True(logo.IsFrozen);
        Assert.Equal(128, logo.PixelWidth);
        Assert.Equal(128, logo.PixelHeight);

        ReadOnlyMemory<byte> icoBytes = DarkWindowChromeHelper.GetBrandIcoBytes();
        Assert.True(icoBytes.Length > 6 + (7 * 16));
        Assert.True(icoBytes.Length <= 80 * 1024);

        ReadOnlySpan<byte> span = icoBytes.Span;
        Assert.Equal(0, span[0]);
        Assert.Equal(0, span[1]);
        Assert.Equal(1, span[2]); // ICON type
        Assert.Equal(0, span[3]);
        Assert.Equal(7, span[4]); // 7 multi-resolution frames (16..256)

        using (Win32TrayIcon trayIcon = new("SnapLoom BrandIcoTest", fallbackIcoBytes: icoBytes))
        {
            Assert.NotNull(trayIcon);
        }

        Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        Assert.False(MediaResourceTracker.HasAnyLiveResources);
    }

    [Fact]
    public void ThreeMainWindows_MountCustomTitleBarWindowChromeAndBrandIcon_WithZeroLeakOnClose()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;

            // 1. SettingsWindow 侧栏 0px 贯通无边框布局 + 3 组导航分组 + About 页品牌徽标 + 最大化外框防溢补偿
            MockSettingsHost settingsHost = new(new AppSettingsSnapshot { AppVersion = "2.1.0" });
            SettingsWindow settingsWindow = new(settingsHost.Bridge, SettingsNavigationSection.About);
            try
            {
                settingsWindow.Show();
                Assert.NotNull(settingsWindow.Icon);
                Assert.NotNull(settingsWindow.SidebarBrandLogoImage.Source);
                Assert.Equal("SnapLoom", settingsWindow.SidebarBrandText.Text);
                Assert.Equal("SnapLoom 设置", settingsWindow.Title);
                Assert.Equal("v2.1.0", settingsWindow.VersionBadgeText.Text);
                Assert.Equal(7, settingsWindow.NavigationStack.Children.OfType<RadioButton>().Count());
                Assert.Equal(
                    ["偏好设置", "隐私与扩展", "应用"],
                    settingsWindow.NavigationStack.Children.OfType<TextBlock>().Select(t => t.Text).ToArray());

                WindowChrome? settingsChrome = WindowChrome.GetWindowChrome(settingsWindow);
                Assert.NotNull(settingsChrome);
                Assert.Equal(SettingsWindow.FullHeightSidebarCaptionHeight, settingsChrome!.CaptionHeight);
                Assert.Equal(new Thickness(0), settingsChrome.GlassFrameThickness);
                Assert.False(settingsChrome.UseAeroCaptionButtons);
                Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(settingsWindow.MinimizeButton));
                Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(settingsWindow.MaximizeRestoreButton));
                Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(settingsWindow.CloseButton));

                AboutSettingsView aboutView = Assert.IsType<AboutSettingsView>(settingsWindow.CurrentAboutView);
                Assert.NotNull(aboutView.AboutBrandLogoImage.Source);

                // 最大化自动补偿外框安全边距，恢复 Normal 归零
                Assert.Equal(new Thickness(0), settingsWindow.WindowChromeRoot.Padding);
                settingsWindow.WindowState = WindowState.Maximized;
                Assert.True(settingsWindow.WindowChromeRoot.Padding.Top >= 6.0);
                Assert.Equal("向下还原", settingsWindow.MaximizeRestoreButton.ToolTip);
                settingsWindow.WindowState = WindowState.Normal;
                Assert.Equal(new Thickness(0), settingsWindow.WindowChromeRoot.Padding);
                Assert.Equal("最大化", settingsWindow.MaximizeRestoreButton.ToolTip);
            }
            finally
            {
                settingsWindow.Close();
            }

            // 2. HistoryGalleryWindow
            HistoryWindowBridge historyBridge = new()
            {
                QueryEntries = static _ => [],
                GetStats = static () => new ScreenshotApp.Core.History.HistoryStats(0, 0, 0L),
                IsHistoryEnabled = static () => true,
                GetRemainingPauseDuration = static () => TimeSpan.Zero,
                ReadThumbnailBytes = static _ => null,
                ReadImageBytes = static _ => null,
                PauseHistoryFor15Minutes = static () => { },
                ResumeHistory = static () => { },
                SetPinned = static (_, _) => null,
                DeleteEntry = static _ => false,
                ClearAllHistory = static () => { },
                CopyImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
                SaveImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
                QuickSaveImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
                PinImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
                EnqueueImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
                BeautifyImage = static (_, _) => new HistoryActionOutcome(true, string.Empty),
                GetEnabledSingleCustomActions = static () => [],
                RunCustomActionAsync = static (_, _, _, _) => Task.FromResult(new HistoryActionOutcome(true, string.Empty)),
                RecognizeAndSaveOcrAsync = static (_, _) => Task.FromResult(new HistoryOcrOutcome(true, string.Empty, string.Empty)),
                CopyText = static _ => true,
                RevealInExplorer = static _ => new HistoryActionOutcome(true, string.Empty)
            };

            HistoryGalleryWindow historyWindow = new(historyBridge);
            try
            {
                historyWindow.Show();
                AssertModernChromeWindow(historyWindow, historyWindow.TitleBar);
                Assert.Equal("SnapLoom 截屏历史", historyWindow.TitleBar.TitleText);
            }
            finally
            {
                historyWindow.Close();
            }

            // 3. BeautifyPreviewWindow
            byte[] pixels = new byte[32 * 24 * 4];
            CapturedImage sample = new(new PixelRect(0, 0, 32, 24), 32, 24, 32 * 4, pixels);
            BeautifyPreviewWindow beautifyWindow = new(sample);
            try
            {
                beautifyWindow.Show();
                AssertModernChromeWindow(beautifyWindow, beautifyWindow.TitleBar);
                Assert.Equal("SnapLoom 美化出片", beautifyWindow.TitleBar.TitleText);
            }
            finally
            {
                beautifyWindow.Close();
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    private static void AssertModernChromeWindow(Window window, CustomWindowTitleBar titleBar)
    {
        Assert.NotNull(titleBar);
        Assert.NotNull(titleBar.BrandLogoImage.Source);
        Assert.NotNull(window.Icon);

        WindowChrome? chrome = WindowChrome.GetWindowChrome(window);
        Assert.NotNull(chrome);
        Assert.Equal(DarkWindowChromeHelper.DefaultCaptionHeight, chrome!.CaptionHeight);
        Assert.Equal(new Thickness(0), chrome.GlassFrameThickness);
        Assert.False(chrome.UseAeroCaptionButtons);
    }
}
