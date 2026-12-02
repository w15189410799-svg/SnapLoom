using System.IO;
using System.Net;
using System.Net.Http;
using ScreenshotApp.App.Windows.Ocr;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Ocr;

public sealed class OcrTrayControllerTests
{
    [Fact]
    public void EngineModeHotSwitch_UpdatesRouterPersistsToConfigJsonAndReflectsTrayMenu()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);
            AppConfig currentConfig = AppConfig.CreateDefault();

            string packDir = Path.Combine(tempDir, "ocr-packs", OcrPackLocator.DefaultPackId);
            OcrPackLocator locator = new(packDir);

            using OcrEngineRouter router = new(
                new StubOcrService(available: true),
                new StubOcrService(available: false),
                currentConfig.Ocr.EngineMode);

            using HttpClient httpClient = new(new StaticBytesHttpHandler([]));
            OcrPackManager manager = new(CreateMinimalManifest(), locator, httpClient);
            List<(string Title, string Message, TrayBalloonIcon Icon)> balloons = [];

            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: mode =>
                {
                    currentConfig = (currentConfig with
                    {
                        Ocr = (currentConfig.Ocr with { EngineMode = mode }).Normalize()
                    }).Normalize();
                    store.Save(currentConfig);
                },
                isSystemChineseOnlyProvider: () => false,
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)));

            // 初始未装包状态菜单检查（下载与导入收纳至紧凑二级子菜单）
            TrayMenuItem initialMenu = controller.BuildTrayMenuItem();
            Assert.Equal("离线 OCR 引擎", initialMenu.Text);
            Assert.False(initialMenu.Children[0].IsEnabled);
            Assert.Contains("系统内置 OCR", initialMenu.Children[0].Text, StringComparison.Ordinal);
            TrayMenuItem manageMenu = Assert.Single(initialMenu.Children, item => item.Text == OcrTrayController.ManagePacksSubMenuTitle);
            Assert.Contains(manageMenu.Children, item => item.Text.Contains("下载 中英极速包 (PP-OCRv6 Tiny", StringComparison.Ordinal));
            Assert.Contains(manageMenu.Children, item => item.Text.Contains("下载 中日英繁多语包 (PP-OCRv5 Mobile", StringComparison.Ordinal));
            Assert.Contains(manageMenu.Children, item => item.Text.Contains("从本地目录导入...", StringComparison.Ordinal));

            // 通过菜单点击热切至 HighAccuracyOnnx 并持久化
            TrayMenuItem highItem = Assert.Single(initialMenu.Children, item => item.Text.Contains("仅高精度离线 OCR", StringComparison.Ordinal));
            highItem.OnClick!.Invoke();

            Assert.Equal(OcrEngineMode.HighAccuracyOnnx, router.Mode);
            Assert.Equal(OcrEngineMode.HighAccuracyOnnx, store.Load().Config.Ocr.EngineMode);

            // 热切至 SystemWinRt 并持久化
            TrayMenuItem afterHighMenu = controller.BuildTrayMenuItem();
            Assert.True(Assert.Single(afterHighMenu.Children, i => i.Text.Contains("仅高精度离线 OCR", StringComparison.Ordinal)).IsChecked);

            TrayMenuItem sysItem = Assert.Single(afterHighMenu.Children, i => i.Text.Contains("仅系统内置 OCR", StringComparison.Ordinal));
            sysItem.OnClick!.Invoke();

            Assert.Equal(OcrEngineMode.SystemWinRt, router.Mode);
            Assert.Equal(OcrEngineMode.SystemWinRt, store.Load().Config.Ocr.EngineMode);

            // 装齐 5 个文件后，菜单立即切换为已就绪态（顶层一键切换语言包，二级子菜单含校验/修复与卸载）
            CreateValidPackFiles(packDir);
            router.Mode = OcrEngineMode.Auto;
            TrayMenuItem installedMenu = controller.BuildTrayMenuItem();
            Assert.Contains("PP-OCRv6 Tiny · 中英极速", installedMenu.Children[0].Text, StringComparison.Ordinal);
            Assert.True(Assert.Single(installedMenu.Children, i => i.Text.Contains("PP-OCRv6 Tiny（中英极速）", StringComparison.Ordinal)).IsChecked);
            TrayMenuItem installedManageMenu = Assert.Single(installedMenu.Children, i => i.Text == OcrTrayController.ManagePacksSubMenuTitle);
            Assert.Contains(installedManageMenu.Children, i => i.Text.Contains("校验 / 修复 PP-OCRv6 Tiny", StringComparison.Ordinal));
            Assert.Contains(installedManageMenu.Children, i => i.Text.Contains("卸载 PP-OCRv6 Tiny", StringComparison.Ordinal));
            Assert.NotEmpty(balloons);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void ChineseOnlyGuidance_TriggersAtMostOncePerSessionAndNeverSpamsOrTriggersWhenNotApplicable()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string packDir = Path.Combine(tempDir, "ocr-packs", OcrPackLocator.DefaultPackId);
            OcrPackLocator locator = new(packDir);
            using OcrEngineRouter router = new(
                new StubOcrService(available: true),
                new StubOcrService(available: false),
                OcrEngineMode.Auto);
            using HttpClient httpClient = new(new StaticBytesHttpHandler([]));
            OcrPackManager manager = new(CreateMinimalManifest(), locator, httpClient);

            List<(string Title, string Message, TrayBalloonIcon Icon)> balloons = [];
            bool isChineseOnly = true;

            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: _ => { },
                isSystemChineseOnlyProvider: () => isChineseOnly,
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)));

            // 1. 首次选区离线取字：附带单次温和升级提示
            string firstMsg = controller.FormatSelectionOcrExtractedMessage(12);
            Assert.Contains("12 字", firstMsg, StringComparison.Ordinal);
            Assert.Contains("离线 OCR 引擎", firstMsg, StringComparison.Ordinal);

            // 2. 同进程内后续选区取字、智能脱敏与贴图取字：绝不重复刷屏
            string secondMsg = controller.FormatSelectionOcrExtractedMessage(25);
            Assert.Contains("25 字", secondMsg, StringComparison.Ordinal);
            Assert.DoesNotContain("离线 OCR 引擎", secondMsg, StringComparison.Ordinal);

            controller.NotifyChineseOnlyGuidanceAfterOcr(OcrStatus.Success);
            controller.NotifyChineseOnlyGuidanceAfterOcr(OcrStatus.NoTextFound);
            Assert.Empty(balloons);

            // 3. 新会话：若贴图取字先触发，仅弹出 1 次轻量托盘气泡；二次不再触发
            using OcrTrayController pinFirstController = new(
                router,
                locator,
                manager,
                persistEngineMode: _ => { },
                isSystemChineseOnlyProvider: () => true,
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)));

            pinFirstController.NotifyChineseOnlyGuidanceAfterOcr(OcrStatus.Success);
            pinFirstController.NotifyChineseOnlyGuidanceAfterOcr(OcrStatus.Success);
            Assert.Single(balloons);
            Assert.Equal(TrayBalloonIcon.Info, balloons[0].Icon);
            Assert.Contains("离线 OCR 引擎", balloons[0].Message, StringComparison.Ordinal);

            // 4. 若系统已安装英文语言包或已安装高精度包，绝不触发提示
            balloons.Clear();
            using OcrTrayController bilingualController = new(
                router,
                locator,
                manager,
                persistEngineMode: _ => { },
                isSystemChineseOnlyProvider: () => false,
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)));
            Assert.DoesNotContain("离线 OCR 引擎", bilingualController.FormatSelectionOcrExtractedMessage(10), StringComparison.Ordinal);
            bilingualController.NotifyChineseOnlyGuidanceAfterOcr(OcrStatus.Success);
            Assert.Empty(balloons);

            CreateValidPackFiles(packDir);
            using OcrTrayController installedPackController = new(
                router,
                locator,
                manager,
                persistEngineMode: _ => { },
                isSystemChineseOnlyProvider: () => true,
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)));
            Assert.DoesNotContain("离线 OCR 引擎", installedPackController.FormatSelectionOcrExtractedMessage(10), StringComparison.Ordinal);
            installedPackController.NotifyChineseOnlyGuidanceAfterOcr(OcrStatus.Success);
            Assert.Empty(balloons);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task DownloadingState_ShowsProgressCancelActionBlocksReentrancyAndCancelsCleanly()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string packDir = Path.Combine(tempDir, "ocr-packs", OcrPackLocator.DefaultPackId);
            OcrPackLocator locator = new(packDir);
            using OcrEngineRouter router = new(
                new StubOcrService(available: true),
                new StubOcrService(available: false),
                OcrEngineMode.Auto);

            TaskCompletionSource<bool> requestEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using HttpClient httpClient = new(new BlockingHttpHandler(requestEntered));
            OcrPackManager manager = new(CreateMinimalManifest(), locator, httpClient);
            List<(string Title, string Message, TrayBalloonIcon Icon)> balloons = [];

            using OcrTrayController controller = new(
                router,
                locator,
                manager,
                persistEngineMode: _ => { },
                isSystemChineseOnlyProvider: () => false,
                showBalloonTip: (t, m, i) => balloons.Add((t, m, i)));

            Task downloadTask = controller.StartDownloadOrRepairAsync();
            await requestEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(OcrPackActivityKind.Downloading, controller.CurrentActivity);

            // 并发重入点击必须直接忽略
            Task duplicateTask = controller.StartDownloadOrRepairAsync();
            Assert.True(duplicateTask.IsCompletedSuccessfully);

            TrayMenuItem busyMenu = controller.BuildTrayMenuItem();
            Assert.Contains("正在下载 PP-OCRv6 Tiny", busyMenu.Children[0].Text, StringComparison.Ordinal);
            TrayMenuItem cancelItem = Assert.Single(busyMenu.Children, i => i.Text.Contains("取消下载 PP-OCRv6 Tiny", StringComparison.Ordinal));
            Assert.DoesNotContain(busyMenu.Children, i => i.Text == OcrTrayController.ManagePacksSubMenuTitle);

            // 触发取消并等待清理完毕
            cancelItem.OnClick!.Invoke();
            await downloadTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(OcrPackActivityKind.None, controller.CurrentActivity);
            Assert.Contains(balloons, b => b.Title.Contains("已取消下载", StringComparison.Ordinal));

            string formattedV6 = OcrTrayController.FormatStatusText(
                OcrPackActivityKind.Downloading,
                new OcrPackTransferProgress(1, 5, 48, 100, "PP-OCRv6_rec_tiny.onnx"),
                OcrEngineMode.Auto,
                activePackReady: false,
                activityPackDisplayName: "PP-OCRv6 Tiny");
            Assert.Equal("正在下载 PP-OCRv6 Tiny (48% · 2/5)...", formattedV6);

            string formattedV5 = OcrTrayController.FormatStatusText(
                OcrPackActivityKind.Downloading,
                new OcrPackTransferProgress(1, 4, 54, 100, "ch_PP-OCRv5_rec_mobile.onnx"),
                OcrEngineMode.Auto,
                activePackReady: false,
                activityPackDisplayName: "PP-OCRv5 Mobile");
            Assert.Equal("正在下载 PP-OCRv5 Mobile (54% · 2/4)...", formattedV5);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static OcrPackDescriptor CreateMinimalManifest()
    {
        byte[] content = "stub"u8.ToArray();
        string hash = OcrPackHashHelper.ComputeSha256Hex(content);
        return new OcrPackDescriptor(
            "v6-tiny",
            "PP-OCRv6 Tiny",
            [new OcrPackFileEntry(OcrPackLocator.DictFileName, content.Length, hash, [new Uri("https://local.test/dict.txt")])]);
    }

    private static void CreateValidPackFiles(string packDir)
    {
        Directory.CreateDirectory(packDir);
        foreach (string name in new[]
        {
            OcrPackLocator.OnnxRuntimeFileName, OcrPackLocator.DetModelFileName,
            OcrPackLocator.RecModelFileName, OcrPackLocator.DictFileName, OcrPackLocator.ClsModelFileName
        })
        {
            File.WriteAllBytes(Path.Combine(packDir, name), [1, 2, 3, 4]);
        }
    }

    private static string CreateTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_TrayOcr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) { Directory.Delete(path, recursive: true); } }
        catch { }
    }

    private sealed class StubOcrService(bool available) : IOcrService
    {
        public OcrAvailability GetAvailability() => new(available, available ? "zh-Hans" : null);

        public Task<OcrRecognitionResult> RecognizeAsync(OcrImageInput image, CancellationToken cancellationToken = default)
        {
            PixelRect rect = new(0, 0, image.Width, image.Height);
            return Task.FromResult(OcrRecognitionResult.Success("zh-Hans", [new OcrLine("ok", [new OcrWord("ok", rect)], rect)]));
        }
    }

    private sealed class StaticBytesHttpHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
    }

    private sealed class BlockingHttpHandler(TaskCompletionSource<bool> entered) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            entered.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
