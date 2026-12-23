using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class GeneralSettingsView : UserControl
{
    private static readonly SolidColorBrush SoftReadyDotBrush = CreateFrozenBrush(0xCC, 0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush PresetIdleBgBrush = CreateFrozenBrush(0xFF, 0x1B, 0x1B, 0x20);
    private static readonly SolidColorBrush PresetIdleBorderBrush = CreateFrozenBrush(0x1A, 0xFF, 0xFF, 0xFF);

    private readonly SettingsWindowBridge _bridge;
    private AppSettingsSnapshot? _lastSnapshot;
    private bool _isBinding;

    public GeneralSettingsView(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
    }

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _lastSnapshot = snapshot;

        _isBinding = true;
        try
        {
            CurrentHotkeyBadgeText.Text = snapshot.CaptureHotkey.DisplayName;
            ApplyStatusBadge(CaptureHotkeyStatusBadge, CaptureHotkeyStatusDot, CaptureHotkeyStatusText, snapshot.IsCaptureHotkeyRegistered);
            ApplyStatusBadge(PinHotkeyStatusBadge, PinHotkeyStatusDot, PinHotkeyStatusText, snapshot.IsPinHotkeyRegistered);
            ApplyStatusBadge(PinVisibilityHotkeyStatusBadge, PinVisibilityHotkeyStatusDot, PinVisibilityHotkeyStatusText, snapshot.IsPinVisibilityHotkeyRegistered);
            ApplyStatusBadge(DisableClickThroughHotkeyStatusBadge, DisableClickThroughHotkeyStatusDot, DisableClickThroughHotkeyStatusText, snapshot.IsDisableClickThroughHotkeyRegistered);

            RebindCaptureHotkeyButton.Visibility = !snapshot.IsCaptureHotkeyRegistered && _bridge.TryRebindCaptureHotkey is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
            RebindPinHotkeyButton.Visibility = !snapshot.IsPinHotkeyRegistered && _bridge.TryRebindPinHotkey is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
            RebindPinVisibilityHotkeyButton.Visibility = !snapshot.IsPinVisibilityHotkeyRegistered && _bridge.TryRebindPinVisibilityHotkey is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
            RebindDisableClickThroughHotkeyButton.Visibility = !snapshot.IsDisableClickThroughHotkeyRegistered && _bridge.TryRebindDisablePinClickThroughHotkey is not null
                ? Visibility.Visible
                : Visibility.Collapsed;

            UpdatePresetButtonHighlight(PresetF1Button, snapshot, HotkeyBinding.DefaultF1);
            UpdatePresetButtonHighlight(PresetAltAButton, snapshot, HotkeyBinding.AltA);
            UpdatePresetButtonHighlight(PresetCtrlShiftAButton, snapshot, HotkeyBinding.CtrlShiftA);
            UpdatePresetButtonHighlight(PresetPrintScreenButton, snapshot, HotkeyBinding.PrintScreen);

            StartupToggle.IsChecked = snapshot.IsStartupEnabled;
            StartupToggle.IsEnabled = snapshot.IsStartupSupported;

            PrivilegeStatusText.Text = snapshot.IsProcessElevated
                ? "当前权限：管理员模式（支持管理员窗口全局热键）"
                : "当前权限：普通用户模式";
            PrivilegeToggleButton.Content = snapshot.IsProcessElevated ? "切换回普通模式" : "以管理员身份重启";
            PrivilegeToggleButton.IsEnabled = snapshot.CanTogglePrivilege;

            bool cliOverride = snapshot.HasIdleTimeoutCliOverride;
            Idle1MinRadio.IsChecked = !cliOverride && Math.Abs(snapshot.IdleDestroyTimeoutMinutes - 1.0) < 0.01;
            Idle5MinRadio.IsChecked = !cliOverride && Math.Abs(snapshot.IdleDestroyTimeoutMinutes - 5.0) < 0.01;
            Idle10MinRadio.IsChecked = !cliOverride && Math.Abs(snapshot.IdleDestroyTimeoutMinutes - 10.0) < 0.01;

            if (cliOverride)
            {
                IdleCliOverrideText.Text = $"当前由命令行 --idle-seconds 覆盖（{snapshot.IdleDestroyTimeoutMinutes:0.#} 分钟），点击上方档位将恢复为持久化配置。";
                IdleCliOverrideText.Visibility = Visibility.Visible;
            }
            else
            {
                IdleCliOverrideText.Visibility = Visibility.Collapsed;
            }

            int cachedCount = Math.Max(0, snapshot.CachedWarmOverlayCount);
            CachedWarmOverlayText.Text = $"当前缓存隐藏覆盖窗：{cachedCount} 个";
            DestroyWarmWindowsButton.IsEnabled = cachedCount > 0;

            ConfigDirectoryText.Text = snapshot.ConfigDirectoryPath;
            ConfigDirectoryText.ToolTip = snapshot.ConfigDirectoryPath;
        }
        finally
        {
            _isBinding = false;
        }
    }

    private void OnPresetF1Click(object sender, RoutedEventArgs e) => ApplyCaptureHotkey(HotkeyBinding.DefaultF1);

    private void OnPresetAltAClick(object sender, RoutedEventArgs e) => ApplyCaptureHotkey(HotkeyBinding.AltA);

    private void OnPresetCtrlShiftAClick(object sender, RoutedEventArgs e) => ApplyCaptureHotkey(HotkeyBinding.CtrlShiftA);

    private void OnPresetPrintScreenClick(object sender, RoutedEventArgs e) => ApplyCaptureHotkey(HotkeyBinding.PrintScreen);

    private void OnRebindCaptureHotkeyClick(object sender, RoutedEventArgs e)
    {
        CancelHotkeyRecording();
        ExecuteRebindCallback(_bridge.TryRebindCaptureHotkey);
    }

    private void OnRebindPinHotkeyClick(object sender, RoutedEventArgs e) =>
        ExecuteRebindCallback(_bridge.TryRebindPinHotkey);

    private void OnRebindPinVisibilityHotkeyClick(object sender, RoutedEventArgs e) =>
        ExecuteRebindCallback(_bridge.TryRebindPinVisibilityHotkey);

    private void OnRebindDisableClickThroughHotkeyClick(object sender, RoutedEventArgs e) =>
        ExecuteRebindCallback(_bridge.TryRebindDisablePinClickThroughHotkey);

    private void ExecuteRebindCallback(Func<(bool Succeeded, string Message)>? callback)
    {
        if (callback is null)
        {
            return;
        }

        (bool succeeded, string message) = callback();
        ShowHotkeyFeedback(message, isError: false, isSuccess: succeeded);
    }

    private void OnStartupToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        bool desired = StartupToggle.IsChecked == true;
        (bool succeeded, string? message) = _bridge.SetStartupEnabled(desired);
        if (!succeeded)
        {
            _isBinding = true;
            try
            {
                StartupToggle.IsChecked = !desired;
            }
            finally
            {
                _isBinding = false;
            }

            StartupFeedbackText.Text = string.IsNullOrWhiteSpace(message) ? "无法更新开机自启设置。" : message;
            StartupFeedbackText.Visibility = Visibility.Visible;
            return;
        }

        StartupFeedbackText.Visibility = Visibility.Collapsed;
    }

    private void OnPrivilegeToggleClick(object sender, RoutedEventArgs e) => _bridge.TogglePrivilegeMode();

    private void OnIdleTimeoutChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        TimeSpan timeout = Idle1MinRadio.IsChecked == true
            ? TimeSpan.FromMinutes(1)
            : Idle10MinRadio.IsChecked == true
                ? TimeSpan.FromMinutes(10)
                : TimeSpan.FromMinutes(5);
        _bridge.SetIdleDestroyTimeout(timeout);
    }

    private void OnDestroyWarmWindowsClick(object sender, RoutedEventArgs e) => _bridge.DestroyWarmWindowsNow();

    private void OnOpenConfigDirClick(object sender, RoutedEventArgs e) => _bridge.OpenConfigDirectory();

    private void ShowHotkeyFeedback(string message, bool isError, bool isSuccess)
    {
        HotkeyFeedbackText.Text = message;
        if (isSuccess)
        {
            HotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsSuccessBgBrush");
            HotkeyFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x22, 0xC5, 0x5E));
            HotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsSuccessBrush");
        }
        else if (isError)
        {
            HotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsDangerBgBrush");
            HotkeyFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xEF, 0x44, 0x44));
            HotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsDangerBrush");
        }
        else
        {
            HotkeyFeedbackBorder.Background = (Brush)FindResource("SettingsWarningBgBrush");
            HotkeyFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xF5, 0x9E, 0x0B));
            HotkeyFeedbackText.Foreground = (Brush)FindResource("SettingsWarningBrush");
        }

        HotkeyFeedbackBorder.Visibility = Visibility.Visible;
    }

    private void HideHotkeyFeedback() => HotkeyFeedbackBorder.Visibility = Visibility.Collapsed;

    private void ApplyStatusBadge(Border badge, Ellipse dot, TextBlock label, bool isRegistered)
    {
        if (isRegistered)
        {
            badge.Background = Brushes.Transparent;
            badge.Padding = new Thickness(0);
            dot.Fill = SoftReadyDotBrush;
            dot.Visibility = Visibility.Visible;
            label.Foreground = (Brush)FindResource("SettingsTextSecondaryBrush");
            label.FontWeight = FontWeights.Normal;
            label.Text = "已就绪";
            return;
        }

        badge.Background = (Brush)FindResource("SettingsWarningBgBrush");
        badge.Padding = new Thickness(9, 3, 9, 3);
        dot.Visibility = Visibility.Collapsed;
        label.Foreground = (Brush)FindResource("SettingsWarningBrush");
        label.FontWeight = FontWeights.SemiBold;
        label.Text = "注册冲突";
    }

    private void UpdatePresetButtonHighlight(Button button, AppSettingsSnapshot snapshot, HotkeyBinding preset)
    {
        bool isActive = snapshot.IsCaptureHotkeyRegistered &&
            snapshot.CaptureHotkey.Modifiers == preset.Modifiers &&
            snapshot.CaptureHotkey.VirtualKey == preset.VirtualKey;
        button.Background = isActive
            ? (Brush)FindResource("SettingsAccentSoftBrush")
            : PresetIdleBgBrush;
        button.BorderBrush = isActive
            ? (Brush)FindResource("SettingsAccentBrush")
            : PresetIdleBorderBrush;
    }

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        SolidColorBrush brush = new(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
