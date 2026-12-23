using System.Diagnostics;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// V1.4 Phase 2 贴图工作台快照托盘菜单、手动存取与启动/退出生命周期联动（隐私默认安全：关闭自动保存时退出绝不写盘）。
/// </summary>
public partial class App
{
    private PinWorkspaceSnapshotStore? _pinWorkspaceSnapshotStore;
    private int _pinWorkspacePersistedForShutdown;

    private void InitializePinWorkspaceSubsystem()
    {
        _pinWorkspaceSnapshotStore = new PinWorkspaceSnapshotStore();
    }

    private void ScheduleAutoRestorePinWorkspaceIfEnabled()
    {
        if (!_appConfig.Pin.AutoSaveWorkspaceOnExit ||
            _pinWorkspaceSnapshotStore is null ||
            !_pinWorkspaceSnapshotStore.HasValidSnapshot())
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try
            {
                int restored = TryAutoRestoreWorkspace(
                    _appConfig.Pin.AutoSaveWorkspaceOnExit,
                    _pinWindowManager,
                    _pinWorkspaceSnapshotStore);

                if (restored > 0)
                {
                    _trayIcon?.ShowBalloonTip(
                        "贴图工作台已恢复",
                        $"已自动恢复 {restored} 张贴图。",
                        TrayBalloonIcon.Info);
                }
            }
            catch (Exception ex)
            {
                HandleBackgroundCallbackError(ex);
            }
        });
    }

    private void PersistPinWorkspaceBeforeShutdownOnce()
    {
        try
        {
            _ = PersistWorkspaceBeforeShutdownOnce(
                ref _pinWorkspacePersistedForShutdown,
                _appConfig.Pin.AutoSaveWorkspaceOnExit,
                _pinWindowManager,
                _pinWorkspaceSnapshotStore);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PinWorkspace] Auto-save on exit failed: {ex}");
        }
    }

    internal static bool PersistWorkspaceBeforeShutdownOnce(
        ref int persistedFlag,
        bool autoSaveEnabled,
        PinWindowManager? manager,
        PinWorkspaceSnapshotStore? store)
    {
        if (Interlocked.Exchange(ref persistedFlag, 1) != 0)
        {
            return false;
        }

        PersistWorkspaceOnExit(autoSaveEnabled, manager, store);
        return true;
    }

    internal static void PersistWorkspaceOnExit(
        bool autoSaveEnabled,
        PinWindowManager? manager,
        PinWorkspaceSnapshotStore? store)
    {
        if (!autoSaveEnabled || manager is null || store is null)
        {
            return;
        }

        if (manager.ActiveCount > 0)
        {
            PinWorkspaceSnapshot snapshot = manager.ExportWorkspaceSnapshot();
            _ = store.Save(snapshot);
        }
        else
        {
            store.ClearSnapshot();
        }
    }

    internal static int TryAutoRestoreWorkspace(
        bool autoSaveEnabled,
        PinWindowManager? manager,
        PinWorkspaceSnapshotStore? store)
    {
        if (!autoSaveEnabled || manager is null || store is null || !store.HasValidSnapshot())
        {
            return 0;
        }

        PinWorkspaceSnapshotLoadResult loaded = store.Load();
        if (!loaded.HasItems || loaded.Snapshot is null)
        {
            return 0;
        }

        return manager.RestoreFromWorkspaceSnapshot(loaded.Snapshot);
    }

    private TrayMenuItem BuildPinWorkspaceTrayMenuItem()
    {
        int activePins = _pinWindowManager?.ActiveCount ?? 0;
        int snapshotCount = _pinWorkspaceSnapshotStore?.GetSnapshotItemCount() ?? 0;
        bool autoSaveOnExit = _appConfig.Pin.AutoSaveWorkspaceOnExit;

        return CreatePinWorkspaceTrayMenuItem(
            activePins,
            snapshotCount,
            autoSaveOnExit,
            onSaveWorkspace: SaveCurrentPinWorkspace,
            onRestoreWorkspace: RestoreSavedPinWorkspace,
            onClearWorkspaceSnapshot: ClearSavedPinWorkspace,
            onToggleAutoSaveOnExit: ToggleAutoSaveWorkspaceOnExit);
    }

    internal static TrayMenuItem CreatePinWorkspaceTrayMenuItem(
        int activePinCount,
        int savedSnapshotItemCount,
        bool autoSaveWorkspaceOnExit,
        Action onSaveWorkspace,
        Action onRestoreWorkspace,
        Action onClearWorkspaceSnapshot,
        Action onToggleAutoSaveOnExit)
    {
        ArgumentNullException.ThrowIfNull(onSaveWorkspace);
        ArgumentNullException.ThrowIfNull(onRestoreWorkspace);
        ArgumentNullException.ThrowIfNull(onClearWorkspaceSnapshot);
        ArgumentNullException.ThrowIfNull(onToggleAutoSaveOnExit);

        string saveLabel = activePinCount > 0
            ? $"保存当前贴图工作台 ({activePinCount})"
            : "保存当前贴图工作台";
        string restoreLabel = savedSnapshotItemCount > 0
            ? $"恢复上次贴图工作台 ({savedSnapshotItemCount} 张)"
            : "恢复上次贴图工作台 (无快照)";

        List<TrayMenuItem> items =
        [
            TrayMenuItem.Command(saveLabel, onSaveWorkspace, isEnabled: activePinCount > 0, iconKey: "IconSaveGeometry"),
            TrayMenuItem.Command(restoreLabel, onRestoreWorkspace, isEnabled: savedSnapshotItemCount > 0, iconKey: "IconRotate90Geometry"),
            TrayMenuItem.Command("清除贴图工作台快照", onClearWorkspaceSnapshot, isEnabled: savedSnapshotItemCount > 0, iconKey: "IconTrashGeometry", isDanger: true),
            TrayMenuItem.Separator(),
            TrayMenuItem.Command(
                "退出时自动保存贴图工作台",
                onToggleAutoSaveOnExit,
                isChecked: autoSaveWorkspaceOnExit)
        ];

        string menuTitle = activePinCount > 0
            ? $"贴图工作台 ({activePinCount})"
            : "贴图工作台";

        return TrayMenuItem.SubMenu(menuTitle, items, iconKey: "IconWorkspaceLayersGeometry");
    }

    private void SaveCurrentPinWorkspace()
    {
        if (IsActiveCaptureOrScrollingSession() ||
            _pinWindowManager is null ||
            _pinWorkspaceSnapshotStore is null ||
            _pinWindowManager.ActiveCount == 0)
        {
            return;
        }

        try
        {
            PinWorkspaceSnapshot snapshot = _pinWindowManager.ExportWorkspaceSnapshot();
            PinWorkspaceSnapshotSaveResult result = _pinWorkspaceSnapshotStore.Save(snapshot);
            if (!result.Succeeded)
            {
                _trayIcon?.ShowBalloonTip(
                    "贴图工作台保存失败",
                    result.WarningMessage ?? "无法写入贴图工作台快照。",
                    TrayBalloonIcon.Warning);
                return;
            }

            string message = !string.IsNullOrWhiteSpace(result.WarningMessage)
                ? result.WarningMessage
                : $"已保存 {result.SavedCount} 张贴图状态快照。";
            _trayIcon?.ShowBalloonTip("贴图工作台已保存", message, TrayBalloonIcon.Info);
            NotifySettingsWindowStateChanged();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("贴图工作台保存失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void RestoreSavedPinWorkspace()
    {
        if (IsActiveCaptureOrScrollingSession() ||
            _pinWindowManager is null ||
            _pinWorkspaceSnapshotStore is null)
        {
            return;
        }

        try
        {
            PinWorkspaceSnapshotLoadResult loaded = _pinWorkspaceSnapshotStore.Load();
            if (!loaded.HasItems || loaded.Snapshot is null)
            {
                _trayIcon?.ShowBalloonTip(
                    "无可恢复的贴图快照",
                    loaded.WarningMessage ?? "当前磁盘中不存在有效的贴图工作台快照。",
                    TrayBalloonIcon.Info);
                return;
            }

            int restored = _pinWindowManager.RestoreFromWorkspaceSnapshot(loaded.Snapshot);
            string message = loaded.SkippedItemCount > 0
                ? $"已恢复 {restored} 张贴图，已跳过 {loaded.SkippedItemCount} 张缺失或损坏条目。"
                : $"已恢复 {restored} 张贴图。";
            _trayIcon?.ShowBalloonTip("贴图工作台已恢复", message, TrayBalloonIcon.Info);
            NotifySettingsWindowStateChanged();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("贴图工作台恢复失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private void ClearSavedPinWorkspace()
    {
        if (_pinWorkspaceSnapshotStore is null)
        {
            return;
        }

        try
        {
            _pinWorkspaceSnapshotStore.ClearSnapshot();
            _trayIcon?.ShowBalloonTip(
                "贴图工作台快照已清除",
                "已安全删除本地保存的贴图工作台快照文件。",
                TrayBalloonIcon.Info);
            NotifySettingsWindowStateChanged();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("清除快照失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }

    private void ToggleAutoSaveWorkspaceOnExit()
    {
        bool nextEnabled = !_appConfig.Pin.AutoSaveWorkspaceOnExit;
        PersistConfigMutation(config => config with
        {
            Pin = (config.Pin with { AutoSaveWorkspaceOnExit = nextEnabled }).Normalize()
        });

        string message = nextEnabled
            ? "已开启：退出时自动保存当前贴图，下次启动自动恢复。"
            : "已关闭：退出时不会自动保存贴图快照。";
        _trayIcon?.ShowBalloonTip("贴图工作台设置已更新", message, TrayBalloonIcon.Info);
        NotifySettingsWindowStateChanged();
    }
}
