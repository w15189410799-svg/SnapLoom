using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Scrolling;
using ScreenshotApp.App.Windows.Tests.Scrolling;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.History.HistoryCoordinatorTests;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Export;

public sealed class ExportHistoryIsolationAndAutoSaveTests
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 11, 16, 45, 10, TimeSpan.FromHours(8));

    [Fact]
    public void NonPngExport_NeverPassesLossyBytesToHistory_AndHistoryKeepsLosslessPng()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "SnapLoom_ExportHistIso_" + Guid.NewGuid().ToString("N"));
        string exportDir = Path.Combine(tempRoot, "exports");
        string historyDir = Path.Combine(tempRoot, "history");
        Directory.CreateDirectory(exportDir);
        Directory.CreateDirectory(historyDir);

        try
        {
            CapturedImage sample = CreateSolidImage(new PixelRect(0, 0, 64, 48), r: 30, g: 160, b: 220);

            // 1. 另存为 JPEG 与 WebP -> 磁盘产物魔数严格正确，但给历史库的 PreEncodedPngBytes 恒为 null
            string jpegPath = Path.Combine(exportDir, "shot.jpg");
            ImageExportResult jpegRes = App.ExportImageToPathCore(sample, jpegPath, ExportImageFormat.Jpeg, lossyQuality: 88);
            Assert.True(jpegRes.Succeeded);
            Assert.Null(jpegRes.PreEncodedPngBytes);
            byte[] jpegDisk = File.ReadAllBytes(jpegPath);
            Assert.Equal((byte)0xFF, jpegDisk[0]);
            Assert.Equal((byte)0xD8, jpegDisk[1]);

            ExportPreferences webpPrefs = new()
            {
                DefaultFormat = ExportImageFormat.Webp,
                LossyQuality = 100,
                QuickSaveDirectory = exportDir,
                FileNameTemplate = "Quick_{yyyyMMdd}_{window}"
            };
            ImageExportResult webpRes = App.QuickSaveImageCore(sample, webpPrefs, null, "Editor", FixedTime);
            Assert.True(webpRes.Succeeded);
            Assert.Null(webpRes.PreEncodedPngBytes);
            Assert.NotNull(webpRes.FilePath);
            byte[] webpDisk = File.ReadAllBytes(webpRes.FilePath!);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(webpDisk, 0, 4));
            Assert.Equal("WEBP", Encoding.ASCII.GetString(webpDisk, 8, 4));

            // 2. PNG 导出 -> 允许零二次编码复用 PreEncodedPngBytes
            string pngPath = Path.Combine(exportDir, "shot.png");
            ImageExportResult pngRes = App.ExportImageToPathCore(sample, pngPath, ExportImageFormat.Png, lossyQuality: 90);
            Assert.True(pngRes.Succeeded);
            Assert.NotNull(pngRes.PreEncodedPngBytes);
            Assert.Equal((byte)0x89, pngRes.PreEncodedPngBytes![0]);

            // 3. 把 WebP 导出的 PreEncodedPngBytes(null) 喂入 HistoryCoordinator，验证历史库磁盘原图依然是无损 PNG
            FakeClock clock = new(FixedTime);
            DiskHistoryStore store = new(historyDir, clock);
            using HistoryCoordinator coordinator = new(
                store,
                preferencesProvider: static () => new HistoryPreferences { Enabled = true },
                timeProvider: clock);

            Assert.True(coordinator.TryEnqueueCapture(new HistoryCaptureInput(
                Image: sample,
                DeliveryKinds: HistoryDeliveryKind.FileSave,
                SourceWindowTitle: "Editor",
                SourceProcessName: "Code.exe",
                PreEncodedPngBytes: webpRes.PreEncodedPngBytes)));
            Assert.True(coordinator.FlushAndStop(TimeSpan.FromSeconds(3)));

            IReadOnlyList<HistoryEntry> entries = store.Query(new HistoryQuery());
            HistoryEntry stored = Assert.Single(entries);
            Assert.True(store.TryGetImagePath(stored, out string storedImagePath));
            byte[] storedBytes = File.ReadAllBytes(storedImagePath);
            Assert.Equal((byte)0x89, storedBytes[0]);
            Assert.Equal((byte)0x50, storedBytes[1]);
            Assert.Equal((byte)0x4E, storedBytes[2]);
            Assert.Equal((byte)0x47, storedBytes[3]);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void AutoSaveOnCopy_RespectsToggleDirectoryChainAndNeverTriggersOnHistoryBypassReplay()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "SnapLoom_AutoSave_" + Guid.NewGuid().ToString("N"));
        string customDir = Path.Combine(tempRoot, "custom");
        string lastDir = Path.Combine(tempRoot, "last");
        string fakePictures = Path.Combine(tempRoot, "pictures");

        try
        {
            // 1. 验证目录解析链：QuickSaveDirectory -> lastSaveDirectory -> MyPictures\SnapLoom
            Assert.Equal(
                customDir,
                App.ResolveQuickSaveDirectory(new ExportPreferences { QuickSaveDirectory = customDir }, lastDir, fakePictures));
            Assert.Equal(
                lastDir,
                App.ResolveQuickSaveDirectory(new ExportPreferences { QuickSaveDirectory = null }, lastDir, fakePictures));
            Assert.Equal(
                Path.Combine(fakePictures, "SnapLoom"),
                App.ResolveQuickSaveDirectory(new ExportPreferences { QuickSaveDirectory = null }, null, fakePictures));

            CapturedImage sample = CreateSolidImage(new PixelRect(0, 0, 40, 30), r: 100, g: 200, b: 120);
            ExportPreferences enabledPrefs = new()
            {
                DefaultFormat = ExportImageFormat.Png,
                QuickSaveDirectory = customDir,
                FileNameTemplate = "Auto_{yyyyMMdd}",
                AutoSaveOnCopy = true
            };

            // 2. 历史画廊复现复制（bypassHistory == true）严禁触发 AutoSaveOnCopy
            ImageExportResult bypassed = App.TryAutoSaveOnCopyCore(
                sample,
                enabledPrefs,
                lastDir,
                "VS Code",
                copySucceeded: true,
                bypassHistory: true,
                FixedTime);
            Assert.False(bypassed.Succeeded);
            Assert.False(Directory.Exists(customDir));

            // 3. 开关关闭时不落盘
            ImageExportResult disabled = App.TryAutoSaveOnCopyCore(
                sample,
                enabledPrefs with { AutoSaveOnCopy = false },
                lastDir,
                "VS Code",
                copySucceeded: true,
                bypassHistory: false,
                FixedTime);
            Assert.False(disabled.Succeeded);
            Assert.False(Directory.Exists(customDir));

            // 4. 正常复制（bypassHistory == false）静默落盘，二次复制自动递增防覆盖
            ImageExportResult first = App.TryAutoSaveOnCopyCore(
                sample,
                enabledPrefs,
                lastDir,
                "VS Code",
                copySucceeded: true,
                bypassHistory: false,
                FixedTime);
            ImageExportResult second = App.TryAutoSaveOnCopyCore(
                sample,
                enabledPrefs,
                lastDir,
                "VS Code",
                copySucceeded: true,
                bypassHistory: false,
                FixedTime);

            Assert.True(first.Succeeded);
            Assert.True(second.Succeeded);
            Assert.Equal("Auto_20261211.png", Path.GetFileName(first.FilePath));
            Assert.Equal("Auto_20261211_1.png", Path.GetFileName(second.FilePath));
            Assert.True(File.Exists(first.FilePath));
            Assert.True(File.Exists(second.FilePath));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void QuickSaveDirectoryResolutionAndOpenStartInfo_RejectRelativeCommandAndUseCanonicalExplorerPath()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "SnapLoom_OpenDirGuard_" + Guid.NewGuid().ToString("N"));
        string fakePictures = Path.Combine(tempRoot, "pictures");
        string existingFile = Path.Combine(tempRoot, "not_a_dir.txt");
        Directory.CreateDirectory(tempRoot);
        File.WriteAllText(existingFile, "payload");

        try
        {
            // 1. 相对路径 / 可执行文件名形式的 QuickSaveDirectory 与 lastSaveDirectory 均被拒绝并安全回退
            Assert.Equal(
                Path.Combine(fakePictures, "SnapLoom"),
                App.ResolveQuickSaveDirectory(
                    new ExportPreferences { QuickSaveDirectory = "calc.exe" },
                    lastSaveDirectory: "exports",
                    myPicturesDirectoryOverride: fakePictures));
            Assert.Equal(
                Path.Combine(fakePictures, "SnapLoom"),
                App.ResolveQuickSaveDirectory(
                    new ExportPreferences { QuickSaveDirectory = @"..\outside" },
                    lastSaveDirectory: "calc.exe",
                    myPicturesDirectoryOverride: fakePictures));

            // 2. 打开目录前强校验绝对路径与非文件，绝不向 UseShellExecute 传入相对命令或创建相对目录
            string rogueRelativeDir = Path.GetFullPath("calc.exe");
            bool rogueExistedBefore = Directory.Exists(rogueRelativeDir);
            Assert.False(App.TryPrepareOpenDirectoryStartInfo(
                "calc.exe",
                out ProcessStartInfo? rogueStartInfo,
                out string? roguePath,
                out string? rogueError,
                createIfMissing: true));
            Assert.Null(rogueStartInfo);
            Assert.Null(roguePath);
            Assert.False(string.IsNullOrWhiteSpace(rogueError));
            Assert.Equal(rogueExistedBefore, Directory.Exists(rogueRelativeDir));

            Assert.False(App.TryPrepareOpenDirectoryStartInfo(
                "exports",
                out ProcessStartInfo? relStartInfo,
                out _,
                out _,
                createIfMissing: true));
            Assert.Null(relStartInfo);

            Assert.False(App.TryPrepareOpenDirectoryStartInfo(
                existingFile,
                out ProcessStartInfo? fileStartInfo,
                out _,
                out _,
                createIfMissing: true));
            Assert.Null(fileStartInfo);

            // 3. 合法绝对路径经 Path.GetFullPath 规范化、确认目录存在，并以 explorer.exe 参数方式打开（禁用 UseShellExecute）
            string uncanonicalDir = Path.Combine(tempRoot, "sub", "..", "nested_out");
            string expectedCanonicalDir = Path.GetFullPath(uncanonicalDir);
            Assert.True(App.TryPrepareOpenDirectoryStartInfo(
                uncanonicalDir,
                out ProcessStartInfo? validStartInfo,
                out string? resolvedFullPath,
                out string? validError,
                createIfMissing: true));
            Assert.Null(validError);
            Assert.NotNull(validStartInfo);
            Assert.Equal(expectedCanonicalDir, resolvedFullPath);
            Assert.True(Directory.Exists(expectedCanonicalDir));
            Assert.False(validStartInfo!.UseShellExecute);
            Assert.Equal("explorer.exe", Path.GetFileName(validStartInfo.FileName), ignoreCase: true);
            Assert.Equal(expectedCanonicalDir, Assert.Single(validStartInfo.ArgumentList));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ScrollControlPanelWindow_SaveButtonClickAndShiftClick_ExportSaveAsPngAndQuickSaveSeparately()
    {
        ScrollingCaptureTestHelpers.RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            Scrolling.FakeMonitorService monitors = new(ScrollingCaptureTestHelpers.Primary150);
            FakeScrollingCaptureService capture = new(300, 800);
            FakeScrollInputService input = new();
            ScrollingCaptureOptions options = new()
            {
                ManualPollInterval = TimeSpan.FromSeconds(30),
                AutoScrollStepInterval = TimeSpan.FromSeconds(30),
                AutoScrollPostWheelWait = TimeSpan.Zero
            };

            using ScrollingCaptureCoordinator coordinator = new(
                monitors,
                capture,
                input,
                options,
                dispatcher,
                flushDwmAction: static () => { },
                delayAsync: static (_, _) => Task.CompletedTask);

            List<ScrollingCaptureExportKind> exports = [];
            coordinator.ScrollingCompleted += info => exports.Add(info.ExportKind);

            // 1. Shift + 点击保存按钮 -> QuickSave（同时验证控制条与保存按钮维持不抢焦点约束）
            Assert.True(coordinator.StartSession(new PixelRect(200, 200, 300, 240), "LongDoc", "msedge.exe"));
            ScrollControlPanelWindow panel = Assert.IsType<ScrollControlPanelWindow>(coordinator.ControlPanelWindow);
            Assert.False(panel.Focusable);
            Assert.False(panel.SaveButtonControl.Focusable);
            panel.ModifiersResolverForTesting = static () => ModifierKeys.Shift;
            panel.SaveButtonControl.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Single(exports);
            Assert.Equal(ScrollingCaptureExportKind.QuickSave, exports[^1]);

            // 2. 普通点击保存按钮 -> SaveAsPng
            Assert.True(coordinator.StartSession(new PixelRect(200, 200, 300, 240), "LongDoc", "msedge.exe"));
            panel = Assert.IsType<ScrollControlPanelWindow>(coordinator.ControlPanelWindow);
            panel.ModifiersResolverForTesting = static () => ModifierKeys.None;
            panel.SaveButtonControl.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(2, exports.Count);
            Assert.Equal(ScrollingCaptureExportKind.SaveAsPng, exports[^1]);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }
}
