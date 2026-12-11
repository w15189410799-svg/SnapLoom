using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class PrivacySettingsView : UserControl
{
    private readonly SettingsWindowBridge _bridge;
    private HistorySettingsSection? _historySection;
    private bool _isBinding;

    public PrivacySettingsView(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();

        _historySection = new HistorySettingsSection(_bridge);
        HistorySectionHost.Content = _historySection;
    }

    internal HistorySettingsSection? HistorySection => _historySection;

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        PrivacyPreferences privacy = snapshot.PrivacyPreferences;

        _isBinding = true;
        try
        {
            ApiKeyToggle.IsChecked = privacy.DetectApiKeyOrToken;
            EmailToggle.IsChecked = privacy.DetectEmail;
            PhoneToggle.IsChecked = privacy.DetectPhoneNumber;
            IpToggle.IsChecked = privacy.DetectIpAddress;
            IdCardToggle.IsChecked = privacy.DetectIdCard;
            AccountAndServerToggle.IsChecked = privacy.DetectAccountAndServerFields;
        }
        finally
        {
            _isBinding = false;
        }

        _historySection?.ApplySnapshot(snapshot);
    }

    public void CancelHotkeyRecording() => _historySection?.ResetTransientUiState();

    internal bool HandleWindowPreviewKeyDown(KeyEventArgs e) =>
        _historySection is not null && _historySection.HandleWindowPreviewKeyDown(e);

    internal bool HandleWindowPreviewKeyUp(KeyEventArgs e) =>
        _historySection is not null && _historySection.HandleWindowPreviewKeyUp(e);

    internal bool ProcessInterceptedGlobalHotkey(HotkeyBinding binding) =>
        _historySection is not null && _historySection.ProcessInterceptedGlobalHotkey(binding);

    public void Cleanup()
    {
        _historySection?.Cleanup();
        HistorySectionHost.Content = null;
        _historySection = null;
    }

    private void OnPrivacyToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        PrivacyPreferences next = new()
        {
            DetectApiKeyOrToken = ApiKeyToggle.IsChecked == true,
            DetectEmail = EmailToggle.IsChecked == true,
            DetectPhoneNumber = PhoneToggle.IsChecked == true,
            DetectIpAddress = IpToggle.IsChecked == true,
            DetectIdCard = IdCardToggle.IsChecked == true,
            DetectAccountAndServerFields = AccountAndServerToggle.IsChecked == true
        };

        _bridge.UpdatePrivacyPreferences(next.Normalize());
    }
}
