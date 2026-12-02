using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class PinboardSettingsView : UserControl
{
    private readonly SettingsWindowBridge _bridge;
    private bool _isBinding;

    public PinboardSettingsView(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
    }

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        int active = Math.Max(0, snapshot.ActivePinCount);
        int docked = Math.Clamp(snapshot.DockedPinCount, 0, active);
        int undocked = active - docked;
        int clickThrough = Math.Max(0, snapshot.ClickThroughPinCount);
        int savedSnapshot = Math.Max(0, snapshot.SavedSnapshotPinCount);

        _isBinding = true;
        try
        {
            ActivePinCountText.Text = active.ToString(CultureInfo.InvariantCulture);
            DockedPinCountText.Text = docked.ToString(CultureInfo.InvariantCulture);
            ClickThroughPinCountText.Text = clickThrough.ToString(CultureInfo.InvariantCulture);
            SavedSnapshotPinCountText.Text = savedSnapshot.ToString(CultureInfo.InvariantCulture);

            DockAllPinsButton.IsEnabled = undocked > 0;
            UndockAllPinsButton.IsEnabled = docked > 0;
            DisableClickThroughButton.IsEnabled = clickThrough > 0;

            AutoSaveWorkspaceToggle.IsChecked = snapshot.PinPreferences.AutoSaveWorkspaceOnExit;

            SaveWorkspaceButton.IsEnabled = active > 0;
            RestoreWorkspaceButton.IsEnabled = savedSnapshot > 0;
            ClearWorkspaceButton.IsEnabled = savedSnapshot > 0;
        }
        finally
        {
            _isBinding = false;
        }
    }

    private void OnAutoSaveWorkspaceChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        PinPreferences next = new()
        {
            AutoSaveWorkspaceOnExit = AutoSaveWorkspaceToggle.IsChecked == true
        };
        _bridge.UpdatePinPreferences(next.Normalize());
    }

    private void OnDockAllPinsClick(object sender, RoutedEventArgs e) => _bridge.DockAllPins();

    private void OnUndockAllPinsClick(object sender, RoutedEventArgs e) => _bridge.UndockAllPins();

    private void OnDisableClickThroughClick(object sender, RoutedEventArgs e) => _bridge.DisableAllPinClickThrough();

    private void OnSaveWorkspaceClick(object sender, RoutedEventArgs e) => _bridge.SavePinWorkspace();

    private void OnRestoreWorkspaceClick(object sender, RoutedEventArgs e) => _bridge.RestorePinWorkspace();

    private void OnClearWorkspaceClick(object sender, RoutedEventArgs e) => _bridge.ClearPinWorkspace();
}
