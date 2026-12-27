using System.Diagnostics;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// V1.4 Phase 1 活贴图全局热键（Shift+F3 显隐、Alt+F3 解除穿透）与托盘动态菜单、连拍队列批量入队编排。
/// </summary>
public partial class App
{
    private IDisposable? _togglePinVisibilityHotkeyRegistration;
    private IDisposable? _disablePinClickThroughHotkeyRegistration;
    private HotkeyBindState _togglePinVisibilityHotkeyState = HotkeyBindState.Unbound;
    private HotkeyBindState _disablePinClickThroughHotkeyState = HotkeyBindState.Unbound;

    private void TryBindLivePinHotkeys(HotkeyRegistrationMode registrationMode)
    {
        _ = TryBindTogglePinVisibilityHotkey(registrationMode);
        _ = TryBindDisablePinClickThroughHotkey(registrationMode);
    }

    private bool TryBindTogglePinVisibilityHotkey(
        HotkeyRegistrationMode registrationMode = HotkeyRegistrationMode.Manual)
    {
        return TryBindOptionalLivePinHotkey(
            HotkeyBinding.DefaultTogglePinVisibilityShiftF3,
            OnToggleAllPinsVisibilityHotkeyTriggered,
            registrationMode,
            ref _togglePinVisibilityHotkeyRegistration,
            ref _togglePinVisibilityHotkeyState);
    }

    private bool TryBindDisablePinClickThroughHotkey(
        HotkeyRegistrationMode registrationMode = HotkeyRegistrationMode.Manual)
    {
        return TryBindOptionalLivePinHotkey(
            HotkeyBinding.DefaultDisablePinClickThroughAltF3,
            OnDisableAllPinClickThroughHotkeyTriggered,
            registrationMode,
            ref _disablePinClickThroughHotkeyRegistration,
            ref _disablePinClickThroughHotkeyState);
    }

    private bool TryBindOptionalLivePinHotkey(
        HotkeyBinding binding,
        Action callback,
        HotkeyRegistrationMode registrationMode,
        ref IDisposable? registrationField,
        ref HotkeyBindState stateField)
    {
        if (_hotkeyService is null)
        {
            return false;
        }

        if (stateField.IsRegistered && registrationField is not null)
        {
            return true;
        }

        registrationField?.Dispose();
        registrationField = null;
        stateField = HotkeyBindState.Unbound;

        try
        {
            registrationField = RegisterHotkeyWithMode(
                binding.Modifiers,
                binding.VirtualKey,
                binding.DisplayName,
                callback,
                registrationMode);
            stateField = HotkeyBindState.Bound;
            return true;
        }
        catch (HotkeyRegistrationException ex)
        {
            // 非致命辅助热键：冲突时优雅降级不阻断启动，托盘菜单仍提供 100% 等效兜底入口。
            stateField = HotkeyBindState.Failed(ex.IsConflict, ex.NativeErrorCode);
            Debug.WriteLine(
                $"[Hotkey] Optional live-pin hotkey '{binding.DisplayName}' degraded (Conflict={ex.IsConflict}, Win32Error={ex.NativeErrorCode}).");
            return false;
        }
    }

    private void DisposeLivePinHotkeys()
    {
        _togglePinVisibilityHotkeyRegistration?.Dispose();
        _togglePinVisibilityHotkeyRegistration = null;
        _togglePinVisibilityHotkeyState = HotkeyBindState.Unbound;

        _disablePinClickThroughHotkeyRegistration?.Dispose();
        _disablePinClickThroughHotkeyRegistration = null;
        _disablePinClickThroughHotkeyState = HotkeyBindState.Unbound;
    }

    internal static bool IsLivePinGlobalActionBlockedByActiveSession(
        bool isOverlaySessionActive,
        bool isScrollingSessionActive,
        bool isRecordingSessionActive = false)
    {
        return isOverlaySessionActive || isScrollingSessionActive || isRecordingSessionActive;
    }

    private bool IsActiveCaptureOrScrollingSession()
    {
        return IsLivePinGlobalActionBlockedByActiveSession(
            _overlayCoordinator is { IsSessionActive: true },
            _scrollingCaptureCoordinator is { IsSessionActive: true },
            IsAnyRecordingSessionActive);
    }

    private void OnToggleAllPinsVisibilityHotkeyTriggered()
    {
        if (TryForwardRecordedGlobalHotkey(HotkeyBinding.DefaultTogglePinVisibilityShiftF3))
        {
            return;
        }

        OnToggleAllPinsVisibilityRequested();
    }

    private void OnDisableAllPinClickThroughHotkeyTriggered()
    {
        if (TryForwardRecordedGlobalHotkey(HotkeyBinding.DefaultDisablePinClickThroughAltF3))
        {
            return;
        }

        OnDisableAllPinClickThroughRequested();
    }

    private void OnToggleAllPinsVisibilityRequested()
    {
        if (IsActiveCaptureOrScrollingSession() ||
            _pinWindowManager is null ||
            _pinWindowManager.ActiveCount == 0)
        {
            return;
        }

        try
        {
            _ = _pinWindowManager.ToggleAllVisibility();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
        }
    }

    private void OnDisableAllPinClickThroughRequested()
    {
        if (IsActiveCaptureOrScrollingSession() ||
            _pinWindowManager is null ||
            _pinWindowManager.ClickThroughCount == 0)
        {
            return;
        }

        try
        {
            _ = _pinWindowManager.DisableAllClickThrough();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
        }
    }

    private void OnDockAllPinsRequested()
    {
        if (IsActiveCaptureOrScrollingSession() ||
            _pinWindowManager is null ||
            _pinWindowManager.ActiveCount == 0)
        {
            return;
        }

        try
        {
            _ = _pinWindowManager.DockAllToNearestOuterEdge();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
        }
    }

    private void OnUndockAllPinsRequested()
    {
        if (IsActiveCaptureOrScrollingSession() ||
            _pinWindowManager is null ||
            _pinWindowManager.DockedCount == 0)
        {
            return;
        }

        try
        {
            _ = _pinWindowManager.UndockAll();
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
        }
    }

    private bool TryEnqueuePinImage(CapturedImage image)
    {
        return TryEnqueuePinImageWithContext(image, context: null);
    }

    private bool TryEnqueuePinImageWithContext(CapturedImage image, PinQueueEnqueueContext? context)
    {
        if (_queueDockManager is null)
        {
            return false;
        }

        if (_queueDockManager.TryEnqueue(image, out StagingQueueItem? item) && item is not null)
        {
            RecordQueueItemHistoryMetadata(
                item.Id,
                context?.SourceWindowTitle,
                context?.SourceProcessName,
                context?.RedactionCount ?? 0,
                context?.HistoryBinding,
                additionalSources: context?.AdditionalSources);
            return true;
        }

        _trayIcon?.ShowBalloonTip(
            "连拍队列已满",
            $"当前队列已达上限（{_queueDockManager.MaxItems} 张），请先在悬浮队列胶囊中交付或清空后再继续入队。",
            TrayBalloonIcon.Warning);
        return false;
    }

    private void EnqueueAllPinsToQueue()
    {
        if (_pinWindowManager is null || _queueDockManager is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<PinQueueSnapshotItem> snapshots = _pinWindowManager.GetSnapshotItemsForQueue();
            if (snapshots.Count == 0)
            {
                return;
            }

            int enqueued = 0;
            for (int i = 0; i < snapshots.Count; i++)
            {
                PinQueueSnapshotItem snapshot = snapshots[i];
                if (_queueDockManager.TryEnqueue(snapshot.Image, out StagingQueueItem? item) && item is not null)
                {
                    RecordQueueItemHistoryMetadata(
                        item.Id,
                        snapshot.Context.SourceWindowTitle,
                        snapshot.Context.SourceProcessName,
                        snapshot.Context.RedactionCount,
                        snapshot.Context.HistoryBinding,
                        additionalSources: snapshot.Context.AdditionalSources);
                    enqueued++;
                }
                else
                {
                    break;
                }
            }

            if (_queueDockManager.QueueCount > 0 && !_queueDockManager.IsDockVisible)
            {
                _queueDockManager.ShowAndRecenterDock();
            }

            if (enqueued < snapshots.Count)
            {
                _trayIcon?.ShowBalloonTip(
                    "连拍队列已满",
                    $"已将 {enqueued}/{snapshots.Count} 张贴图加入队列，当前队列已达上限（{_queueDockManager.MaxItems} 张）。",
                    TrayBalloonIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            _trayIcon?.ShowBalloonTip("批量入队失败", ex.Message, TrayBalloonIcon.Error);
        }
    }

    private List<TrayMenuItem> BuildLivePinTrayMenuItems()
    {
        int activePins = _pinWindowManager?.ActiveCount ?? 0;
        int clickThroughCount = _pinWindowManager?.ClickThroughCount ?? 0;
        int dockedCount = _pinWindowManager?.DockedCount ?? 0;
        bool areAllHidden = _pinWindowManager?.AreAllHidden ?? false;

        return CreateLivePinTrayMenuItems(
            activePins,
            clickThroughCount,
            dockedCount,
            areAllHidden,
            onToggleVisibility: OnToggleAllPinsVisibilityRequested,
            onDisableAllClickThrough: OnDisableAllPinClickThroughRequested,
            onDockAllPins: OnDockAllPinsRequested,
            onUndockAllPins: OnUndockAllPinsRequested,
            onEnqueueAllPins: EnqueueAllPinsToQueue,
            onCloseAllPins: () => _pinWindowManager?.CloseAll());
    }

    internal static List<TrayMenuItem> CreateLivePinTrayMenuItems(
        int activePinCount,
        int clickThroughCount,
        int dockedPinCount,
        bool areAllHidden,
        Action onToggleVisibility,
        Action onDisableAllClickThrough,
        Action onDockAllPins,
        Action onUndockAllPins,
        Action onEnqueueAllPins,
        Action onCloseAllPins)
    {
        ArgumentNullException.ThrowIfNull(onToggleVisibility);
        ArgumentNullException.ThrowIfNull(onDisableAllClickThrough);
        ArgumentNullException.ThrowIfNull(onDockAllPins);
        ArgumentNullException.ThrowIfNull(onUndockAllPins);
        ArgumentNullException.ThrowIfNull(onEnqueueAllPins);
        ArgumentNullException.ThrowIfNull(onCloseAllPins);

        if (activePinCount <= 0)
        {
            return [];
        }

        int clampedDocked = Math.Clamp(dockedPinCount, 0, activePinCount);
        int undockedCount = activePinCount - clampedDocked;

        string toggleKey = HotkeyBinding.DefaultTogglePinVisibilityShiftF3.DisplayName;
        string disableKey = HotkeyBinding.DefaultDisablePinClickThroughAltF3.DisplayName;

        string visibilityLabel = areAllHidden
            ? $"显示全部贴图 ({activePinCount})"
            : $"隐藏全部贴图 ({activePinCount})";

        List<TrayMenuItem> items =
        [
            TrayMenuItem.Command(
                visibilityLabel,
                onToggleVisibility,
                iconKey: areAllHidden ? "IconEyeGeometry" : "IconEyeOffGeometry",
                shortcutText: toggleKey)
        ];

        if (clickThroughCount > 0)
        {
            items.Add(TrayMenuItem.Command(
                $"解除全部贴图穿透 ({clickThroughCount})",
                onDisableAllClickThrough,
                iconKey: "IconClickThroughGeometry",
                shortcutText: disableKey));
        }

        if (undockedCount > 0)
        {
            items.Add(TrayMenuItem.Command(
                $"全部贴边收纳 ({undockedCount})",
                onDockAllPins,
                iconKey: "IconDockRightGeometry"));
        }

        if (clampedDocked > 0)
        {
            items.Add(TrayMenuItem.Command(
                $"全部展开贴边 ({clampedDocked})",
                onUndockAllPins,
                iconKey: "IconUndockGeometry"));
        }

        items.Add(TrayMenuItem.Command(
            $"全部贴图打包入队 ({activePinCount} 张)",
            onEnqueueAllPins,
            iconKey: "IconEnqueueGeometry"));
        items.Add(TrayMenuItem.Command(
            $"关闭全部贴图 ({activePinCount})",
            onCloseAllPins,
            iconKey: "IconCloseAllGeometry",
            isDanger: true));
        return items;
    }
}
