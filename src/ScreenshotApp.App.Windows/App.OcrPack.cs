using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Microsoft.Win32;
using ScreenshotApp.App.Windows.Ocr;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// 离线 OCR 双轨引擎初始化、高精度多语离线包管理器与托盘菜单接线（从 App.xaml.cs 独立拆分）。
/// </summary>
public partial class App
{
    private OcrPackLocator? _ocrPackLocator;
    private HttpClient? _ocrPackHttpClient;
    private OcrPackManager? _ocrPackManager;
    private OcrTrayController? _ocrTrayController;

    private void InitializeOcrSubsystem()
    {
        _ocrPackLocator = OcrPackLocator.CreateForRoot(officialPacks: OcrPackCatalog.OfficialPacks);
        string initialActivePackId = ResolveInitialActivePackId(_ocrPackLocator, _appConfig.Ocr.ActivePackId);

        OutOfProcessOcrOptions workerOptions = new()
        {
            PackLocator = _ocrPackLocator,
            ActivePackId = initialActivePackId,
            WorkerIdleTimeout = _appConfig.Ocr.GetWorkerIdleTimeout()
        };

        _ocrService = OcrEngineRouter.CreateDefault(_appConfig.Ocr.EngineMode, workerOptions);
        _ocrPackHttpClient = CreateOcrPackHttpClient();
        _ocrPackManager = new OcrPackManager(
            OcrPackCatalog.Default,
            _ocrPackLocator,
            _ocrPackHttpClient,
            stopActiveWorkerAsync: ct => _ocrService?.StopActiveWorkerAsync(ct) ?? Task.CompletedTask);

        _ocrTrayController = new OcrTrayController(
            _ocrService,
            _ocrPackLocator,
            _ocrPackManager,
            persistEngineMode: PersistOcrEngineModeChange,
            isSystemChineseOnlyProvider: () => _ocrService?.IsSystemOcrChineseOnly == true,
            showBalloonTip: ShowTrayBalloonSafe,
            pickLocalDirectory: PickOcrPackLocalDirectory,
            onBackgroundError: HandleBackgroundCallbackError,
            dispatchToUi: DispatchAsyncToUi,
            persistActivePackId: PersistOcrActivePackIdChange,
            openPacksDirectory: OpenOcrPacksDirectory);
    }

    private static string ResolveInitialActivePackId(OcrPackLocator locator, string configuredPackId)
    {
        if (locator.InspectPack(configuredPackId).IsReady)
        {
            return configuredPackId;
        }

        IReadOnlyList<OcrDiscoveredPack> allPacks = locator.DiscoverAllPacks();
        for (int i = 0; i < allPacks.Count; i++)
        {
            if (allPacks[i].Status.IsReady)
            {
                return allPacks[i].Descriptor.PackId;
            }
        }

        return configuredPackId;
    }

    private TrayMenuItem BuildOcrTrayMenuItem()
    {
        if (_ocrTrayController is not null)
        {
            return _ocrTrayController.BuildTrayMenuItem();
        }

        return TrayMenuItem.SubMenu(
            "离线 OCR 引擎",
            [TrayMenuItem.Command("状态：离线 OCR 服务未初始化", static () => { }, isEnabled: false)],
            iconKey: "IconExtractTextGeometry");
    }

    private void DisposeOcrPackSubsystem()
    {
        _ocrTrayController?.Dispose();
        _ocrTrayController = null;

        if (_ocrPackHttpClient is not null)
        {
            try
            {
                _ocrPackHttpClient.CancelPendingRequests();
            }
            catch
            {
            }

            _ocrPackHttpClient.Dispose();
            _ocrPackHttpClient = null;
        }

        _ocrPackManager = null;
        _ocrPackLocator = null;
    }

    private string FormatSelectionOcrExtractedTrayMessage(int characterCount)
    {
        return _ocrTrayController?.FormatSelectionOcrExtractedMessage(characterCount)
            ?? SensitiveRedactionSummaryFormatter.FormatSelectionTextCopiedTrayMessage(characterCount);
    }

    private void OnOverlaySmartRedactionOcrCompleted(OcrStatus completedStatus)
    {
        _ocrTrayController?.NotifyChineseOnlyGuidanceAfterOcr(completedStatus);
    }

    private void OnPinOcrCompleted(OcrRecognitionResult result)
    {
        _ocrTrayController?.NotifyChineseOnlyGuidanceAfterOcr(result.Status);
    }

    private void ShowTrayBalloonSafe(string title, string message, TrayBalloonIcon icon)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            _trayIcon?.ShowBalloonTip(title, message, icon);
            return;
        }

        _ = Dispatcher.BeginInvoke(() => _trayIcon?.ShowBalloonTip(title, message, icon));
    }

    private bool DispatchAsyncToUi(Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return false;
        }

        _ = Dispatcher.BeginInvoke(action);
        return true;
    }

    private void OpenOcrPacksDirectory()
    {
        try
        {
            string directory = _ocrPackLocator?.PacksCollectionDirectory
                ?? Path.Combine(OcrPackLocator.GetDefaultPacksRootDirectory(), OcrPackLocator.PacksFolderName);
            Directory.CreateDirectory(directory);

            _ = Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            ShowTrayBalloonSafe("打开语言包目录失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }

    private static string? PickOcrPackLocalDirectory()
    {
        OpenFolderDialog dialog = new()
        {
            Title = "选择包含高精度离线 OCR 模型包文件的本地目录",
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private static HttpClient CreateOcrPackHttpClient()
    {
        HttpClientHandler handler = new()
        {
            AllowAutoRedirect = true
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
    }
}
