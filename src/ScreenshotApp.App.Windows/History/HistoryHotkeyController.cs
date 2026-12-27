using System.Diagnostics;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Hotkeys;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 可选全局历史窗口唤起热键控制器（默认未绑定；负责冲突拦截、失败自动回滚、原地重试与录制态/截屏态防打断）。
/// </summary>
internal sealed class HistoryHotkeyController : IDisposable
{
    private readonly Func<IHotkeyService?> _hotkeyServiceProvider;
    private readonly Func<HotkeyBinding> _captureHotkeyProvider;
    private readonly Func<HotkeyBinding?>? _audioRecordingHotkeyProvider;
    private readonly Func<HotkeyBinding, bool> _tryForwardRecordedHotkey;
    private readonly Func<bool> _isCaptureOrScrollingActive;
    private readonly Action _openHistoryGallery;
    private readonly Action<HotkeyConfig?> _persistHistoryHotkey;
    private readonly Action _notifyStateChanged;
    private readonly Func<HotkeyModifiers, int, string, Action, IDisposable>? _customRegistrar;

    private IDisposable? _registration;
    private HotkeyBinding? _currentBinding;
    private HotkeyBindState _bindState = HotkeyBindState.Unbound;
    private bool _disposed;

    public HistoryHotkeyController(
        Func<IHotkeyService?> hotkeyServiceProvider,
        Func<HotkeyBinding> captureHotkeyProvider,
        Func<HotkeyBinding, bool> tryForwardRecordedHotkey,
        Func<bool> isCaptureOrScrollingActive,
        Action openHistoryGallery,
        Action<HotkeyConfig?> persistHistoryHotkey,
        Action notifyStateChanged,
        Func<HotkeyModifiers, int, string, Action, IDisposable>? customRegistrar = null,
        Func<HotkeyBinding?>? audioRecordingHotkeyProvider = null)
    {
        ArgumentNullException.ThrowIfNull(hotkeyServiceProvider);
        ArgumentNullException.ThrowIfNull(captureHotkeyProvider);
        ArgumentNullException.ThrowIfNull(tryForwardRecordedHotkey);
        ArgumentNullException.ThrowIfNull(isCaptureOrScrollingActive);
        ArgumentNullException.ThrowIfNull(openHistoryGallery);
        ArgumentNullException.ThrowIfNull(persistHistoryHotkey);
        ArgumentNullException.ThrowIfNull(notifyStateChanged);

        _hotkeyServiceProvider = hotkeyServiceProvider;
        _captureHotkeyProvider = captureHotkeyProvider;
        _audioRecordingHotkeyProvider = audioRecordingHotkeyProvider;
        _tryForwardRecordedHotkey = tryForwardRecordedHotkey;
        _isCaptureOrScrollingActive = isCaptureOrScrollingActive;
        _openHistoryGallery = openHistoryGallery;
        _persistHistoryHotkey = persistHistoryHotkey;
        _notifyStateChanged = notifyStateChanged;
        _customRegistrar = customRegistrar;
    }

    public HotkeyBinding? CurrentBinding => _currentBinding;

    public bool IsRegistered => _currentBinding is not null && _bindState.IsRegistered;

    public bool IsConflict => _currentBinding is not null && !_bindState.IsRegistered;

    public HotkeyBindState BindState => _bindState;

    public void InitializeFromConfig(
        HotkeyConfig? configuredHotkey,
        Func<HotkeyModifiers, int, string, Action, IDisposable>? startupRegistrar = null)
    {
        if (_disposed || configuredHotkey is null)
        {
            ClearRegistrationStateOnly();
            return;
        }

        HotkeyBinding binding = configuredHotkey.ToHotkeyBinding();
        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateHistoryHotkey(
            binding.Modifiers,
            binding.VirtualKey,
            _captureHotkeyProvider(),
            _audioRecordingHotkeyProvider?.Invoke());
        if (!validation.IsValid || validation.Binding is not { } validated)
        {
            _currentBinding = binding;
            _bindState = HotkeyBindState.Failed(isConflict: true, nativeErrorCode: 1409);
            Debug.WriteLine($"[Hotkey] Optional history hotkey '{binding.DisplayName}' skipped on startup: {validation.ErrorMessage}");
            return;
        }

        try
        {
            _registration = RegisterCore(validated, startupRegistrar);
            _currentBinding = validated;
            _bindState = HotkeyBindState.Bound;
        }
        catch (HotkeyRegistrationException ex)
        {
            _currentBinding = validated;
            _bindState = HotkeyBindState.Failed(ex.IsConflict, ex.NativeErrorCode);
            Debug.WriteLine(
                $"[Hotkey] Optional history hotkey '{validated.DisplayName}' degraded on startup (Conflict={ex.IsConflict}, Win32Error={ex.NativeErrorCode}).");
        }
    }

    public (bool Succeeded, string Message) TryApply(HotkeyBinding? binding)
    {
        if (_disposed)
        {
            return (false, "热键服务尚未就绪。");
        }

        if (binding is null)
        {
            ClearRegistrationStateOnly();
            _persistHistoryHotkey(null);
            _notifyStateChanged();
            return (true, "已清除本地历史全局热键。");
        }

        HotkeyBinding requested = binding.Value;
        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateHistoryHotkey(
            requested.Modifiers,
            requested.VirtualKey,
            _captureHotkeyProvider(),
            _audioRecordingHotkeyProvider?.Invoke());
        if (!validation.IsValid || validation.Binding is not { } validated)
        {
            return (false, validation.ErrorMessage ?? "无效的历史热键组合。");
        }

        if (IsRegistered && _currentBinding is { } active && IsSameHotkey(active, validated))
        {
            _persistHistoryHotkey(HotkeyConfig.FromHotkeyBinding(validated));
            _notifyStateChanged();
            return (true, $"已生效：继续沿用当前历史热键 {validated.DisplayName}。");
        }

        if (_customRegistrar is null && _hotkeyServiceProvider() is null)
        {
            return (false, "热键服务尚未就绪。");
        }

        HotkeyBinding? previousBinding = _currentBinding;
        bool previouslyRegistered = IsRegistered;

        _registration?.Dispose();
        _registration = null;
        _bindState = HotkeyBindState.Unbound;

        try
        {
            _registration = RegisterCore(validated);
            _currentBinding = validated;
            _bindState = HotkeyBindState.Bound;
            _persistHistoryHotkey(HotkeyConfig.FromHotkeyBinding(validated));
            _notifyStateChanged();
            return (true, $"已生效：历史全局热键已设为 {validated.DisplayName}。");
        }
        catch (HotkeyRegistrationException ex)
        {
            if (previouslyRegistered && previousBinding is { } prev && !IsSameHotkey(prev, validated))
            {
                try
                {
                    _registration = RegisterCore(prev);
                    _currentBinding = prev;
                    _bindState = HotkeyBindState.Bound;
                    _notifyStateChanged();
                    return (false, $"热键 {validated.DisplayName} 已被其他软件占用，已保留原热键 {prev.DisplayName}。");
                }
                catch (HotkeyRegistrationException rollbackEx)
                {
                    _currentBinding = validated;
                    _bindState = HotkeyBindState.Failed(rollbackEx.IsConflict, rollbackEx.NativeErrorCode);
                }
            }
            else
            {
                _currentBinding = validated;
                _bindState = HotkeyBindState.Failed(ex.IsConflict, ex.NativeErrorCode);
            }

            _notifyStateChanged();
            string reason = ex.IsConflict
                ? $"热键 {validated.DisplayName} 已被其他软件占用，请换用其他组合键或释放冲突后点击重试注册。"
                : $"热键 {validated.DisplayName} 注册失败（Win32 错误 {ex.NativeErrorCode}）。";
            return (false, reason);
        }
    }

    public (bool Succeeded, string Message) TryRebind()
    {
        if (_disposed)
        {
            return (false, "热键服务尚未就绪。");
        }

        if (_currentBinding is not { } target)
        {
            _notifyStateChanged();
            return (false, "当前未配置本地历史全局热键。");
        }

        if (IsRegistered)
        {
            _notifyStateChanged();
            return (true, $"本地历史热键 {target.DisplayName} 已处于就绪状态。");
        }

        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateHistoryHotkey(
            target.Modifiers,
            target.VirtualKey,
            _captureHotkeyProvider(),
            _audioRecordingHotkeyProvider?.Invoke());
        if (!validation.IsValid || validation.Binding is not { } validated)
        {
            _notifyStateChanged();
            return (false, validation.ErrorMessage ?? $"本地历史热键 {target.DisplayName} 与当前热键冲突。");
        }

        if (_customRegistrar is null && _hotkeyServiceProvider() is null)
        {
            return (false, "热键服务尚未就绪。");
        }

        try
        {
            _registration = RegisterCore(validated);
            _currentBinding = validated;
            _bindState = HotkeyBindState.Bound;
            _persistHistoryHotkey(HotkeyConfig.FromHotkeyBinding(validated));
            _notifyStateChanged();
            return (true, $"已成功重新注册本地历史热键 {validated.DisplayName}。");
        }
        catch (HotkeyRegistrationException ex)
        {
            _bindState = HotkeyBindState.Failed(ex.IsConflict, ex.NativeErrorCode);
            _notifyStateChanged();
            string reason = ex.IsConflict
                ? $"本地历史热键 {validated.DisplayName} 仍被其他软件占用，请释放冲突软件或换用其他热键。"
                : $"本地历史热键 {validated.DisplayName} 注册失败（Win32 错误 {ex.NativeErrorCode}）。";
            return (false, reason);
        }
    }

    internal void HandleHotkeyTriggered()
    {
        if (_disposed || _currentBinding is not { } binding)
        {
            return;
        }

        if (_tryForwardRecordedHotkey(binding))
        {
            return;
        }

        if (_isCaptureOrScrollingActive())
        {
            return;
        }

        _openHistoryGallery();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearRegistrationStateOnly();
    }

    private IDisposable RegisterCore(
        HotkeyBinding binding,
        Func<HotkeyModifiers, int, string, Action, IDisposable>? registrarOverride = null)
    {
        if (registrarOverride is not null)
        {
            return registrarOverride(binding.Modifiers, binding.VirtualKey, binding.DisplayName, HandleHotkeyTriggered);
        }

        if (_customRegistrar is not null)
        {
            return _customRegistrar(binding.Modifiers, binding.VirtualKey, binding.DisplayName, HandleHotkeyTriggered);
        }

        IHotkeyService service = _hotkeyServiceProvider()
            ?? throw new InvalidOperationException("Hotkey service is not initialized.");
        return service.Register(binding.Modifiers, binding.VirtualKey, HandleHotkeyTriggered);
    }

    private void ClearRegistrationStateOnly()
    {
        _registration?.Dispose();
        _registration = null;
        _currentBinding = null;
        _bindState = HotkeyBindState.Unbound;
    }

    private static bool IsSameHotkey(HotkeyBinding left, HotkeyBinding right)
    {
        return left.Modifiers == right.Modifiers && left.VirtualKey == right.VirtualKey;
    }
}
