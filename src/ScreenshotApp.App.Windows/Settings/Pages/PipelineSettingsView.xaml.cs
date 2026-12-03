using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class PipelineSettingsView : UserControl
{
    private readonly SettingsWindowBridge _bridge;
    private AppSettingsSnapshot? _lastSnapshot;
    private bool _isBinding;
    private bool _isDisposed;
    private CancellationTokenSource? _testRunCts;
    private int _testRunVersion;

    public PipelineSettingsView(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
    }

    public McpClientHostPreset SelectedMcpHostPreset => _selectedHostPreset;

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_isDisposed)
        {
            return;
        }

        _lastSnapshot = snapshot;
        _isBinding = true;
        try
        {
            ApplyActionsSnapshot(snapshot);
            ApplyMcpSnapshot(snapshot);
        }
        finally
        {
            _isBinding = false;
        }
    }

    public void Cleanup()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        CancelActiveTestRun();
        ActionsListPanel.Children.Clear();
        McpAuditListPanel.Children.Clear();
        _lastSnapshot = null;
    }

    private void CancelActiveTestRun()
    {
        _testRunVersion++;
        CancellationTokenSource? cts = _testRunCts;
        _testRunCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore.
        }
        finally
        {
            cts.Dispose();
        }
    }

    private Brush GetBrush(string resourceKey) => (Brush)FindResource(resourceKey);

    private static string TruncateForDisplay(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string trimmed = text.Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        int cut = maxLength;
        if (cut > 0 && char.IsHighSurrogate(trimmed[cut - 1]))
        {
            cut--;
        }

        return trimmed[..cut] + "…";
    }
}
