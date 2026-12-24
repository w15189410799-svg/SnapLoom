using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Ocr;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows.Ocr;

internal sealed partial class OcrTrayController
{
    public Task StartDownloadOrRepairAsync()
    {
        return StartDownloadOrRepairAsync(OcrPackLocator.DefaultPackId);
    }

    public Task StartDownloadOrRepairAsync(string packId)
    {
        string targetPackId = string.IsNullOrWhiteSpace(packId) ? OcrPackLocator.DefaultPackId : packId.Trim();
        OcrPackStatus currentStatus = _packLocator.InspectPack(targetPackId);
        bool wasAlreadyInstalled = currentStatus.IsReady;
        string displayName = ResolvePackDisplayName(targetPackId);

        if (!TryBeginActivity(OcrPackActivityKind.Downloading, displayName, out CancellationTokenSource? cts))
        {
            return Task.CompletedTask;
        }

        NotifyBalloon(
            wasAlreadyInstalled ? $"正在校验 {displayName}" : $"开始下载 {displayName}",
            wasAlreadyInstalled
                ? $"正在检查 {displayName} 全部文件的 SHA-256 完整性..."
                : $"正在后台下载 {displayName}，完成后将自动校验并启用。",
            TrayBalloonIcon.Info);

        return RunActivityAsync(
            cts!,
            async token =>
            {
                IProgress<OcrPackTransferProgress> progress = new SyncActivityProgress(this, cts!);
                OcrPackOperationResult result = await _packManager
                    .InstallFromRemoteAsync(targetPackId, progress, token)
                    .ConfigureAwait(false);

                if (result.Cancelled)
                {
                    NotifyBalloon("已取消下载", $"已取消下载 {displayName} 并清理临时文件。", TrayBalloonIcon.Info);
                }
                else if (!result.Succeeded)
                {
                    NotifyBalloon(
                        wasAlreadyInstalled ? $"{displayName} 校验/修复失败" : $"{displayName} 下载失败",
                        result.ErrorMessage ?? "下载或 SHA-256 校验失败，未影响当前 OCR。",
                        TrayBalloonIcon.Warning);
                }
                else if (wasAlreadyInstalled && result.DownloadedFileCount == 0)
                {
                    NotifyBalloon(
                        $"{displayName} 校验通过",
                        $"全部 {result.ReusedFileCount} 个文件 SHA-256 校验完整，无需重新下载。",
                        TrayBalloonIcon.Info);
                }
                else if (wasAlreadyInstalled)
                {
                    NotifyBalloon(
                        $"{displayName} 修复完成",
                        $"已修复 {result.DownloadedFileCount} 个文件并通过 SHA-256 校验，已即时生效。",
                        TrayBalloonIcon.Info);
                }
                else
                {
                    _ = _router.SetActivePack(targetPackId);
                    _persistActivePackId?.Invoke(targetPackId);
                    NotifyBalloon(
                        $"{displayName} 安装完成",
                        $"全部文件已通过 SHA-256 校验，已自动切换并启用 {displayName}。",
                        TrayBalloonIcon.Info);
                }
            });
    }

    public Task StartImportFromDialogAsync()
    {
        if (_pickLocalDirectory is null || !TryBeginSelectingDirectory())
        {
            return Task.CompletedTask;
        }

        if (_dispatchToUi is null)
        {
            return RunSelectDirectoryAndImportCore();
        }

        TaskCompletionSource tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool dispatched;
        try
        {
            dispatched = _dispatchToUi(() =>
            {
                Task importTask = RunSelectDirectoryAndImportCore();
                _ = importTask.ContinueWith(
                    completed =>
                    {
                        if (completed.IsFaulted && completed.Exception is { } aggregate)
                        {
                            tcs.TrySetException(aggregate.Flatten().InnerException ?? aggregate);
                        }
                        else
                        {
                            tcs.TrySetResult();
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            });
        }
        catch
        {
            ReleaseSelectingDirectory();
            throw;
        }

        if (!dispatched)
        {
            ReleaseSelectingDirectory();
            return Task.CompletedTask;
        }

        return tcs.Task;
    }

    public Task StartImportFromDirectoryAsync(string sourceDirectory)
    {
        if (!TryBeginActivity(OcrPackActivityKind.Importing, null, out CancellationTokenSource? cts))
        {
            return Task.CompletedTask;
        }

        return RunImportWithCtsAsync(sourceDirectory, cts!);
    }

    private Task RunSelectDirectoryAndImportCore()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            ReleaseSelectingDirectory();
            return Task.CompletedTask;
        }

        string? selectedDir;
        try
        {
            selectedDir = _pickLocalDirectory?.Invoke();
        }
        catch (Exception ex)
        {
            ReleaseSelectingDirectory();
            if (Volatile.Read(ref _disposed) == 0)
            {
                _onBackgroundError?.Invoke(ex);
                NotifyBalloon("本地离线包导入失败", ex.Message, TrayBalloonIcon.Warning);
            }

            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(selectedDir) ||
            !TryTransitionSelectingToImporting(out CancellationTokenSource? cts))
        {
            ReleaseSelectingDirectory();
            return Task.CompletedTask;
        }

        return RunImportWithCtsAsync(selectedDir, cts!);
    }

    private Task RunImportWithCtsAsync(string sourceDirectory, CancellationTokenSource cts)
    {
        return RunActivityAsync(
            cts,
            async token =>
            {
                IProgress<OcrPackTransferProgress> progress = new SyncActivityProgress(this, cts);
                OcrPackOperationResult result = await _packManager
                    .ImportFromDirectoryAsync(sourceDirectory, progress, token)
                    .ConfigureAwait(false);

                if (result.Succeeded)
                {
                    string importedPackId = !string.IsNullOrWhiteSpace(result.PackId)
                        ? result.PackId
                        : OcrPackLocator.DefaultPackId;
                    _ = _router.SetActivePack(importedPackId);
                    _persistActivePackId?.Invoke(importedPackId);
                    string displayName = ResolvePackDisplayName(importedPackId, forceRefresh: true);
                    NotifyBalloon(
                        "高精度离线包导入完成",
                        $"全部文件已通过 SHA-256 校验并安装，已启用 {displayName}。",
                        TrayBalloonIcon.Info);
                }
                else if (!result.Cancelled)
                {
                    NotifyBalloon(
                        "本地离线包导入失败",
                        result.ErrorMessage ?? "所选目录文件不完整或 SHA-256 校验失败。",
                        TrayBalloonIcon.Warning);
                }
            });
    }

    public Task StartUninstallAsync()
    {
        return StartUninstallPackAsync(_router.ActivePackId);
    }

    public Task StartUninstallPackAsync(string packId)
    {
        string targetPackId = string.IsNullOrWhiteSpace(packId) ? OcrPackLocator.DefaultPackId : packId.Trim();
        string displayName = ResolvePackDisplayName(targetPackId);
        if (!TryBeginActivity(OcrPackActivityKind.Uninstalling, displayName, out CancellationTokenSource? cts))
        {
            return Task.CompletedTask;
        }

        return RunActivityAsync(
            cts!,
            async token =>
            {
                bool wasActivePack = string.Equals(_router.ActivePackId, targetPackId, StringComparison.OrdinalIgnoreCase);
                OcrPackOperationResult result = await _packManager
                    .UninstallPackAsync(targetPackId, token)
                    .ConfigureAwait(false);

                if (result.Succeeded)
                {
                    HandleUninstallSucceeded(targetPackId, displayName, wasActivePack);
                }
                else if (!result.Cancelled)
                {
                    NotifyBalloon(
                        "卸载高精度离线包失败",
                        result.ErrorMessage ?? "离线包目录可能正被占用，请稍后重试。",
                        TrayBalloonIcon.Warning);
                }
            });
    }

    private void HandleUninstallSucceeded(string uninstalledPackId, string uninstalledDisplayName, bool wasActivePack)
    {
        IReadOnlyList<OcrDiscoveredPack> allPacks = GetDiscoveredPacksList(forceRefresh: true);
        List<OcrDiscoveredPack> remainingReady = GetReadyPacks(allPacks);

        if (remainingReady.Count > 0)
        {
            bool activeStillReady = FindReadyActivePack(allPacks, _router.ActivePackId) is not null;
            if (wasActivePack || !activeStillReady)
            {
                OcrDiscoveredPack nextPack = FindPackById(remainingReady, OcrPackLocator.DefaultPackId) ?? remainingReady[0];
                _ = _router.SetActivePack(nextPack.Descriptor.PackId);
                _persistActivePackId?.Invoke(nextPack.Descriptor.PackId);
                NotifyBalloon(
                    "已卸载高精度离线包",
                    $"已卸载 {uninstalledDisplayName}，已自动切换至 {FormatPackStatusBadge(nextPack.Descriptor)}。",
                    TrayBalloonIcon.Info);
            }
            else
            {
                NotifyBalloon(
                    "已卸载高精度离线包",
                    $"已卸载 {uninstalledDisplayName}（共享运行时已保留供其余语言包使用）。",
                    TrayBalloonIcon.Info);
            }

            return;
        }

        if (!string.Equals(_router.ActivePackId, OcrPackLocator.DefaultPackId, StringComparison.OrdinalIgnoreCase))
        {
            _ = _router.SetActivePack(OcrPackLocator.DefaultPackId);
            _persistActivePackId?.Invoke(OcrPackLocator.DefaultPackId);
        }

        bool switchedFromHighOnly = _router.Mode == OcrEngineMode.HighAccuracyOnnx;
        if (switchedFromHighOnly)
        {
            _router.Mode = OcrEngineMode.Auto;
            _persistEngineMode(OcrEngineMode.Auto);
        }

        string message = switchedFromHighOnly
            ? $"已卸载 {uninstalledDisplayName} 并释放全部离线包与运行时资源，引擎模式已自动切回「自动」并回退使用系统内置 OCR。"
            : $"已卸载 {uninstalledDisplayName} 并释放全部离线包与运行时资源，当前将回退使用系统内置 OCR。";
        NotifyBalloon("已卸载高精度离线包", message, TrayBalloonIcon.Info);
        _ = uninstalledPackId;
    }

    public void CancelActiveOperation()
    {
        CancellationTokenSource? cts;
        lock (_stateLock)
        {
            cts = _activeCts;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancelActiveOperation();
    }

    private bool TryBeginSelectingDirectory()
    {
        bool begun = false;
        lock (_stateLock)
        {
            if (Volatile.Read(ref _disposed) == 0 && _activityKind == OcrPackActivityKind.None)
            {
                _activityKind = OcrPackActivityKind.SelectingDirectory;
                _latestProgress = null;
                begun = true;
            }
        }

        if (begun)
        {
            NotifyStateChanged();
        }

        return begun;
    }

    private bool TryTransitionSelectingToImporting(out CancellationTokenSource? cts)
    {
        bool transitioned = false;
        lock (_stateLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || _activityKind != OcrPackActivityKind.SelectingDirectory)
            {
                cts = null;
            }
            else
            {
                cts = new CancellationTokenSource();
                _activityKind = OcrPackActivityKind.Importing;
                _latestProgress = null;
                _activeCts = cts;
                transitioned = true;
            }
        }

        if (transitioned)
        {
            NotifyStateChanged();
        }

        return transitioned;
    }

    private void ReleaseSelectingDirectory()
    {
        bool released = false;
        lock (_stateLock)
        {
            if (_activityKind == OcrPackActivityKind.SelectingDirectory)
            {
                _activityKind = OcrPackActivityKind.None;
                _latestProgress = null;
                released = true;
            }
        }

        if (released)
        {
            NotifyStateChanged();
        }
    }

    private bool TryBeginActivity(OcrPackActivityKind kind, string? packDisplayName, out CancellationTokenSource? cts)
    {
        bool begun = false;
        lock (_stateLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || _activityKind != OcrPackActivityKind.None)
            {
                cts = null;
            }
            else
            {
                cts = new CancellationTokenSource();
                _activityKind = kind;
                _activityPackDisplayName = packDisplayName;
                _latestProgress = null;
                _activeCts = cts;
                begun = true;
            }
        }

        if (begun)
        {
            NotifyStateChanged();
        }

        return begun;
    }

    private string ResolvePackDisplayName(string packId, bool forceRefresh = false)
    {
        OcrDiscoveredPack? matched = FindPackById(GetDiscoveredPacksList(forceRefresh), packId);
        return matched?.Descriptor.DisplayName ?? packId;
    }

    private async Task RunActivityAsync(CancellationTokenSource cts, Func<CancellationToken, Task> work)
    {
        try
        {
            await Task.Run(() => work(cts.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _onBackgroundError?.Invoke(ex);
                NotifyBalloon("高精度离线包操作失败", ex.Message, TrayBalloonIcon.Warning);
            }
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeCts, cts))
                {
                    _activeCts = null;
                    _activityKind = OcrPackActivityKind.None;
                    _activityPackDisplayName = null;
                    _latestProgress = null;
                }

                _cachedDiscoveredPacks = null;
            }

            cts.Dispose();
            NotifyStateChanged();
        }
    }

    internal bool TryReportProgressForOwner(CancellationTokenSource ownerCts, OcrPackTransferProgress progress)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        bool accepted = false;
        lock (_stateLock)
        {
            if (ReferenceEquals(_activeCts, ownerCts))
            {
                _latestProgress = progress;
                accepted = true;
            }
        }

        if (accepted)
        {
            NotifyStateChanged(isProgressTick: true);
        }

        return accepted;
    }

    private sealed class SyncActivityProgress(OcrTrayController owner, CancellationTokenSource ownerCts)
        : IProgress<OcrPackTransferProgress>
    {
        public void Report(OcrPackTransferProgress value)
        {
            _ = owner.TryReportProgressForOwner(ownerCts, value);
        }
    }
}
