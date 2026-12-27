using System.Diagnostics;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Hotkeys;

namespace ScreenshotApp.App.Windows.Recording;

/// <summary>
/// 可选全局独立系统内录热键控制器（默认未绑定；负责四向冲突拦截、失败自动回滚、原地重试与录制态/其他会话防打断）。
/// </summary>
internal sealed class AudioRecordingHotkeyController : IDisposable
{
    private readonly Func<IHotkeyService?> _hotkeyServiceProvider;
    private readonly Func<HotkeyBinding> _captureHotkeyProvider;
    private readonly Func<HotkeyBinding?> _historyHotkeyProvider;
    private readonly Func<HotkeyBinding, bool> _tryForwardRecordedHotkey;
    private readonly Func<bool> _isOtherSessionActive;
    private readonly Action _triggerAudioRecordingToggle;
    private readonly Action<HotkeyConfig?> _persistAudioRecordingHotkey;
    private readonly Action _notifyStateChanged;
    private readonly Func<HotkeyModifiers, int, string, Action, IDisposable>? _customRegistrar;

    private IDisposable? _registration;
    private HotkeyBinding? _currentBinding;
    private HotkeyBindState _bindState = HotkeyBindState.Unbound;
    private bool _disposed;

    public AudioRecordingHotkeyController(
        Func<IHotkeyService?> hotkeyServiceProvider,
        Func<HotkeyBinding> captureHotkeyProvider,
        Func<HotkeyBinding?> historyHotkeyProvider,
        Func<HotkeyBinding, bool> tryForwardRecordedHotkey,
        Func<bool> isOtherSessionActive,
        Action triggerAudioRecordingToggle,
        Action<HotkeyConfig?> persistAudioRecordingHotkey,
        Action notifyStateChanged,
        Func<HotkeyModifiers, int, string, Action, IDisposable>? customRegistrar = null)
    {
        ArgumentNullException.ThrowIfNull(hotkeyServiceProvider);
        ArgumentNullException.ThrowIfNull(captureHotkeyProvider);
        ArgumentNullException.ThrowIfNull(historyHotkeyProvider);
        ArgumentNullException.ThrowIfNull(tryForwardRecordedHotkey);
        ArgumentNullException.ThrowIfNull(isOtherSessionActive);
        ArgumentNullException.ThrowIfNull(triggerAudioRecordingToggle);
        ArgumentNullException.ThrowIfNull(persistAudioRecordingHotkey);
        ArgumentNullException.ThrowIfNull(notifyStateChanged);

        _hotkeyServiceProvider = hotkeyServiceProvider;
        _captureHotkeyProvider = captureHotkeyProvider;
        _historyHotkeyProvider = historyHotkeyProvider;
        _tryForwardRecordedHotkey = tryForwardRecordedHotkey;
        _isOtherSessionActive = isOtherSessionActive;
        _triggerAudioRecordingToggle = triggerAudioRecordingToggle;
        _persistAudioRecordingHotkey = persistAudioRecordingHotkey;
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
        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            binding.Modifiers,
            binding.VirtualKey,
            _captureHotkeyProvider(),
            _historyHotkeyProvider());
        if (!validation.IsValid || validation.Binding is not { } validated)
        {
            _currentBinding = binding;
            _bindState = HotkeyBindState.Failed(isConflict: true, nativeErrorCode: 1409);
            Debug.WriteLine($"[Hotkey] Optional audio recording hotkey '{binding.DisplayName}' skipped on startup: {validation.ErrorMessage}");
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
                $"[Hotkey] Optional audio recording hotkey '{validated.DisplayName}' degraded on startup (Conflict={ex.IsConflict}, Win32Error={ex.NativeErrorCode}).");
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
            _persistAudioRecordingHotkey(null);
            _notifyStateChanged();
            return (true, "已清除独立系统内录全局热键。");
        }

        HotkeyBinding requested = binding.Value;
        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            requested.Modifiers,
            requested.VirtualKey,
            _captureHotkeyProvider(),
            _historyHotkeyProvider());
        if (!validation.IsValid || validation.Binding is not { } validated)
        {
            return (false, validation.ErrorMessage ?? "无效的系统内录热键组合。");
        }

        if (IsRegistered && _currentBinding is { } active && IsSameHotkey(active, validated))
        {
            _persistAudioRecordingHotkey(HotkeyConfig.FromHotkeyBinding(validated));
            _notifyStateChanged();
            return (true, $"已生效：继续沿用当前系统内录热键 {validated.DisplayName}。");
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
            _persistAudioRecordingHotkey(HotkeyConfig.FromHotkeyBinding(validated));
            _notifyStateChanged();
            return (true, $"已生效：系统内录全局热键已设为 {validated.DisplayName}。");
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
            return (false, "当前未配置独立系统内录全局热键。");
        }

        if (IsRegistered)
        {
            _notifyStateChanged();
            return (true, $"系统内录热键 {target.DisplayName} 已处于就绪状态。");
        }

        SettingsHotkeyValidationResult validation = SettingsHotkeyValidator.ValidateAudioRecordingHotkey(
            target.Modifiers,
            target.VirtualKey,
            _captureHotkeyProvider(),
            _historyHotkeyProvider());
        if (!validation.IsValid || validation.Binding is not { } validated)
        {
            _notifyStateChanged();
            return (false, validation.ErrorMessage ?? $"系统内录热键 {target.DisplayName} 与当前热键冲突。");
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
            _persistAudioRecordingHotkey(HotkeyConfig.FromHotkeyBinding(validated));
            _notifyStateChanged();
            return (true, $"已成功重新注册系统内录热键 {validated.DisplayName}。");
        }
        catch (HotkeyRegistrationException ex)
        {
            _bindState = HotkeyBindState.Failed(ex.IsConflict, ex.NativeErrorCode);
            _notifyStateChanged();
            string reason = ex.IsConflict
                ? $"系统内录热键 {validated.DisplayName} 仍被其他软件占用，请释放冲突软件或换用其他热键。"
                : $"系统内录热键 {validated.DisplayName} 注册失败（Win32 错误 {ex.NativeErrorCode}）。";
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

        if (_isOtherSessionActive())
        {
            return;
        }

        _triggerAudioRecordingToggle();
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
