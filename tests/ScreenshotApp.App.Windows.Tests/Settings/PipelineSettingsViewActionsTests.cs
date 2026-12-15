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
    public void PipelineSettingsView_CustomActionMediaScope_PreservesScopeBadgesAndBlocksRecordingOcrPlaceholders()
    {
        RunOnStaThread(() =>
        {
            PipelineTestHost host = new(new AppSettingsSnapshot());
            SettingsWindow window = new(host.Bridge, SettingsNavigationSection.Pipeline);
            try
            {
                window.Show();
                PipelineSettingsView view = Assert.IsType<PipelineSettingsView>(window.CurrentPipelineView);

                // 1. 新建「仅静图」默认动作 -> 卡片无多余媒体徽章
                Click(view.NewActionButton);
                Assert.True(view.MediaScopeImageOnlyRadio.IsChecked);
                view.ActionNameTextBox.Text = "静图上传";
                view.ActionExecutableTextBox.Text = "python";
                view.ActionArgumentsTextBox.Text = $"upload.py{Environment.NewLine}{{file}}";
                Click(view.SaveActionButton);

                CustomActionConfig imgAction = Assert.Single(host.Snapshot.PipelinePreferences.CustomActions);
                Assert.Equal(CustomActionMediaScope.ImageOnly, imgAction.MediaScope);
                Assert.Throws<InvalidOperationException>(() =>
                    FindControlByTag<Border>(view.ActionsListPanel, $"action-media-badge:{imgAction.Id}"));

                // 2. 新建「仅录屏」动作且参数含 {ocr} -> 切换单选即刻显示安全拦截错误并阻止保存
                Click(view.NewActionButton);
                view.ActionNameTextBox.Text = "录屏上传";
                view.ActionExecutableTextBox.Text = "python";
                view.ActionArgumentsTextBox.Text = $"upload.py{Environment.NewLine}{{file}}{Environment.NewLine}{{ocr}}";
                view.MediaScopeRecordingOnlyRadio.IsChecked = true;

                Assert.Equal(Visibility.Visible, view.ActionValidationErrorBorder.Visibility);
                Assert.Contains("OCR", view.ActionValidationErrorText.Text, StringComparison.OrdinalIgnoreCase);

                Click(view.SaveActionButton);
                Assert.Single(host.Snapshot.PipelinePreferences.CustomActions);
                Assert.Equal(Visibility.Visible, view.ActionEditorBorder.Visibility);

                // 同样拦截 {ocr_file}
                view.ActionArgumentsTextBox.Text = $"upload.py{Environment.NewLine}{{ocr_file}}";
                Assert.Equal(Visibility.Visible, view.ActionValidationErrorBorder.Visibility);
                Click(view.SaveActionButton);
                Assert.Single(host.Snapshot.PipelinePreferences.CustomActions);

                // 移除 OCR 占位符后成功保存为 RecordingOnly，并显示「仅录屏」徽章
                view.ActionArgumentsTextBox.Text = $"upload.py{Environment.NewLine}{{file}}";
                Assert.Equal(Visibility.Collapsed, view.ActionValidationErrorBorder.Visibility);
                Click(view.SaveActionButton);

                Assert.Equal(2, host.Snapshot.PipelinePreferences.CustomActions.Count);
                CustomActionConfig recAction = host.Snapshot.PipelinePreferences.CustomActions[1];
                Assert.Equal(CustomActionMediaScope.RecordingOnly, recAction.MediaScope);
                Border recBadge = FindControlByTag<Border>(view.ActionsListPanel, $"action-media-badge:{recAction.Id}");
                Assert.Equal("仅录屏", Assert.IsType<TextBlock>(recBadge.Child).Text);

                // 3. 编辑既有动作：回显 RecordingOnly -> 改名保存保留原值 -> 再改为 All 显示「静图+录屏」
                Click(FindControlByTag<Button>(view.ActionsListPanel, $"action-edit:{recAction.Id}"));
                Assert.True(view.MediaScopeRecordingOnlyRadio.IsChecked);
                view.ActionNameTextBox.Text = "录屏上传 v2";
                Click(view.SaveActionButton);
                Assert.Equal(CustomActionMediaScope.RecordingOnly, host.Snapshot.PipelinePreferences.CustomActions[1].MediaScope);

                Click(FindControlByTag<Button>(view.ActionsListPanel, $"action-edit:{recAction.Id}"));
                view.MediaScopeAllRadio.IsChecked = true;
                Click(view.SaveActionButton);
                Assert.Equal(CustomActionMediaScope.All, host.Snapshot.PipelinePreferences.CustomActions[1].MediaScope);
                Border allBadge = FindControlByTag<Border>(view.ActionsListPanel, $"action-media-badge:{recAction.Id}");
                Assert.Equal("静图+录屏", Assert.IsType<TextBlock>(allBadge.Child).Text);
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

    [Fact]
    public void PipelineSettingsView_RetriggerAndCloseDuringInFlightTestRun_DoesNotDisposeTokenSourceBeforeWorkerExits()
    {
        RunOnStaThread(() =>
        {
            CustomActionConfig action = new CustomActionConfig
            {
                Id = "act-cts",
                Name = "长耗时测试动作",
                Executable = "python",
                Arguments = ["slow.py", "{file}"]
            }.Normalize();

            TaskCompletionSource<bool> firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> secondEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> releaseSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception? firstTokenError = null;
            Exception? secondTokenError = null;
            int invocation = 0;

            PipelineTestHost host = new(new AppSettingsSnapshot
            {
                PipelinePreferences = new PipelinePreferences { CustomActions = [action] }
            });
            SettingsWindowBridge bridge = new()
            {
                GetSnapshot = host.Bridge.GetSnapshot,
                TryApplyCaptureHotkey = host.Bridge.TryApplyCaptureHotkey,
                SetIdleDestroyTimeout = host.Bridge.SetIdleDestroyTimeout,
                DestroyWarmWindowsNow = host.Bridge.DestroyWarmWindowsNow,
                SetStartupEnabled = host.Bridge.SetStartupEnabled,
                TogglePrivilegeMode = host.Bridge.TogglePrivilegeMode,
                OpenConfigDirectory = host.Bridge.OpenConfigDirectory,
                UpdateQueuePreferences = host.Bridge.UpdateQueuePreferences,
                ShowQueueDock = host.Bridge.ShowQueueDock,
                ClearQueue = host.Bridge.ClearQueue,
                UpdateScrollingPreferences = host.Bridge.UpdateScrollingPreferences,
                UpdatePinPreferences = host.Bridge.UpdatePinPreferences,
                SavePinWorkspace = host.Bridge.SavePinWorkspace,
                RestorePinWorkspace = host.Bridge.RestorePinWorkspace,
                ClearPinWorkspace = host.Bridge.ClearPinWorkspace,
                DockAllPins = host.Bridge.DockAllPins,
                UndockAllPins = host.Bridge.UndockAllPins,
                DisableAllPinClickThrough = host.Bridge.DisableAllPinClickThrough,
                UpdatePrivacyPreferences = host.Bridge.UpdatePrivacyPreferences,
                TestRunCustomAction = (_, ct) =>
                {
                    int current = Interlocked.Increment(ref invocation);
                    return Task.Run(async () =>
                    {
                        TaskCompletionSource<bool> entered = current == 1 ? firstEntered : secondEntered;
                        TaskCompletionSource<bool> release = current == 1 ? releaseFirst : releaseSecond;
                        entered.TrySetResult(true);
                        await release.Task.ConfigureAwait(false);
                        try
                        {
                            Assert.NotNull(ct.WaitHandle);
                            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            Assert.True(linked.IsCancellationRequested);
                        }
                        catch (Exception ex)
                        {
                            if (current == 1)
                            {
                                firstTokenError = ex;
                            }
                            else
                            {
                                secondTokenError = ex;
                            }
                        }

                        return new CustomActionTestRunResult(
                            Succeeded: true,
                            Status: CustomActionExecutionStatus.Succeeded,
                            ExitCode: 0,
                            Elapsed: TimeSpan.FromMilliseconds(20),
                            StandardOutput: $"run-{current}",
                            StandardError: string.Empty,
                            StandardOutputTruncated: false,
                            StandardErrorTruncated: false);
                    });
                }
            };

            SettingsWindow window = new(bridge, SettingsNavigationSection.Pipeline);
            window.Show();
            PipelineSettingsView view = Assert.IsType<PipelineSettingsView>(window.CurrentPipelineView);

            // 1. 触发第一次测试运行，尚未退出时二次点击触发取消 -> 绝不可提前 Dispose 第一次的 CTS
            Click(FindControlByTag<Button>(view.ActionsListPanel, "action-test:act-cts"));
            Task firstRunTask = Assert.IsAssignableFrom<Task>(view.ActiveTestRunTask);
            Assert.True(firstEntered.Task.Wait(TimeSpan.FromSeconds(3)));

            Click(FindControlByTag<Button>(view.ActionsListPanel, "action-test:act-cts"));
            Task secondRunTask = Assert.IsAssignableFrom<Task>(view.ActiveTestRunTask);
            Assert.True(secondEntered.Task.Wait(TimeSpan.FromSeconds(3)));

            releaseFirst.TrySetResult(true);
            WaitTaskOnCurrentDispatcher(firstRunTask);
            Assert.Null(firstTokenError);

            // 2. 第二次测试仍在执行时直接关窗 -> Cleanup() 仅取消不提前 Dispose CTS
            window.Close();
            releaseSecond.TrySetResult(true);
            WaitTaskOnCurrentDispatcher(secondRunTask);
            Assert.Null(secondTokenError);
        });
    }

    internal static void WaitTaskOnCurrentDispatcher(Task task)
    {
        if (task.IsCompleted)
        {
            task.GetAwaiter().GetResult();
            return;
        }

        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        DispatcherFrame frame = new();
        _ = task.ContinueWith(
            _ => dispatcher.BeginInvoke(() => frame.Continue = false),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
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
