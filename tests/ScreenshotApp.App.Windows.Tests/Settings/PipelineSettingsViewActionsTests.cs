using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Pipeline;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class PipelineSettingsViewActionsTests
{
    [Fact]
    public void PipelineSettingsView_CustomActionsCrudTemplatesReorderAndBatBadButGuard_WorkEndToEnd()
    {
        RunOnStaThread(() =>
        {
            PipelineTestHost host = new(new AppSettingsSnapshot { IsProcessElevated = true });
            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Pipeline);
            try
            {
                window.Show();
                Assert.Equal(SettingsNavigationSection.Pipeline, window.ActiveSection);
                PipelineSettingsView view = Assert.IsType<PipelineSettingsView>(window.CurrentPipelineView);

                Assert.Equal(Visibility.Visible, view.PipelineElevatedBanner.Visibility);
                Assert.Equal(Visibility.Visible, view.ActionsEmptyHintText.Visibility);

                // 1. 打开新建表单 -> 套用 Python 模板 -> 保存
                Click(view.NewActionButton);
                Assert.Equal(Visibility.Visible, view.ActionEditorBorder.Visibility);
                Click(view.TemplatePythonButton);
                Assert.Equal("python", view.ActionExecutableTextBox.Text);
                Assert.Contains("{meta_file}", view.ActionArgumentsTextBox.Text, StringComparison.Ordinal);

                Click(view.SaveActionButton);
                Assert.Equal(Visibility.Collapsed, view.ActionEditorBorder.Visibility);
                Assert.Single(host.Snapshot.PipelinePreferences.CustomActions);
                string firstId = host.Snapshot.PipelinePreferences.CustomActions[0].Id;

                // 2. 再建第 2 条：先测试 .bat 含 {window} 的 BatBadBut 强拦截与 {files} 内嵌拦截
                Click(view.NewActionButton);
                Click(view.TemplatePowerShellButton);
                Assert.Equal("pwsh", view.ActionExecutableTextBox.Text);
                Click(view.TemplateCliToolButton);
                Assert.Equal("oxipng", view.ActionExecutableTextBox.Text);

                view.ActionNameTextBox.Text = "危险批处理";
                view.ActionExecutableTextBox.Text = @"C:\tools\hook.bat";
                view.ActionArgumentsTextBox.Text = "{window}";
                Assert.Equal(Visibility.Visible, view.ActionValidationErrorBorder.Visibility);
                Assert.Contains("CVE-2024-24576", view.ActionValidationErrorText.Text, StringComparison.Ordinal);

                Click(view.SaveActionButton);
                Assert.Single(host.Snapshot.PipelinePreferences.CustomActions);
                Assert.Equal(Visibility.Visible, view.ActionEditorBorder.Visibility);

                // {files} 非独立参数项同样被拦截
                view.ActionExecutableTextBox.Text = "python";
                view.ActionArgumentsTextBox.Text = "--input={files}";
                Assert.Equal(Visibility.Visible, view.ActionValidationErrorBorder.Visibility);
                Assert.Contains("{files}", view.ActionValidationErrorText.Text, StringComparison.Ordinal);
                Click(view.SaveActionButton);
                Assert.Single(host.Snapshot.PipelinePreferences.CustomActions);

                // 改为合法参数并保存为第 2 条动作
                view.ActionNameTextBox.Text = "第二动作";
                view.ActionArgumentsTextBox.Text = $"script.py{Environment.NewLine}{{files}}";
                view.ScopeQueueRadio.IsChecked = true;
                Click(view.SaveActionButton);
                Assert.Equal(2, host.Snapshot.PipelinePreferences.CustomActions.Count);
                string secondId = host.Snapshot.PipelinePreferences.CustomActions[1].Id;

                // 3. 上移第 2 条动作到第 1 位
                Click(FindControlByTag<Button>(view.ActionsListPanel, $"action-up:{secondId}"));
                Assert.Equal(secondId, host.Snapshot.PipelinePreferences.CustomActions[0].Id);
                Assert.Equal(firstId, host.Snapshot.PipelinePreferences.CustomActions[1].Id);

                // 下移回原位
                Click(FindControlByTag<Button>(view.ActionsListPanel, $"action-down:{secondId}"));
                Assert.Equal(firstId, host.Snapshot.PipelinePreferences.CustomActions[0].Id);

                // 4. 切换启用开关
                CheckBox toggle = FindControlByTag<CheckBox>(view.ActionsListPanel, $"action-toggle:{secondId}");
                toggle.IsChecked = false;
                Assert.False(host.Snapshot.PipelinePreferences.CustomActions[1].Enabled);

                // 5. 编辑既有动作并保存
                Click(FindControlByTag<Button>(view.ActionsListPanel, $"action-edit:{secondId}"));
                Assert.Equal(Visibility.Visible, view.ActionEditorBorder.Visibility);
                view.ActionNameTextBox.Text = "已重命名动作";
                Click(view.SaveActionButton);
                Assert.Equal("已重命名动作", host.Snapshot.PipelinePreferences.CustomActions[1].Name);

                // 6. 删除动作
                Click(FindControlByTag<Button>(view.ActionsListPanel, $"action-delete:{secondId}"));
                CustomActionConfig remaining = Assert.Single(host.Snapshot.PipelinePreferences.CustomActions);
                Assert.Equal(firstId, remaining.Id);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PipelineSettingsView_TestRunButton_DisplaysExitCodeElapsedAndStdoutWithoutTouchingClipboard()
    {
        RunOnStaThread(() =>
        {
            CustomActionConfig action = new CustomActionConfig
            {
                Id = "act-test",
                Name = "测试脚本",
                Executable = "python",
                Arguments = ["echo.py", "{file}"],
                CopyStdoutToClipboard = true
            }.Normalize();

            PipelineTestHost host = new(new AppSettingsSnapshot
            {
                PipelinePreferences = new PipelinePreferences { CustomActions = [action] }
            })
            {
                NextTestRunResult = new CustomActionTestRunResult(
                    Succeeded: true,
                    Status: CustomActionExecutionStatus.Succeeded,
                    ExitCode: 0,
                    Elapsed: TimeSpan.FromMilliseconds(42),
                    StandardOutput: "https://example.local/ok.png",
                    StandardError: string.Empty,
                    StandardOutputTruncated: false,
                    StandardErrorTruncated: false)
            };

            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Pipeline);
            try
            {
                window.Show();
                PipelineSettingsView view = Assert.IsType<PipelineSettingsView>(window.CurrentPipelineView);

                Click(FindControlByTag<Button>(view.ActionsListPanel, "action-test:act-test"));
                PumpDispatcher();

                Assert.Equal(1, host.TestRunCallCount);
                Assert.Empty(host.CopiedTexts);
                Assert.Equal(Visibility.Visible, view.ActionTestFeedbackBorder.Visibility);
                Assert.Contains("测试运行成功", view.ActionTestFeedbackTitleText.Text, StringComparison.Ordinal);
                Assert.Contains("退出码：0", view.ActionTestFeedbackDetailText.Text, StringComparison.Ordinal);
                Assert.Contains("42 ms", view.ActionTestFeedbackDetailText.Text, StringComparison.Ordinal);
                Assert.Contains("https://example.local/ok.png", view.ActionTestFeedbackDetailText.Text, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task CustomActionCoordinator_ExecuteTestRunAsync_UsesTemporaryPngCleansUpAndNeverTouchesClipboardOrQueue()
    {
        string queueDir = Path.Combine(Path.GetTempPath(), $"SnapLoom_QueueIso_{Guid.NewGuid():N}");
        Directory.CreateDirectory(queueDir);
        try
        {
            DiskQueueImageStore store = new(queueDir);
            StagingQueueController queue = new(store);
            SpyClipboardService clipboard = new();
            CapturingActionRunner runner = new();

            using CustomActionCoordinator coordinator = new(
                preferencesProvider: () => new PipelinePreferences(),
                imageStore: store,
                stagingQueue: queue,
                runner: runner,
                clipboardService: clipboard);

            CustomActionConfig action = new CustomActionConfig
            {
                Id = "iso-test",
                Name = "沙盒验证",
                Executable = "tool.exe",
                Arguments = ["{file}", "{meta_file}"],
                CopyStdoutToClipboard = true
            }.Normalize();

            CustomActionTestRunResult result = await coordinator.ExecuteTestRunAsync(action);

            Assert.True(result.Succeeded);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("sample-stdout", result.StandardOutput);
            Assert.Equal(0, clipboard.SetTextCalls);
            Assert.Equal(0, queue.Count);
            Assert.True(runner.ObservedFileExistedDuringRun);
            Assert.False(File.Exists(runner.CapturedFilePath!));
        }
        finally
        {
            try { Directory.Delete(queueDir, recursive: true); } catch { }
        }
    }

    internal static void PumpDispatcher()
    {
        DispatcherFrame frame = new();
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        Dispatcher.PushFrame(frame);
    }

    internal static T FindControlByTag<T>(DependencyObject root, string expectedTag) where T : FrameworkElement
    {
        Queue<DependencyObject> queue = new();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            DependencyObject current = queue.Dequeue();
            if (current is T match && string.Equals(match.Tag as string, expectedTag, StringComparison.Ordinal))
            {
                return match;
            }

            if (current is Panel panel)
            {
                foreach (UIElement child in panel.Children)
                {
                    queue.Enqueue(child);
                }
            }
            else if (current is Decorator decorator && decorator.Child is not null)
            {
                queue.Enqueue(decorator.Child);
            }
            else if (current is ContentControl { Content: DependencyObject contentObj })
            {
                queue.Enqueue(contentObj);
            }
            else
            {
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                {
                    queue.Enqueue(VisualTreeHelper.GetChild(current, i));
                }
            }
        }

        throw new InvalidOperationException($"Control<{typeof(T).Name}> with Tag '{expectedTag}' not found.");
    }

    internal sealed class PipelineTestHost
    {
        public AppSettingsSnapshot Snapshot { get; set; }
        public List<string> CopiedTexts { get; } = [];
        public int TestRunCallCount { get; private set; }
        public int ClearSilenceCallCount { get; private set; }
        public int ClearAuditCallCount { get; private set; }
        public bool NextCopySucceeds { get; set; } = true;
        public CustomActionTestRunResult NextTestRunResult { get; set; } = new(true, CustomActionExecutionStatus.Succeeded, 0, TimeSpan.FromMilliseconds(10), "ok", string.Empty, false, false);
        public SettingsWindowBridge Bridge { get; }

        public PipelineTestHost(AppSettingsSnapshot initialSnapshot)
        {
            Snapshot = initialSnapshot;
            Bridge = new SettingsWindowBridge
            {
                GetSnapshot = () => Snapshot,
                TryApplyCaptureHotkey = static _ => (true, string.Empty),
                SetIdleDestroyTimeout = static _ => { },
                DestroyWarmWindowsNow = static () => { },
                SetStartupEnabled = static _ => (true, null),
                TogglePrivilegeMode = static () => { },
                OpenConfigDirectory = static () => { },
                UpdateQueuePreferences = static _ => { },
                ShowQueueDock = static () => { },
                ClearQueue = static () => { },
                UpdateScrollingPreferences = static _ => { },
                UpdatePinPreferences = static _ => { },
                SavePinWorkspace = static () => { },
                RestorePinWorkspace = static () => { },
                ClearPinWorkspace = static () => { },
                DockAllPins = static () => { },
                UndockAllPins = static () => { },
                DisableAllPinClickThrough = static () => { },
                UpdatePrivacyPreferences = static _ => { },
                UpdatePipelinePreferences = prefs =>
                {
                    Snapshot = Snapshot with { PipelinePreferences = prefs };
                    Bridge!.NotifyStateChanged();
                },
                TestRunCustomAction = (_, _) =>
                {
                    TestRunCallCount++;
                    return Task.FromResult(NextTestRunResult);
                },
                UpdateMcpPreferences = prefs =>
                {
                    McpBridgeRuntimeStatus status = prefs.Enabled ? McpBridgeRuntimeStatus.Running : McpBridgeRuntimeStatus.Disabled;
                    Snapshot = Snapshot with { McpPreferences = prefs, McpRuntimeStatus = status };
                    Bridge!.NotifyStateChanged();
                },
                CopyTextToClipboard = text =>
                {
                    if (!NextCopySucceeds)
                    {
                        return false;
                    }

                    CopiedTexts.Add(text);
                    return true;
                },
                ClearMcpSilence = () =>
                {
                    ClearSilenceCallCount++;
                    Snapshot = Snapshot with { IsMcpSilenced = false, McpSilenceRemainingSeconds = 0 };
                    Bridge!.NotifyStateChanged();
                },
                ClearMcpAudit = () =>
                {
                    ClearAuditCallCount++;
                    Snapshot = Snapshot with { McpAuditEntries = [] };
                    Bridge!.NotifyStateChanged();
                }
            };
        }
    }

    private sealed class SpyClipboardService : IClipboardService
    {
        public int SetTextCalls { get; private set; }
        public bool SetImagePng(ReadOnlySpan<byte> pngBytes) => true;
        public bool SetImage(ReadOnlySpan<byte> bgra32Pixels, int width, int height, int stride, ReadOnlySpan<byte> pngBytes) => true;
        public bool SetFileDropList(IReadOnlyList<string> filePaths) => true;
        public bool SetText(string text) { SetTextCalls++; return true; }
        public bool TryGetImage(out ClipboardImageData? imageData) { imageData = null; return false; }
    }

    private sealed class CapturingActionRunner : ICustomActionRunner
    {
        public string? CapturedFilePath { get; private set; }
        public bool ObservedFileExistedDuringRun { get; private set; }

        public Task<CustomActionExecutionResult> RunAsync(CustomActionExecutionRequest request, CancellationToken cancellationToken = default)
        {
            CapturedFilePath = request.Arguments.Count > 0 ? request.Arguments[0] : null;
            ObservedFileExistedDuringRun = !string.IsNullOrEmpty(CapturedFilePath) && File.Exists(CapturedFilePath);
            return Task.FromResult(new CustomActionExecutionResult
            {
                Status = CustomActionExecutionStatus.Succeeded,
                ExitCode = 0,
                StandardOutput = "sample-stdout",
                Elapsed = TimeSpan.FromMilliseconds(15)
            });
        }

        public void Dispose() { }
    }
}
