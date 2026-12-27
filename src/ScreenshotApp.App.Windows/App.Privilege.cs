using System.Diagnostics;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Hotkeys;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

internal enum HotkeyRegistrationMode
{
    Manual,
    ColdStart,
    RestartHandoff
}

internal readonly record struct HotkeyBindState(bool IsRegistered, bool IsConflict, int LastNativeErrorCode)
{
    public static HotkeyBindState Bound => new(IsRegistered: true, IsConflict: false, LastNativeErrorCode: 0);

    public static HotkeyBindState Unbound => new(IsRegistered: false, IsConflict: false, LastNativeErrorCode: 0);

    public static HotkeyBindState Failed(bool isConflict, int nativeErrorCode)
    {
        return new HotkeyBindState(IsRegistered: false, IsConflict: isConflict, LastNativeErrorCode: nativeErrorCode);
    }
}

/// <summary>
/// 单实例互斥交接、UAC 提权/安全降权重启、热键重试可观测性与剪贴板贴图诊断提示（从 App.xaml.cs 按职责拆分）。
/// </summary>
public partial class App
{
    internal const int HandoffMutexWaitMaxMs = 5000;
    internal const int HandoffPollIntervalMs = 50;
    internal const int HandoffHotkeyRetryCount = 24;
    internal const int ColdStartHotkeyRetryCount = 4;

    private string[] _startupArgs = [];
    private bool _isProcessElevated;
    private bool _isRestartHandoff;
    private HotkeyBindState _captureHotkeyState = HotkeyBindState.Unbound;
    private HotkeyBindState _pinHotkeyState = HotkeyBindState.Unbound;

    private bool IsCaptureHotkeyRegistered => _captureHotkeyState.IsRegistered;

    private bool IsPinHotkeyRegistered => _pinHotkeyState.IsRegistered;

    private bool TryAcquireSingleInstanceMutex(string[] args)
    {
        _startupArgs = args ?? [];
        _isRestartHandoff = ProcessPrivilegeHelper.HasWaitForInstanceArgument(_startupArgs);
        _isProcessElevated = ProcessPrivilegeHelper.IsCurrentProcessElevated();

        Stopwatch sw = Stopwatch.StartNew();
        bool acquired = TryAcquireSingleInstanceMutexCore(
            _isRestartHandoff,
            HandoffMutexWaitMaxMs,
            HandoffPollIntervalMs,
            tryCreateOwnedMutex: static () =>
            {
                Mutex mutex = new(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
                if (createdNew)
                {
                    return mutex;
                }

                mutex.Dispose();
                return null;
            },
            sleepAction: Thread.Sleep,
            elapsedMillisecondsProvider: () => sw.ElapsedMilliseconds,
            out IDisposable? acquiredMutex);

        if (acquired && acquiredMutex is Mutex ownedMutex)
        {
            _singleInstanceMutex = ownedMutex;
            Debug.WriteLine(
                $"[Startup] Acquired single-instance mutex (Elevated={_isProcessElevated}, Handoff={_isRestartHandoff}, ElapsedMs={sw.ElapsedMilliseconds}).");
            return true;
        }

        acquiredMutex?.Dispose();
        Debug.WriteLine(
            $"[Startup] Single-instance mutex already held; exiting secondary instance (Elevated={_isProcessElevated}, Handoff={_isRestartHandoff}, ElapsedMs={sw.ElapsedMilliseconds}).");
        return false;
    }

    internal static bool TryAcquireSingleInstanceMutexCore(
        bool isRestartHandoff,
        int maxWaitMs,
        int pollIntervalMs,
        Func<IDisposable?> tryCreateOwnedMutex,
        Action<int> sleepAction,
        Func<long> elapsedMillisecondsProvider,
        out IDisposable? acquiredMutex)
    {
        ArgumentNullException.ThrowIfNull(tryCreateOwnedMutex);
        ArgumentNullException.ThrowIfNull(sleepAction);
        ArgumentNullException.ThrowIfNull(elapsedMillisecondsProvider);

        acquiredMutex = null;
        int effectiveMaxWaitMs = isRestartHandoff ? Math.Max(0, maxWaitMs) : 0;

        while (true)
        {
            try
            {
                IDisposable? handle = tryCreateOwnedMutex();
                if (handle is not null)
                {
                    acquiredMutex = handle;
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // 降权交接期间，旧管理员实例尚未释放高完整性命名互斥锁时允许按窗口期轮询等待；
                // 非交接普通二次启动遇到高完整性互斥锁时立即安全退出不崩溃。
                if (!isRestartHandoff)
                {
                    return false;
                }
            }

            if (elapsedMillisecondsProvider() >= effectiveMaxWaitMs)
            {
                return false;
            }

            sleepAction(pollIntervalMs);
        }
    }

    private TrayMenuItem BuildPrivilegeTrayMenuItem()
    {
        bool canRestartExecutable = ProcessPrivilegeHelper.IsSupportedExecutableForRestart(Environment.ProcessPath)
            && !IsAnyRecordingSessionActive;
        return CreatePrivilegeTrayMenuItem(
            _isProcessElevated,
            canRestartExecutable,
            RestartAsAdministrator,
            RestartAsStandardUser);
    }

    internal static TrayMenuItem CreatePrivilegeTrayMenuItem(
        bool isProcessElevated,
        bool canRestartExecutable,
        Action onRestartAsAdministrator,
        Action onRestartAsStandardUser)
    {
        if (isProcessElevated)
        {
            return TrayMenuItem.Command(
                "普通模式重启",
                onRestartAsStandardUser,
                isChecked: false,
                isEnabled: canRestartExecutable,
                iconKey: "IconShieldAdminGeometry");
        }

        return TrayMenuItem.Command(
            "管理员模式重启",
            onRestartAsAdministrator,
            isEnabled: canRestartExecutable,
            iconKey: "IconShieldAdminGeometry");
    }

    private void RestartAsAdministrator()
    {
        if (_isProcessElevated)
        {
            return;
        }

        if (IsAnyRecordingSessionActive)
        {
            ShowTrayBalloonSafe(
                IsAudioRecordingSessionActive ? "系统内录进行中，无法切换权限模式" : "录屏进行中，无法切换权限模式",
                IsAudioRecordingSessionActive
                    ? "请先停止或取消当前系统内录后再以管理员身份重启。"
                    : "请先停止或取消当前录屏后再以管理员身份重启。",
                TrayBalloonIcon.Info);
            return;
        }

        if (_overlayCoordinator is { IsSessionActive: true })
        {
            _overlayCoordinator.CancelSession();
        }

        if (!ProcessPrivilegeHelper.TryRestartElevated(
            Environment.ProcessPath,
            _startupArgs,
            out bool userCancelled,
            out string? errorMessage))
        {
            if (!userCancelled)
            {
                Debug.WriteLine($"[Privilege] Elevated restart failed: {errorMessage}");
                _trayIcon?.ShowBalloonTip(
                    "管理员重启失败",
                    errorMessage ?? "无法启动管理员权限实例。",
                    TrayBalloonIcon.Warning);
            }

            return;
        }

        // 新管理员实例已通过 UAC 拉起：在释放互斥锁前先原子落盘工作台快照，避免与新实例启动自动恢复竞态。
        Debug.WriteLine("[Privilege] Elevated instance launched; persisting workspace and releasing hotkeys/mutex for handoff.");
        PersistPinWorkspaceBeforeShutdownOnce();
        ReleaseHotkeysForHandoff();
        ReleaseSingleInstanceMutex();
        Shutdown(0);
    }

    private void RestartAsStandardUser()
    {
        if (!_isProcessElevated)
        {
            return;
        }

        if (IsAnyRecordingSessionActive)
        {
            ShowTrayBalloonSafe(
                IsAudioRecordingSessionActive ? "系统内录进行中，无法切换权限模式" : "录屏进行中，无法切换权限模式",
                IsAudioRecordingSessionActive
                    ? "请先停止或取消当前系统内录后再切换回普通模式。"
                    : "请先停止或取消当前录屏后再切换回普通模式。",
                TrayBalloonIcon.Info);
            return;
        }

        if (_overlayCoordinator is { IsSessionActive: true })
        {
            _overlayCoordinator.CancelSession();
        }

        if (!ProcessPrivilegeHelper.TryRestartUnelevated(
            Environment.ProcessPath,
            _startupArgs,
            out string? errorMessage))
        {
            Debug.WriteLine($"[Privilege] Unelevated downgrade restart failed: {errorMessage}");
            _trayIcon?.ShowBalloonTip(
                "切换普通模式失败",
                errorMessage ?? "无法启动普通权限实例。",
                TrayBalloonIcon.Warning);
            return;
        }

        // 新 Medium IL 普通权限实例已通过桌面 Explorer 令牌拉起：
        // 在释放高完整性互斥锁前先原子落盘工作台快照，避免与新实例启动自动恢复竞态。
        Debug.WriteLine("[Privilege] Unelevated instance launched; persisting workspace and releasing hotkeys/mutex for handoff.");
        PersistPinWorkspaceBeforeShutdownOnce();
        ReleaseHotkeysForHandoff();
        ReleaseSingleInstanceMutex();
        Shutdown(0);
    }

    private void ReleaseHotkeysForHandoff()
    {
        ReleaseHotkeysForHandoffCore(
            disposeCaptureHotkey: () =>
            {
                _activeHotkeyRegistration?.Dispose();
                _activeHotkeyRegistration = null;
                _captureHotkeyState = HotkeyBindState.Unbound;
            },
            disposePinHotkey: () =>
            {
                _pinHotkeyRegistration?.Dispose();
                _pinHotkeyRegistration = null;
                _pinHotkeyState = HotkeyBindState.Unbound;
            },
            disposeLivePinHotkeys: DisposeLivePinHotkeys,
            disposeHistoryHotkey: DisposeHistoryHotkey,
            disposeAudioRecordingHotkey: DisposeAudioRecordingHotkey);
    }

    internal static void ReleaseHotkeysForHandoffCore(
        Action disposeCaptureHotkey,
        Action disposePinHotkey,
        Action disposeLivePinHotkeys,
        Action disposeHistoryHotkey,
        Action? disposeAudioRecordingHotkey = null)
    {
        ArgumentNullException.ThrowIfNull(disposeCaptureHotkey);
        ArgumentNullException.ThrowIfNull(disposePinHotkey);
        ArgumentNullException.ThrowIfNull(disposeLivePinHotkeys);
        ArgumentNullException.ThrowIfNull(disposeHistoryHotkey);

        disposeCaptureHotkey();
        disposePinHotkey();
        disposeLivePinHotkeys();
        disposeHistoryHotkey();
        disposeAudioRecordingHotkey?.Invoke();
    }

    private void ReleaseSingleInstanceMutex()
    {
        if (_singleInstanceMutex is null)
        {
            return;
        }

        try
        {
            _singleInstanceMutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Ignore if already released.
        }

        _singleInstanceMutex.Dispose();
        _singleInstanceMutex = null;
    }

    internal static HotkeyRegistrationMode ResolveStartupHotkeyRegistrationMode(bool isRestartHandoff)
    {
        return isRestartHandoff
            ? HotkeyRegistrationMode.RestartHandoff
            : HotkeyRegistrationMode.ColdStart;
    }

    private IDisposable RegisterHotkeyWithMode(
        HotkeyModifiers modifiers,
        int virtualKey,
        string bindingDisplayName,
        Action callback,
        HotkeyRegistrationMode mode)
    {
        return RegisterHotkeyWithRetry(
            () => _hotkeyService!.Register(modifiers, virtualKey, callback),
            mode,
            bindingDisplayName,
            _isProcessElevated);
    }

    internal static IDisposable RegisterHotkeyWithRetry(
        Func<IDisposable> registerAction,
        HotkeyRegistrationMode mode,
        string bindingDisplayName,
        bool isProcessElevated,
        Action<int>? sleepAction = null)
    {
        ArgumentNullException.ThrowIfNull(registerAction);

        int maxAttempts = mode switch
        {
            HotkeyRegistrationMode.RestartHandoff => HandoffHotkeyRetryCount,
            HotkeyRegistrationMode.ColdStart => ColdStartHotkeyRetryCount,
            _ => 1
        };
        Action<int> sleep = sleepAction ?? Thread.Sleep;
        string role = isProcessElevated ? "Elevated" : "Standard";

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                IDisposable registration = registerAction();
                Debug.WriteLine(
                    $"[Hotkey] Registered '{bindingDisplayName}' on attempt {attempt}/{maxAttempts} (Role={role}, Mode={mode}).");
                return registration;
            }
            catch (HotkeyRegistrationException ex) when (ex.IsConflict && attempt < maxAttempts)
            {
                Debug.WriteLine(
                    $"[Hotkey] Conflict registering '{bindingDisplayName}' on attempt {attempt}/{maxAttempts} (Role={role}, Mode={mode}, Win32Error={ex.NativeErrorCode}); retrying in {HandoffPollIntervalMs}ms.");
                sleep(HandoffPollIntervalMs);
            }
            catch (HotkeyRegistrationException ex)
            {
                Debug.WriteLine(
                    $"[Hotkey] Failed to register '{bindingDisplayName}' after {attempt}/{maxAttempts} attempts (Role={role}, Mode={mode}, Win32Error={ex.NativeErrorCode}, IsConflict={ex.IsConflict}).");
                throw;
            }
        }

        throw new InvalidOperationException($"Unexpected hotkey retry exhaustion for '{bindingDisplayName}'.");
    }

    internal static string FormatTrayTooltip(
        bool isProcessElevated,
        HotkeyBinding captureHotkey,
        HotkeyBindState captureState,
        HotkeyBindState pinState)
    {
        string roleTag = isProcessElevated ? " [管理员]" : string.Empty;
        string captureSummary = FormatHotkeyShortStatus("截屏", captureHotkey.DisplayName, captureState);
        string pinSummary = FormatHotkeyShortStatus("贴图", HotkeyBinding.DefaultPinF3.DisplayName, pinState);
        return $"SnapLoom{roleTag} ({captureSummary} · {pinSummary})";
    }

    internal static string FormatCaptureActionMenuLabel(HotkeyBinding captureHotkey, HotkeyBindState captureState)
    {
        if (captureState.IsRegistered)
        {
            return $"截屏 ({captureHotkey.DisplayName})";
        }

        string status = captureState.IsConflict ? "冲突" : "未绑定";
        return $"截屏 ({captureHotkey.DisplayName} {status} · 点此截屏)";
    }

    internal static string FormatPinActionMenuLabel(HotkeyBindState pinState)
    {
        string pinKey = HotkeyBinding.DefaultPinF3.DisplayName;
        if (pinState.IsRegistered)
        {
            return $"贴图剪贴板 ({pinKey})";
        }

        string status = pinState.IsConflict ? "冲突" : "未绑定";
        return $"贴图剪贴板 ({pinKey} {status} · 点此贴图)";
    }

    internal static string FormatPinHotkeySubMenuLabel(HotkeyBindState pinState)
    {
        string pinKey = HotkeyBinding.DefaultPinF3.DisplayName;
        if (pinState.IsRegistered)
        {
            return $"贴图热键: {pinKey} (已绑定)";
        }

        string status = pinState.IsConflict ? "当前冲突" : "未绑定";
        return $"重新注册贴图热键 ({pinKey} · {status})";
    }

    internal static (string Title, string Message, TrayBalloonIcon Icon)? BuildStartupNotification(
        bool isRestartHandoff,
        bool isProcessElevated,
        HotkeyBinding captureHotkey,
        HotkeyBindState captureState,
        HotkeyBindState pinState)
    {
        string pinKey = HotkeyBinding.DefaultPinF3.DisplayName;
        string handoffPrefix = isRestartHandoff
            ? (isProcessElevated ? "已切换至管理员模式，但" : "已切换回普通模式，但")
            : string.Empty;

        if (!captureState.IsRegistered && !pinState.IsRegistered)
        {
            string title = isRestartHandoff
                ? (isProcessElevated ? "已切管理员 · 热键绑定异常" : "已切普通模式 · 热键绑定异常")
                : "全局热键绑定异常";
            string message =
                $"{handoffPrefix}截屏热键 {captureHotkey.DisplayName} 与贴图热键 {pinKey} 均未成功注册。您可点击托盘图标/菜单操作，或通过托盘菜单切换与重新注册。";
            return (title, message, TrayBalloonIcon.Warning);
        }

        if (!captureState.IsRegistered)
        {
            string title = isRestartHandoff
                ? (isProcessElevated ? "已切管理员 · 截屏热键冲突" : "已切普通模式 · 截屏热键冲突")
                : "全局热键冲突";
            string detail = captureState.IsConflict
                ? $"热键 {captureHotkey.DisplayName} 已被其他软件占用，未自动修改热键。您可单击托盘图标截屏，或右键菜单切换其他热键。"
                : $"热键 {captureHotkey.DisplayName} 注册失败（Win32 错误 {captureState.LastNativeErrorCode}），您可单击托盘图标截屏。";
            return (title, $"{handoffPrefix}{detail}", TrayBalloonIcon.Warning);
        }

        if (!pinState.IsRegistered)
        {
            string title = isRestartHandoff
                ? (isProcessElevated ? "已切管理员 · F3 贴图热键异常" : "已切普通模式 · F3 贴图热键异常")
                : "贴图热键未注册";
            string detail = pinState.IsConflict
                ? $"贴图热键 {pinKey} 已被其他软件占用。您仍可通过托盘菜单贴图，释放冲突软件后可在托盘菜单一键重新注册 {pinKey}。"
                : $"贴图热键 {pinKey} 注册失败（Win32 错误 {pinState.LastNativeErrorCode}），可在托盘菜单点击一键重新注册。";
            return (title, $"{handoffPrefix}{detail}", TrayBalloonIcon.Warning);
        }

        if (isRestartHandoff)
        {
            return isProcessElevated
                ? ("已切换至管理员模式", $"当前可响应管理员权限窗口下的 {captureHotkey.DisplayName} 与 {pinKey} 全局热键。", TrayBalloonIcon.Info)
                : ("已切换回普通模式", $"当前运行于普通用户权限，{captureHotkey.DisplayName} 与 {pinKey} 全局热键已就绪。", TrayBalloonIcon.Info);
        }

        return null;
    }

    private static string FormatHotkeyShortStatus(string label, string keyDisplayName, HotkeyBindState state)
    {
        if (state.IsRegistered)
        {
            return $"{label} {keyDisplayName}";
        }

        return state.IsConflict
            ? $"{label} {keyDisplayName} 冲突"
            : $"{label} {keyDisplayName} 未绑定";
    }

    internal static (string Title, string Message) FormatClipboardPinFailureNotice(
        ClipboardImageReadResult readResult,
        string? decodeFailureReason = null)
    {
        if (!string.IsNullOrWhiteSpace(decodeFailureReason))
        {
            return ("剪贴板图片解析失败", $"未能解码剪贴板图片（{decodeFailureReason}）。");
        }

        return readResult.FailureKind switch
        {
            ClipboardImageFailureKind.ClipboardBusy =>
                ("贴图失败", "剪贴板当前被其他程序占用，请稍后重试。"),

            ClipboardImageFailureKind.EmptyClipboard =>
                ("剪贴板为空", "剪贴板中暂无图片，请先截图或复制图片后再按 F3。"),

            ClipboardImageFailureKind.NoImageFormat =>
                ("剪贴板无图片", "当前剪贴板内容不是图片（支持截图、网页图片或单个图片文件）。"),

            ClipboardImageFailureKind.MultipleFilesNotSupported =>
                ("不支持多文件贴图", "剪贴板包含多个文件，按 F3 贴图仅支持单个图片文件。"),

            ClipboardImageFailureKind.FileTooLarge =>
                ("图片文件过大", "剪贴板中的图片文件超过 64 MB 限制，无法贴图。"),

            ClipboardImageFailureKind.FileReadFailed =>
                ("读取图片文件失败", "无法读取剪贴板指向的图片文件，请确认文件存在且可访问。"),

            ClipboardImageFailureKind.UnsupportedOrCorruptImage =>
                ("剪贴板图片格式不受支持", BuildFormatSummaryHint(readResult.AvailableFormats)),

            _ =>
                ("贴图失败", "未能从剪贴板读取有效图片。")
        };
    }

    private static string BuildFormatSummaryHint(IReadOnlyList<string> formats)
    {
        if (formats.Count == 0)
        {
            return "剪贴板图像数据已损坏或格式不受支持。";
        }

        string preview = string.Join(", ", formats.Take(5));
        return $"剪贴板图像数据解析失败（检测到格式：{preview}）。";
    }
}
