using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.History;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.History.HistoryGallerySearchAndReplayTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.History;

public sealed class HistoryGalleryCopyPathAndLightboxTests
{
    [Fact]
    public void HistoryListItemViewModel_SourceSubtitle_DeduplicatesProcessNameWhenTitleEmptyOrEqual()
    {
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

        HistoryEntry sameTitleAndProc = new()
        {
            Id = "e1",
            CapturedAtUtc = nowUtc,
            SourceWindowTitle = "ScreenshotApp.App.Windows.exe",
            SourceProcessName = "screenshotapp.app.windows.exe",
            Width = 100,
            Height = 80
        };
        HistoryListItemViewModel sameVm = new(sameTitleAndProc);
        Assert.Equal("ScreenshotApp.App.Windows.exe", sameVm.DisplayTitle);
        Assert.DoesNotContain("ScreenshotApp.App.Windows.exe", sameVm.SourceSubtitle, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("·", sameVm.SourceSubtitle, StringComparison.Ordinal);

        HistoryEntry emptyTitle = sameTitleAndProc with { Id = "e2", SourceWindowTitle = "   " };
        HistoryListItemViewModel emptyTitleVm = new(emptyTitle);
        Assert.Equal("screenshotapp.app.windows.exe", emptyTitleVm.DisplayTitle);
        Assert.DoesNotContain("screenshotapp.app.windows.exe", emptyTitleVm.SourceSubtitle, StringComparison.OrdinalIgnoreCase);

        HistoryEntry distinct = sameTitleAndProc with
        {
            Id = "e3",
            SourceWindowTitle = "Program.cs - Visual Studio Code",
            SourceProcessName = "Code.exe"
        };
        HistoryListItemViewModel distinctVm = new(distinct);
        Assert.Equal("Program.cs - Visual Studio Code", distinctVm.DisplayTitle);
        Assert.StartsWith("Code.exe · ", distinctVm.SourceSubtitle, StringComparison.Ordinal);
    }

    [Fact]
    public void CopyPathButton_AndCtrlShiftC_InvokeBridgeAndShowFeedbackBadge()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                HistoryEntry entry = SeedEntry(store, clock, 120, 80, 30, 120, 210, "VS Code", "Code.exe");

                List<string> copiedPaths = [];
                HistoryWindowBridge bridge = CreateBridge(
                    store,
                    copyFilePath: e => App.CopyHistoryFilePathCore(store, e, path =>
                    {
                        copiedPaths.Add(path);
                        return true;
                    }));

                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                Assert.True(window.CopyPathButton.IsEnabled);

                // 1. 点击「复制路径」按钮
                window.CopyPathButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Single(copiedPaths);
                Assert.True(File.Exists(copiedPaths[0]));
                Assert.Equal(Visibility.Visible, window.FeedbackBadgeBorder.Visibility);
                Assert.Equal("已复制文件路径", window.FeedbackBadgeText.Text);

                // 2. 聚焦列表按 Ctrl+Shift+C 触发复制路径
                _ = window.HistoryListBox.Focus();
                PresentationSource source = PresentationSource.FromVisual(window)!;
                window.ModifiersResolverForTesting = () => ModifierKeys.Control | ModifierKeys.Shift;
                RaisePreviewKey(window, source, Key.C);
                Assert.Equal(2, copiedPaths.Count);
                Assert.Equal(copiedPaths[0], copiedPaths[1]);

                // 3. 搜索框有选中文本时不抢占 Ctrl+Shift+C
                window.SearchTextBox.Text = "Code";
                _ = window.SearchTextBox.Focus();
                _ = Keyboard.Focus(window.SearchTextBox);
                window.SearchTextBox.Select(0, 4);
                RaisePreviewKey(window, source, Key.C);
                Assert.Equal(2, copiedPaths.Count);

                // 4. 校验文件缺失时安全返回中文错误
                HistoryEntry missing = entry with { ImageFileName = "missing_999.png" };
                HistoryActionOutcome missingOutcome = App.CopyHistoryFilePathCore(store, missing, static _ => true);
                Assert.False(missingOutcome.Succeeded);
                Assert.Contains("不存在", missingOutcome.Message, StringComparison.Ordinal);

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void Lightbox_OpensFromPreview_DecodesFullResZeroLock_ClampsZoom_EscClosesOnlyLightbox_AndCleansUp()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);

                // 构造 1280x720 高清图（超过 PreviewDecodePixelWidth=1000，验证降采样预览 -> 全分辨率无锁无缝替换）
                HistoryEntry hiRes = SeedEntry(store, clock, 1280, 720, 40, 140, 220, "4K Canvas", "App.exe");
                Assert.True(store.TryGetImagePath(hiRes, out string hiResDiskPath));

                HistoryWindowBridge bridge = CreateBridge(store, copyFilePath: e => App.CopyHistoryFilePathCore(store, e, static _ => true));
                HistoryGalleryWindow window = new(bridge) { ShowActivated = false };
                window.Show();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                Task previewTask = window.FlushPreviewLoadNowForTestingAsync();
                WaitUntilCompleted(dispatcher, previewTask);

                BitmapSource? previewBmp = window.PreviewImage.Source as BitmapSource;
                Assert.NotNull(previewBmp);
                Assert.Equal(HistoryThumbnailCache.PreviewDecodePixelWidth, previewBmp!.PixelWidth);
                Assert.Equal(Visibility.Visible, window.OpenLightboxButton.Visibility);
                Assert.False(window.IsLightboxOpen);

                // 1. 单击预览图画布展开灯箱 -> 立即显示预览并异步替换为 1280x720 全分辨率原图
                window.PreviewCanvasBorder.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                    Source = window.PreviewImage
                });
                Assert.True(window.IsLightboxOpen);
                Assert.True(window.IsLightboxFitMode);
                Assert.Equal("适应", window.LightboxZoomDisplayText);

                WaitUntilCompleted(dispatcher, window.LastLightboxDecodeTask);
                BitmapSource? fullBmp = window.LightboxImage.Source as BitmapSource;
                Assert.NotNull(fullBmp);
                Assert.Equal(1280, fullBmp!.PixelWidth);
                Assert.Equal(720, fullBmp.PixelHeight);

                // 零文件占锁验证：原图正展示于灯箱中仍可独占打开磁盘文件
                using (FileStream exclusive = new(hiResDiskPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.True(exclusive.Length > 0);
                }

                // 2. 滚轮与按钮缩放严格钳位 25% ~ 500%，支持 1:1 / 适应 / 双击切换
                window.LightboxActualSizeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.False(window.IsLightboxFitMode);
                Assert.Equal(1.0, window.LightboxZoomFactor, precision: 3);
                Assert.Equal("100%", window.LightboxZoomDisplayText);

                for (int i = 0; i < 30; i++)
                {
                    window.HandleLightboxWheelDelta(+120);
                }

                Assert.Equal(HistoryGalleryWindow.MaxLightboxZoom, window.LightboxZoomFactor, precision: 3);
                Assert.Equal("500%", window.LightboxZoomDisplayText);

                for (int i = 0; i < 40; i++)
                {
                    window.HandleLightboxWheelDelta(-120);
                }

                Assert.Equal(HistoryGalleryWindow.MinLightboxZoom, window.LightboxZoomFactor, precision: 3);
                Assert.Equal("25%", window.LightboxZoomDisplayText);

                window.ToggleLightboxFitAndActual();
                Assert.True(window.IsLightboxFitMode);
                Assert.Equal("适应", window.LightboxZoomDisplayText);

                window.ToggleLightboxFitAndActual();
                Assert.False(window.IsLightboxFitMode);
                Assert.Equal("100%", window.LightboxZoomDisplayText);

                // 3. 按 Esc 仅关闭灯箱、绝不关闭历史窗口，并清空 LightboxImage.Source
                PresentationSource source = PresentationSource.FromVisual(window)!;
                window.ModifiersResolverForTesting = () => ModifierKeys.None;
                RaisePreviewKey(window, source, Key.Escape);
                Assert.False(window.IsLightboxOpen);
                Assert.False(window.IsClosed);
                Assert.Null(window.LightboxImage.Source);

                // 4. 非搜索焦点按 Z 再次展开灯箱，随后直接关闭历史窗 -> 零残留且 LiveDIBs == 0
                _ = window.HistoryListBox.Focus();
                RaisePreviewKey(window, source, Key.Z);
                Assert.True(window.IsLightboxOpen);
                WaitUntilCompleted(dispatcher, window.LastLightboxDecodeTask);
                Assert.NotNull(window.LightboxImage.Source);

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
                Assert.True(window.IsClosed);
                Assert.False(window.IsLightboxOpen);
                Assert.Null(window.LightboxImage.Source);
                Assert.Null(window.PreviewImage.Source);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    private static HistoryWindowBridge CreateBridge(
        DiskHistoryStore store,
        Func<HistoryEntry, HistoryActionOutcome>? copyFilePath) => new()
        {
            QueryEntries = q => store.Query(q),
            GetStats = () => store.GetStats(),
            IsHistoryEnabled = () => true,
            GetRemainingPauseDuration = () => TimeSpan.Zero,
            ReadThumbnailBytes = e => App.ReadHistoryThumbnailBytesCore(store, e),
            ReadImageBytes = e => App.ReadHistoryImageBytesCore(store, e),
            PauseHistoryFor15Minutes = static () => { },
            ResumeHistory = static () => { },
            SetPinned = (id, pinned) => store.SetPinned(id, pinned),
            DeleteEntry = id => store.DeleteEntry(id),
            ClearAllHistory = () => store.ClearAll(),
            CopyImage = static (_, _) => new(true, "已复制"),
            PinImage = static (_, _) => new(true, "已贴图"),
            EnqueueImage = static (_, _) => new(true, "已入队"),
            BeautifyImage = static (_, _) => new(true, "已美化"),
            CopyText = static _ => true,
            CopyFilePath = copyFilePath,
            RevealInExplorer = static _ => new(true, "已定位")
        };

    private static void RaisePreviewKey(UIElement target, PresentationSource source, Key key)
    {
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
    }
}
