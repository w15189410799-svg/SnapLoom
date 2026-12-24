using System.Diagnostics;
using System.IO;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Startup;
using ScreenshotApp.Platform.Windows.Tray;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// 应用本地 JSON 配置持久化与 Windows 开机自启管理（从 App.xaml.cs 按职责拆分）。
/// </summary>
public partial class App
{
    private readonly object _configMutationLock = new();
    private JsonAppConfigStore? _configStore;
    private Win32StartupService? _startupService;
    private AppConfig _appConfig = AppConfig.CreateDefault();
    private bool _hasIdleTimeoutCliOverride;

    private AppConfigLoadResult InitializeConfigurationAndStartup(string[] args, out OverlayLifecycleOptions lifecycleOptions)
    {
        _configStore = new JsonAppConfigStore();
        AppConfigLoadResult loadResult = _configStore.Load();
        _appConfig = loadResult.Config;
        _currentHotkey = _appConfig.CaptureHotkey.ToHotkeyBinding();
        _lastSaveDirectory = _appConfig.LastSaveDirectory;
        _startupService = new Win32StartupService();

        lifecycleOptions = BuildLifecycleOptions(args, _appConfig, out _hasIdleTimeoutCliOverride);
        return loadResult;
    }

    internal static OverlayLifecycleOptions BuildLifecycleOptions(
        string[] args,
        AppConfig config,
        out bool hasCliOverride)
    {
        ArgumentNullException.ThrowIfNull(config);

        hasCliOverride = false;
        OverlayLifecycleOptions options = new()
        {
            IdleDestroyTimeout = config.GetIdleDestroyTimeout()
        };

        foreach (string arg in args)
        {
            if (arg.StartsWith("--idle-seconds=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(arg["--idle-seconds=".Length..], out int seconds) &&
                seconds > 0)
            {
                options.IdleDestroyTimeout = TimeSpan.FromSeconds(seconds);
                hasCliOverride = true;
            }
        }

        return options;
    }

    private void PersistConfigMutation(Func<AppConfig, AppConfig> updater)
    {
        lock (_configMutationLock)
        {
            _appConfig = updater(_appConfig).Normalize();
            if (_configStore is null)
            {
                return;
            }

            if (!_configStore.TrySave(_appConfig, out string? error))
            {
                Debug.WriteLine($"[Config] Failed to persist config to '{_configStore.ConfigFilePath}': {error}");
            }
        }
    }

    private void PersistHotkeyChange(HotkeyBinding binding)
    {
        PersistConfigMutation(config => config with
        {
            CaptureHotkey = HotkeyConfig.FromHotkeyBinding(binding)
        });
    }

    private void PersistIdleTimeoutChange(TimeSpan timeout)
    {
        _hasIdleTimeoutCliOverride = false;
        int seconds = Math.Max(AppConfig.MinIdleDestroyTimeoutSeconds, (int)Math.Round(timeout.TotalSeconds));
        PersistConfigMutation(config => config with
        {
            IdleDestroyTimeoutSeconds = seconds
        });
    }

    private void PersistLastSaveDirectory(string directory)
    {
        PersistConfigMutation(config => config with
        {
            LastSaveDirectory = directory
        });
    }

    private void OnQueuePreferencesChanged(QueuePreferences preferences)
    {
        PersistConfigMutation(config => config with
        {
            Queue = preferences
        });
        NotifySettingsWindowStateChanged();
    }

    private void OnOverlayPreferencesChanged(AnnotationPreferences preferences)
    {
        PersistConfigMutation(config => config with
        {
            Annotation = preferences
        });
    }

    private void OnPinAnnotationPreferencesChanged(AnnotationPreferences preferences)
    {
        PersistConfigMutation(config => config with
        {
            Annotation = preferences
        });
        _overlayCoordinator?.ApplyAnnotationPreferences(preferences);
    }

    private void OnScrollingPreferencesChanged(ScrollingPreferences preferences)
    {
        PersistConfigMutation(config => config with
        {
            Scrolling = preferences
        });
        NotifySettingsWindowStateChanged();
    }

    private void OnBeautifyPreferencesChanged(BeautifyOptions options)
    {
        PersistConfigMutation(config => config with
        {
            Beautify = options
        });
    }

    private void PersistOcrEngineModeChange(OcrEngineMode engineMode)
    {
        PersistConfigMutation(config => config with
        {
            Ocr = (config.Ocr with { EngineMode = engineMode }).Normalize()
        });
    }

    private void PersistOcrActivePackIdChange(string activePackId)
    {
        PersistConfigMutation(config => config with
        {
            Ocr = (config.Ocr with { ActivePackId = activePackId }).Normalize()
        });
    }

    private void OpenConfigDirectory()
    {
        try
        {
            string directory = Path.GetDirectoryName(_configStore?.ConfigFilePath)
                ?? JsonAppConfigStore.GetDefaultConfigDirectory();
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
            _trayIcon?.ShowBalloonTip("打开配置目录失败", ex.Message, TrayBalloonIcon.Warning);
        }
    }

    private static bool IsSameHotkey(HotkeyBinding left, HotkeyBinding right)
    {
        return left.Modifiers == right.Modifiers && left.VirtualKey == right.VirtualKey;
    }
}
