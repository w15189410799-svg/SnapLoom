using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class PipelineSettingsView
{
    private McpClientHostPreset _selectedHostPreset = McpClientHostPreset.ClaudeDesktop;

    private void ApplyMcpSnapshot(AppSettingsSnapshot snapshot)
    {
        McpPreferences mcp = (snapshot.McpPreferences ?? new McpPreferences()).Normalize();

        ApplyMcpStatusBadge(snapshot.McpRuntimeStatus);

        if (snapshot.McpRuntimeStatus == McpBridgeRuntimeStatus.Faulted &&
            !string.IsNullOrWhiteSpace(snapshot.McpLastError))
        {
            McpErrorText.Text = $"本地 MCP 管道启动失败：{snapshot.McpLastError}";
            McpErrorBanner.Visibility = Visibility.Visible;
        }
        else
        {
            McpErrorBanner.Visibility = Visibility.Collapsed;
        }

        McpElevatedWarningBanner.Visibility = snapshot.IsProcessElevated
            ? Visibility.Visible
            : Visibility.Collapsed;

        McpEnabledToggle.IsChecked = mcp.Enabled;
        McpAllowCaptureToggle.IsChecked = mcp.AllowCaptureRequests;
        McpAllowCaptureToggle.IsEnabled = mcp.Enabled;

        bool canEditTimeout = mcp.Enabled && mcp.AllowCaptureRequests;
        McpCaptureTimeoutTextBox.IsEnabled = canEditTimeout;
        ApplyMcpTimeoutButton.IsEnabled = canEditTimeout;
        if (!McpCaptureTimeoutTextBox.IsKeyboardFocused)
        {
            McpCaptureTimeoutTextBox.Text = mcp.DefaultCaptureTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        }

        UpdateMcpConfigPreview(snapshot);
        RenderMcpSilenceAndAudit(snapshot);
    }

    private void ApplyMcpStatusBadge(McpBridgeRuntimeStatus status)
    {
        switch (status)
        {
            case McpBridgeRuntimeStatus.Running:
                McpStatusBadge.Background = GetBrush("SettingsSuccessBgBrush");
                McpStatusBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x22, 0xC5, 0x5E));
                McpStatusText.Foreground = GetBrush("SettingsSuccessBrush");
                McpStatusText.Text = "运行中";
                break;

            case McpBridgeRuntimeStatus.Faulted:
                McpStatusBadge.Background = GetBrush("SettingsDangerBgBrush");
                McpStatusBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xEF, 0x44, 0x44));
                McpStatusText.Foreground = GetBrush("SettingsDangerBrush");
                McpStatusText.Text = "启动失败";
                break;

            default:
                McpStatusBadge.Background = GetBrush("SettingsSubCardBgBrush");
                McpStatusBadge.BorderBrush = GetBrush("SettingsCardBorderBrush");
                McpStatusText.Foreground = GetBrush("SettingsTextSecondaryBrush");
                McpStatusText.Text = "未启用";
                break;
        }
    }

    private void UpdateMcpConfigPreview(AppSettingsSnapshot snapshot)
    {
        string exePath = string.IsNullOrWhiteSpace(snapshot.McpBridgeExecutablePath)
            ? Path.Combine(AppContext.BaseDirectory, "mcp", "SnapLoom.Mcp.exe")
            : snapshot.McpBridgeExecutablePath.Trim();

        McpHostHintText.Text = McpClientConfigSnippetGenerator.GetConfigLocationHint(_selectedHostPreset);
        McpConfigPreviewTextBox.Text = McpClientConfigSnippetGenerator.GenerateJson(_selectedHostPreset, exePath);

        if (snapshot.IsMcpBridgeExecutablePresent)
        {
            McpExecutableMissingBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            McpExecutableMissingText.Text =
                $"提示：未在预期路径检测到 SnapLoom.Mcp.exe（{exePath}）。若处于源码运行模式，请先运行 publish.ps1 生成独立 mcp\\ 目录后再配置客户端。";
            McpExecutableMissingBanner.Visibility = Visibility.Visible;
        }
    }

    private void RenderMcpSilenceAndAudit(AppSettingsSnapshot snapshot)
    {
        if (snapshot.IsMcpSilenced && snapshot.McpSilenceRemainingSeconds > 0)
        {
            McpSilenceRemainingText.Text =
                $"已触发连续拒接或手动静默保护，约 {snapshot.McpSilenceRemainingSeconds} 秒后自动恢复（期间自动拒绝 AI 截屏请求）。";
            McpSilenceBanner.Visibility = Visibility.Visible;
        }
        else
        {
            McpSilenceBanner.Visibility = Visibility.Collapsed;
        }

        McpAuditListPanel.Children.Clear();
        IReadOnlyList<McpAuditEntry> entries = snapshot.McpAuditEntries ?? [];
        if (entries.Count == 0)
        {
            McpAuditEmptyText.Visibility = Visibility.Visible;
            ClearMcpAuditButton.IsEnabled = false;
            return;
        }

        McpAuditEmptyText.Visibility = Visibility.Collapsed;
        ClearMcpAuditButton.IsEnabled = true;

        int count = Math.Min(entries.Count, McpCaptureGuard.MaxAuditEntries);
        for (int i = 0; i < count; i++)
        {
            McpAuditListPanel.Children.Add(BuildAuditRow(entries[i]));
        }
    }

    private Border BuildAuditRow(McpAuditEntry entry)
    {
        string localTime = entry.TimestampUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        bool isOk = string.Equals(entry.Status, "ok", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry.Status, "captured", StringComparison.OrdinalIgnoreCase);

        Border statusBadge = new()
        {
            Style = (Style)FindResource("SettingsBadgeBorderStyle"),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(0, 0, 8, 0),
            Background = GetBrush(isOk ? "SettingsSuccessBgBrush" : "SettingsWarningBgBrush"),
            Child = new TextBlock
            {
                Text = entry.Status,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = GetBrush(isOk ? "SettingsSuccessBrush" : "SettingsWarningBrush")
            }
        };

        DockPanel topRow = new() { LastChildFill = true };
        TextBlock timeText = new()
        {
            Text = localTime,
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 11,
            Foreground = GetBrush("SettingsTextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        DockPanel.SetDock(timeText, Dock.Left);
        DockPanel.SetDock(statusBadge, Dock.Right);

        TextBlock titleText = new()
        {
            Text = $"{entry.ClientName} · {entry.ToolName}",
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = GetBrush("SettingsTextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        topRow.Children.Add(timeText);
        topRow.Children.Add(statusBadge);
        topRow.Children.Add(titleText);

        StackPanel content = new();
        content.Children.Add(topRow);
        if (!string.IsNullOrWhiteSpace(entry.Summary))
        {
            content.Children.Add(new TextBlock
            {
                Text = entry.Summary,
                FontSize = 11,
                Foreground = GetBrush("SettingsTextSecondaryBrush"),
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        return new Border
        {
            Background = GetBrush("SettingsSubCardBgBrush"),
            BorderBrush = GetBrush("SettingsCardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 6),
            Child = content
        };
    }

    private void OnMcpEnabledToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding || _isDisposed)
        {
            return;
        }

        McpPreferences current = (_lastSnapshot?.McpPreferences ?? new McpPreferences()).Normalize();
        bool enabled = McpEnabledToggle.IsChecked == true;
        McpAllowCaptureToggle.IsEnabled = enabled;
        bool canEditTimeout = enabled && (McpAllowCaptureToggle.IsChecked == true);
        McpCaptureTimeoutTextBox.IsEnabled = canEditTimeout;
        ApplyMcpTimeoutButton.IsEnabled = canEditTimeout;

        _bridge.UpdateMcpPreferences?.Invoke(current with { Enabled = enabled });
    }

    private void OnMcpAllowCaptureToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding || _isDisposed)
        {
            return;
        }

        McpPreferences current = (_lastSnapshot?.McpPreferences ?? new McpPreferences()).Normalize();
        bool allow = McpAllowCaptureToggle.IsChecked == true;
        bool canEditTimeout = current.Enabled && allow;
        McpCaptureTimeoutTextBox.IsEnabled = canEditTimeout;
        ApplyMcpTimeoutButton.IsEnabled = canEditTimeout;

        _bridge.UpdateMcpPreferences?.Invoke(current with { AllowCaptureRequests = allow });
    }

    private void OnApplyMcpTimeoutClick(object sender, RoutedEventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        if (!int.TryParse(McpCaptureTimeoutTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds) ||
            seconds < McpPreferences.MinCaptureTimeoutSeconds ||
            seconds > McpPreferences.MaxCaptureTimeoutSeconds)
        {
            McpTimeoutFeedbackText.Foreground = GetBrush("SettingsWarningBrush");
            McpTimeoutFeedbackText.Text =
                $"请输入 {McpPreferences.MinCaptureTimeoutSeconds} 至 {McpPreferences.MaxCaptureTimeoutSeconds} 之间的整数秒数。";
            return;
        }

        McpPreferences current = (_lastSnapshot?.McpPreferences ?? new McpPreferences()).Normalize();
        _bridge.UpdateMcpPreferences?.Invoke(current with { DefaultCaptureTimeoutSeconds = seconds });
        McpTimeoutFeedbackText.Foreground = GetBrush("SettingsSuccessBrush");
        McpTimeoutFeedbackText.Text = $"已更新为 {seconds} 秒。";
    }

    private void OnMcpHostPresetChecked(object sender, RoutedEventArgs e)
    {
        if (_isDisposed || !IsLoaded && _lastSnapshot is null)
        {
            if (ReferenceEquals(sender, HostCursorRadio))
            {
                _selectedHostPreset = McpClientHostPreset.Cursor;
            }
            else if (ReferenceEquals(sender, HostAntigravityRadio))
            {
                _selectedHostPreset = McpClientHostPreset.Antigravity;
            }
            else
            {
                _selectedHostPreset = McpClientHostPreset.ClaudeDesktop;
            }

            return;
        }

        if (ReferenceEquals(sender, HostCursorRadio))
        {
            _selectedHostPreset = McpClientHostPreset.Cursor;
        }
        else if (ReferenceEquals(sender, HostAntigravityRadio))
        {
            _selectedHostPreset = McpClientHostPreset.Antigravity;
        }
        else
        {
            _selectedHostPreset = McpClientHostPreset.ClaudeDesktop;
        }

        McpCopyFeedbackText.Text = string.Empty;
        if (_lastSnapshot is not null)
        {
            UpdateMcpConfigPreview(_lastSnapshot);
        }
    }

    private void OnCopyMcpConfigClick(object sender, RoutedEventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        string json = McpConfigPreviewTextBox.Text;
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        bool copied = _bridge.CopyTextToClipboard?.Invoke(json) ?? false;
        if (!copied)
        {
            McpCopyFeedbackText.Foreground = GetBrush("SettingsDangerBrush");
            McpCopyFeedbackText.Text = "写入剪贴板失败，请稍后重试。";
            return;
        }

        string hostName = McpClientConfigSnippetGenerator.GetHostDisplayName(_selectedHostPreset);
        bool exeExists = _lastSnapshot?.IsMcpBridgeExecutablePresent ?? false;
        McpCopyFeedbackText.Foreground = GetBrush(exeExists ? "SettingsSuccessBrush" : "SettingsWarningBrush");
        McpCopyFeedbackText.Text = exeExists
            ? $"已复制 {hostName} 配置到剪贴板。"
            : $"已复制 {hostName} 配置（提示：尚未检测到 mcp\\SnapLoom.Mcp.exe）。";
    }

    private void OnClearMcpSilenceClick(object sender, RoutedEventArgs e)
    {
        if (!_isDisposed)
        {
            _bridge.ClearMcpSilence?.Invoke();
        }
    }

    private void OnClearMcpAuditClick(object sender, RoutedEventArgs e)
    {
        if (!_isDisposed)
        {
            _bridge.ClearMcpAudit?.Invoke();
        }
    }
}
