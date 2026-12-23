using System.Windows;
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

public sealed class HistoryGalleryLightboxReviewRegressionTests
{
    [Fact]
    public void Lightbox_TransfersFocusFromSearchBox_BlocksTextInput_SupportsShiftPlusAndCtrlF()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);
                _ = SeedEntry(store, clock, 640, 480, 40, 120, 210, "Review Target", "Code.exe");

                HistoryWindowBridge bridge = CreateBridge(store);
                HistoryGalleryWindow window = new(bridge) { ShowActivated = true };
                window.Show();
                window.UpdateLayout();
                PumpDispatcher(dispatcher, DispatcherPriority.Background);

                Task previewTask = window.FlushPreviewLoadNowForTestingAsync();
                WaitUntilCompleted(dispatcher, previewTask);

                // 初始焦点位于 SearchTextBox（与真实 OnWindowLoaded 一致）
                window.FocusSearchBox();
                Assert.True(window.SearchTextBox.IsKeyboardFocusWithin);
                Assert.Equal(string.Empty, window.SearchTextBox.Text);

                // 点击不可聚焦的 PreviewCanvasBorder 打开灯箱 -> 焦点必须切离 SearchTextBox 到 LightboxOverlayGrid
                window.PreviewCanvasBorder.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                    Source = window.PreviewImage
                });
                Assert.True(window.IsLightboxOpen);
                Assert.False(window.SearchTextBox.IsKeyboardFocusWithin);
                Assert.True(window.LightboxOverlayGrid.IsKeyboardFocusWithin);

                // 灯箱开启态派发 PreviewTextInput（模拟 WM_CHAR / IME 输入）必须被吞掉，绝不污染搜索框或关掉灯箱
                TextComposition composition = new(InputManager.Current, window, "+");
                TextCompositionEventArgs textArgs = new(Keyboard.PrimaryDevice, composition)
                {
                    RoutedEvent = TextCompositionManager.PreviewTextInputEvent
                };
                window.RaiseEvent(textArgs);
                Assert.True(textArgs.Handled);
                Assert.Equal(string.Empty, window.SearchTextBox.Text);
                Assert.True(window.IsLightboxOpen);

                // 主键盘 +（Shift + OemPlus）必须触发放大，1 切换 100%，0 返回适应
                PresentationSource source = PresentationSource.FromVisual(window)!;
                double initialScaleX = window.LightboxScaleTransform.ScaleX;
                window.ModifiersResolverForTesting = () => ModifierKeys.Shift;
                RaisePreviewKey(window, source, Key.OemPlus);
                Assert.False(window.IsLightboxFitMode);
                Assert.True(window.LightboxScaleTransform.ScaleX > initialScaleX);

                window.ModifiersResolverForTesting = () => ModifierKeys.None;
                RaisePreviewKey(window, source, Key.D1);
                Assert.Equal(1.0, window.LightboxZoomFactor, precision: 3);
                Assert.Equal("100%", window.LightboxZoomDisplayText);

                RaisePreviewKey(window, source, Key.D0);
                Assert.True(window.IsLightboxFitMode);
                Assert.Equal("适应", window.LightboxZoomDisplayText);
                Assert.Equal(string.Empty, window.SearchTextBox.Text);

                // 灯箱开启态按 Ctrl+F -> 先关闭灯箱再聚焦 SearchTextBox
                window.ModifiersResolverForTesting = () => ModifierKeys.Control;
                RaisePreviewKey(window, source, Key.F);
                Assert.False(window.IsLightboxOpen);
                Assert.True(window.SearchTextBox.IsKeyboardFocusWithin);

                // 再次开启灯箱后直接调用 FocusSearchBox（模拟热键二次唤起已打开的历史窗）同样先关闭灯箱
                window.OpenLightbox();
                Assert.True(window.IsLightboxOpen);
                window.FocusSearchBox();
                Assert.False(window.IsLightboxOpen);
                Assert.True(window.SearchTextBox.IsKeyboardFocusWithin);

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
    public void Lightbox_UltraTallScrollingImage_ZoomOutNeverReversesAndActualSizeMatchesExactOneToOne()
    {
        string tempDir = CreateTempDir();
        try
        {
            RunOnStaThread(dispatcher =>
            {
                int liveDibsBefore = GdiResourceTracker.LiveDIBs;
                FakeClock clock = new(new DateTimeOffset(2026, 12, 23, 12, 10, 0, TimeSpan.Zero));
                DiskHistoryStore store = new(tempDir, clock);

                // 构造 400x14000 超长滚动截图（在 1040x680 窗口下真实 fitScale < 0.05 且 < 0.25）
                _ = SeedEntry(store, clock, 400, 14000, 30, 150, 210, "Long Scroll Page", "msedge.exe");

                HistoryWindowBridge bridge = CreateBridge(store);
                HistoryGalleryWindow window = new(bridge)
                {
                    ShowActivated = false,
                    Width = 1040,
                    Height = 680
                };
                window.Show();
                window.UpdateLayout();
                PumpDispatcher(dispatcher, DispatcherPriority.Render);

                Task previewTask = window.FlushPreviewLoadNowForTestingAsync();
                WaitUntilCompleted(dispatcher, previewTask);

                window.OpenLightbox();
                window.UpdateLayout();
                PumpDispatcher(dispatcher, DispatcherPriority.Render);
                WaitUntilCompleted(dispatcher, window.LastLightboxDecodeTask);
                window.UpdateLayout();

                BitmapSource? fullBmp = window.LightboxImage.Source as BitmapSource;
                Assert.NotNull(fullBmp);
                Assert.Equal(400, fullBmp!.PixelWidth);
                Assert.Equal(14000, fullBmp.PixelHeight);

                double availH = window.LightboxViewport.ActualHeight - 84.0;
                Assert.True(availH > 200.0, $"Expected measured LightboxViewport height, got availH={availH:F1}");

                double expectedFitScale = availH / 14000.0;
                Assert.True(expectedFitScale < 0.05, $"Expected ultra-tall fitScale < 0.05, got {expectedFitScale:F4}");
                Assert.True(window.IsLightboxFitMode);
                Assert.Equal(expectedFitScale, window.LightboxZoomFactor, precision: 4);
                Assert.Equal(1.0, window.LightboxScaleTransform.ScaleX, precision: 4);

                // 1. 适应态执行缩小（按钮 - / 向下滚轮 / 键盘 -）绝不能反向跃升放大
                window.LightboxZoomOutButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(window.IsLightboxFitMode);
                Assert.Equal(1.0, window.LightboxScaleTransform.ScaleX, precision: 4);

                window.HandleLightboxWheelDelta(-120);
                Assert.True(window.IsLightboxFitMode);
                Assert.Equal(1.0, window.LightboxScaleTransform.ScaleX, precision: 4);

                PresentationSource source = PresentationSource.FromVisual(window)!;
                window.ModifiersResolverForTesting = () => ModifierKeys.None;
                RaisePreviewKey(window, source, Key.OemMinus);
                Assert.True(window.IsLightboxFitMode);
                Assert.Equal(1.0, window.LightboxScaleTransform.ScaleX, precision: 4);

                // 2. 从适应态放大基于真实 fitScale 平滑步进 1.25x，再缩小平滑回到 fitScale 不反向跃升
                window.LightboxZoomInButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.False(window.IsLightboxFitMode);
                Assert.Equal(1.25, window.LightboxScaleTransform.ScaleX, precision: 3);

                window.LightboxZoomOutButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(1.0, window.LightboxScaleTransform.ScaleX, precision: 3);

                // 3. 点击 1:1 严格还原 14000px 真实像素比例（ScaleX == 1.0 / expectedFitScale）
                window.LightboxActualSizeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(1.0, window.LightboxZoomFactor, precision: 4);
                Assert.Equal("100%", window.LightboxZoomDisplayText);
                double expectedOneToOneRelativeScale = 1.0 / expectedFitScale;
                Assert.Equal(expectedOneToOneRelativeScale, window.LightboxScaleTransform.ScaleX, precision: 2);
                Assert.InRange(window.LightboxScaleTransform.ScaleX * availH, 13999.0, 14001.0);

                window.Close();
                PumpDispatcher(dispatcher, DispatcherPriority.ContextIdle);
                Assert.Null(window.LightboxImage.Source);
                Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            });
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    private static HistoryWindowBridge CreateBridge(DiskHistoryStore store) => new()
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
        CopyFilePath = e => App.CopyHistoryFilePathCore(store, e, static _ => true),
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
