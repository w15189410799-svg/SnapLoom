using System.Text.Json.Nodes;
using System.Windows;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Core.Settings;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.PipelineSettingsViewActionsTests;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class PipelineSettingsViewMcpTests
{
    [Fact]
    public void PipelineSettingsView_McpDualTogglesTimeoutHostSnippetsSilenceAndAudit_WorkAccurately()
    {
        RunOnStaThread(() =>
        {
            const string mcpExePath = @"C:\Tools\SnapLoom\mcp\SnapLoom.Mcp.exe";
            PipelineTestHost host = new(new AppSettingsSnapshot
            {
                IsProcessElevated = true,
                McpPreferences = new McpPreferences { Enabled = false, AllowCaptureRequests = false, DefaultCaptureTimeoutSeconds = 60 },
                McpRuntimeStatus = McpBridgeRuntimeStatus.Disabled,
                IsMcpSilenced = true,
                McpSilenceRemainingSeconds = 240,
                McpBridgeExecutablePath = mcpExePath,
                IsMcpBridgeExecutablePresent = false,
                McpAuditEntries =
                [
                    new McpAuditEntry(DateTimeOffset.UtcNow, "Antigravity", "list_staged_captures", "ok", "Listed 2"),
                    new McpAuditEntry(DateTimeOffset.UtcNow.AddSeconds(-10), "Cursor", "request_user_capture", "user_declined", "User declined")
                ]
            });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Pipeline);
            try
            {
                window.Show();
                PipelineSettingsView view = Assert.IsType<PipelineSettingsView>(window.CurrentPipelineView);

                // 1. 初始态：未启用、双层子开关禁用、高权限警告可见、缺失可执行文件提示可见
                Assert.Equal("未启用", view.McpStatusText.Text);
                Assert.Equal(Visibility.Visible, view.McpElevatedWarningBanner.Visibility);
                Assert.Equal(Visibility.Visible, view.McpExecutableMissingBanner.Visibility);
                Assert.False(view.McpEnabledToggle.IsChecked);
                Assert.False(view.McpAllowCaptureToggle.IsEnabled);
                Assert.False(view.McpCaptureTimeoutTextBox.IsEnabled);

                // 2. 打开总开关 -> 运行中，启用第二层交互截屏开关
                view.McpEnabledToggle.IsChecked = true;
                Assert.True(host.Snapshot.McpPreferences.Enabled);
                Assert.Equal("运行中", view.McpStatusText.Text);
                Assert.True(view.McpAllowCaptureToggle.IsEnabled);

                // 3. 打开第二层开关 -> 超时设置解锁；非法值拦截，合法值持久化
                view.McpAllowCaptureToggle.IsChecked = true;
                Assert.True(host.Snapshot.McpPreferences.AllowCaptureRequests);
                Assert.True(view.McpCaptureTimeoutTextBox.IsEnabled);

                view.McpCaptureTimeoutTextBox.Text = "5";
                Click(view.ApplyMcpTimeoutButton);
                Assert.Equal(60, host.Snapshot.McpPreferences.DefaultCaptureTimeoutSeconds);

                view.McpCaptureTimeoutTextBox.Text = "90";
                Click(view.ApplyMcpTimeoutButton);
                Assert.Equal(90, host.Snapshot.McpPreferences.DefaultCaptureTimeoutSeconds);

                // 4. 宿主配置切换 + 复制（缺失 exe 时带友好提示；存在后切换 Antigravity 严格无 type 字段）
                view.HostCursorRadio.IsChecked = true;
                Assert.Equal(McpClientHostPreset.Cursor, view.SelectedMcpHostPreset);
                Click(view.CopyMcpConfigButton);
                Assert.Single(host.CopiedTexts);
                Assert.Contains("尚未检测到", view.McpCopyFeedbackText.Text, StringComparison.Ordinal);

                host.Snapshot = host.Snapshot with { IsMcpBridgeExecutablePresent = true };
                host.Bridge.NotifyStateChanged();
                Assert.Equal(Visibility.Collapsed, view.McpExecutableMissingBanner.Visibility);

                view.HostAntigravityRadio.IsChecked = true;
                Assert.Equal(McpClientHostPreset.Antigravity, view.SelectedMcpHostPreset);
                Click(view.CopyMcpConfigButton);
                Assert.Equal(2, host.CopiedTexts.Count);
                Assert.DoesNotContain("\"type\"", host.CopiedTexts[1], StringComparison.OrdinalIgnoreCase);

                JsonObject parsed = JsonNode.Parse(host.CopiedTexts[1])!.AsObject();
                Assert.Equal(mcpExePath, parsed["mcpServers"]!["snaploom"]!["command"]!.GetValue<string>());

                // 5. 熔断静默解除与审计清空
                Assert.Equal(Visibility.Visible, view.McpSilenceBanner.Visibility);
                Assert.Contains("240", view.McpSilenceRemainingText.Text, StringComparison.Ordinal);
                Click(view.ClearMcpSilenceButton);
                Assert.Equal(1, host.ClearSilenceCallCount);
                Assert.Equal(Visibility.Collapsed, view.McpSilenceBanner.Visibility);

                Assert.Equal(2, view.McpAuditListPanel.Children.Count);
                Assert.Equal(Visibility.Collapsed, view.McpAuditEmptyText.Visibility);
                Click(view.ClearMcpAuditButton);
                Assert.Equal(1, host.ClearAuditCallCount);
                Assert.Empty(view.McpAuditListPanel.Children);
                Assert.Equal(Visibility.Visible, view.McpAuditEmptyText.Visibility);
                Assert.False(view.ClearMcpAuditButton.IsEnabled);

                // 6. 启动失败态展示红色状态徽章与错误横幅
                host.Snapshot = host.Snapshot with
                {
                    McpRuntimeStatus = McpBridgeRuntimeStatus.Faulted,
                    McpLastError = "Named pipe instance already exists."
                };
                host.Bridge.NotifyStateChanged();
                Assert.Equal("启动失败", view.McpStatusText.Text);
                Assert.Equal(Visibility.Visible, view.McpErrorBanner.Visibility);
                Assert.Contains("Named pipe", view.McpErrorText.Text, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SettingsWindow_CloseAfterPipelinePage_ClearsViewReferencesAndSubscribersCompletely()
    {
        RunOnStaThread(() =>
        {
            PipelineTestHost host = new(new AppSettingsSnapshot
            {
                PipelinePreferences = new PipelinePreferences
                {
                    CustomActions =
                    [
                        new CustomActionConfig { Id = "a1", Name = "动作1", Executable = "python", Arguments = ["a.py"] }.Normalize()
                    ]
                },
                McpAuditEntries =
                [
                    new McpAuditEntry(DateTimeOffset.UtcNow, "Claude Desktop", "list_staged_captures", "ok", "Listed 1")
                ]
            });

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Pipeline);
            window.Show();

            PipelineSettingsView view = Assert.IsType<PipelineSettingsView>(window.CurrentPipelineView);
            Assert.Single(view.ActionsListPanel.Children);
            Assert.Single(view.McpAuditListPanel.Children);
            Assert.True(host.Bridge.HasStateChangedSubscribers);

            window.Close();

            Assert.Null(window.CurrentPipelineView);
            Assert.Empty(view.ActionsListPanel.Children);
            Assert.Empty(view.McpAuditListPanel.Children);
            Assert.False(host.Bridge.HasStateChangedSubscribers);
        });
    }
}
