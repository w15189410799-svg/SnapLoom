using System.IO;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Recording;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Recording;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Recording;

public sealed class RecordingToastCopyPathTests
{
    [Fact]
    public void CompletionToast_CopyPathButton_CopiesExactOutputPathRefreshesCountdownAndHandlesFailure()
    {
        string tempRoot = RecordingUiTestHelpers.CreateTempTestDir("rec_toast_copypath");
        string mediaPath = Path.Combine(tempRoot, "SnapLoom_Rec_20261223.mp4");
        File.WriteAllBytes(mediaPath, new byte[1024]);

        try
        {
            RecordingUiTestHelpers.RunOnStaThread(_ =>
            {
                RecordingCompletedInfo info = new(
                    OutputFilePath: mediaPath,
                    Format: RecordingFormat.Mp4,
                    Width: 800,
                    Height: 450,
                    ElapsedMs: 4200,
                    FileSizeBytes: 512_000,
                    UsedHardwareEncoder: true,
                    CopiedToClipboard: true,
                    SourceWindowTitle: "Terminal",
                    SourceProcessName: "WindowsTerminal.exe",
                    TargetMonitor: RecordingUiTestHelpers.Primary150);

                // 1. copyPathAction == null（向后兼容旧构造调用）-> 按钮安全禁用
                RecordingCompletionToastWindow disabledToast = new(
                    info,
                    copyFileAction: _ => true,
                    openLocationAction: _ => { });
                try
                {
                    disabledToast.PresentNoActivate(new PixelRect(1400, 860, 368, 140));
                    Assert.False(disabledToast.CopyPathButtonControl.IsEnabled);
                }
                finally
                {
                    disabledToast.CloseToast();
                }

                // 2. 注入 copyPathAction -> 点击后精确传出 OutputFilePath、更新状态文案并刷新倒计时至至少 4 秒
                List<string> copiedPaths = [];
                bool shouldSucceed = true;
                RecordingCompletionToastWindow toast = new(
                    info,
                    copyFileAction: _ => true,
                    openLocationAction: _ => { },
                    autoCloseSeconds: 3,
                    copyPathAction: path =>
                    {
                        copiedPaths.Add(path);
                        return shouldSucceed;
                    });
                try
                {
                    toast.PresentNoActivate(new PixelRect(1400, 860, 368, 140));
                    Assert.True(toast.CopyPathButtonControl.IsEnabled);

                    // 模拟倒计时消耗至剩余 2 秒
                    toast.SimulateAutoCloseTickForTesting();
                    Assert.Equal(2, toast.RemainingSeconds);

                    toast.CopyPathButtonControl.RaiseEvent(
                        new RoutedEventArgs(Button.ClickEvent, toast.CopyPathButtonControl));

                    Assert.Single(copiedPaths);
                    Assert.Equal(mediaPath, copiedPaths[0]);
                    Assert.Equal("已复制文件路径，按 Ctrl+V 粘贴", toast.DisplayedStatus);
                    Assert.True(toast.RemainingSeconds >= RecordingCompletionToastWindow.MinFeedbackCountdownSeconds);

                    // 模拟剩余 1 秒后点击失败 -> 提示失败原因且同样刷新倒计时留足阅读时间
                    while (toast.RemainingSeconds > 1)
                    {
                        toast.SimulateAutoCloseTickForTesting();
                    }

                    Assert.Equal(1, toast.RemainingSeconds);
                    shouldSucceed = false;
                    toast.CopyPathButtonControl.RaiseEvent(
                        new RoutedEventArgs(Button.ClickEvent, toast.CopyPathButtonControl));

                    Assert.Equal(2, copiedPaths.Count);
                    Assert.Contains("复制路径失败", toast.DisplayedStatus, StringComparison.Ordinal);
                    Assert.True(toast.RemainingSeconds >= RecordingCompletionToastWindow.MinFeedbackCountdownSeconds);
                }
                finally
                {
                    toast.CloseToast();
                }

                Assert.True(toast.IsClosed);
                Assert.False(toast.IsAutoCloseTimerEnabled);
                Assert.Equal(0, GdiResourceTracker.LiveDIBs);
                Assert.False(MediaResourceTracker.HasAnyLiveResources);
            });
        }
        finally
        {
            RecordingUiTestHelpers.DeleteDirQuietly(tempRoot);
        }
    }
}
