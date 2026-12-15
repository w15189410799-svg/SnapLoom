using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Pipeline;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Pipeline;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class PipelineSettingsView
{
    private string? _editingActionId;
    private bool _isEditingFormOpen;
    private bool _suppressFormValidation;

    private void ApplyActionsSnapshot(AppSettingsSnapshot snapshot)
    {
        PipelineElevatedBanner.Visibility = snapshot.IsProcessElevated ? Visibility.Visible : Visibility.Collapsed;
        IReadOnlyList<CustomActionConfig> actions = snapshot.PipelinePreferences?.CustomActions ?? [];

        ActionsListPanel.Children.Clear();
        ActionsEmptyHintText.Visibility = actions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < actions.Count; i++)
        {
            ActionsListPanel.Children.Add(BuildActionCard(actions[i], i, actions.Count));
        }
    }

    private Border BuildActionCard(CustomActionConfig action, int index, int totalCount)
    {
        string scopeLabel = action.TargetScope switch
        {
            CustomActionTargetScope.Single => "单图",
            CustomActionTargetScope.Queue => "队列",
            _ => "全部"
        };

        Border scopeBadge = new()
        {
            Style = (Style)FindResource("SettingsBadgeBorderStyle"),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(8, 0, 0, 0),
            Background = GetBrush("SettingsAccentSoftBrush"),
            Child = new TextBlock
            {
                Text = scopeLabel,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = GetBrush("SettingsAccentBrush")
            }
        };

        StackPanel titleLeft = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLeft.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(action.Name) ? "未命名动作" : action.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetBrush("SettingsTextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleLeft.Children.Add(scopeBadge);
        if (action.MediaScope != CustomActionMediaScope.ImageOnly)
        {
            string mediaScopeLabel = action.MediaScope == CustomActionMediaScope.RecordingOnly
                ? "仅录屏"
                : "静图+录屏";
            Border mediaBadge = new()
            {
                Style = (Style)FindResource("SettingsBadgeBorderStyle"),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(6, 0, 0, 0),
                Background = GetBrush("SettingsSuccessBgBrush"),
                Tag = $"action-media-badge:{action.Id}",
                Child = new TextBlock
                {
                    Text = mediaScopeLabel,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = GetBrush("SettingsSuccessBrush")
                }
            };
            titleLeft.Children.Add(mediaBadge);
        }

        CheckBox enableToggle = new()
        {
            Style = (Style)FindResource("SettingsToggleSwitchStyle"),
            IsChecked = action.Enabled,
            Tag = $"action-toggle:{action.Id}",
            ToolTip = "启用或停用此动作"
        };
        enableToggle.Checked += (_, _) => SetActionEnabled(action.Id, true);
        enableToggle.Unchecked += (_, _) => SetActionEnabled(action.Id, false);

        Grid headerGrid = new();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(titleLeft);
        Grid.SetColumn(enableToggle, 1);
        headerGrid.Children.Add(enableToggle);

        string argsSummary = action.Arguments.Count == 0
            ? action.Executable
            : $"{action.Executable} {string.Join(' ', action.Arguments)}";

        TextBlock commandText = new()
        {
            Text = TruncateForDisplay(argsSummary, 110),
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 11,
            Foreground = GetBrush("SettingsTextSecondaryBrush"),
            Margin = new Thickness(0, 4, 0, 8),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        WrapPanel buttonBar = new();
        buttonBar.Children.Add(CreateSmallButton("↑", $"action-up:{action.Id}", index > 0, "SettingsSecondaryButtonStyle", () => MoveAction(action.Id, -1)));
        buttonBar.Children.Add(CreateSmallButton("↓", $"action-down:{action.Id}", index < totalCount - 1, "SettingsSecondaryButtonStyle", () => MoveAction(action.Id, 1)));
        buttonBar.Children.Add(CreateSmallButton("编辑", $"action-edit:{action.Id}", true, "SettingsSecondaryButtonStyle", () => OpenEditorForAction(action)));
        buttonBar.Children.Add(CreateSmallButton("测试运行", $"action-test:{action.Id}", _bridge.TestRunCustomAction is not null, "SettingsSecondaryButtonStyle", () => { ActiveTestRunTask = StartTestRunAsync(action); }));
        buttonBar.Children.Add(CreateSmallButton("删除", $"action-delete:{action.Id}", true, "SettingsDangerButtonStyle", () => DeleteAction(action.Id)));

        StackPanel body = new();
        body.Children.Add(headerGrid);
        body.Children.Add(commandText);
        body.Children.Add(buttonBar);

        return new Border
        {
            Background = GetBrush("SettingsSubCardBgBrush"),
            BorderBrush = GetBrush("SettingsCardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 8),
            Child = body
        };
    }

    private Button CreateSmallButton(string content, string tag, bool isEnabled, string styleKey, Action onClick)
    {
        Button button = new()
        {
            Content = content,
            Tag = tag,
            IsEnabled = isEnabled,
            Style = (Style)FindResource(styleKey),
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 0, 6, 4)
        };
        button.Click += (_, _) => { if (!_isDisposed) { onClick(); } };
        return button;
    }

    private void OnNewActionClick(object sender, RoutedEventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        _editingActionId = null;
        _isEditingFormOpen = true;
        ActionEditorTitleText.Text = "新建自定义动作";
        PopulateEditorFields(new CustomActionConfig(), validateImmediately: false);
        ActionEditorBorder.Visibility = Visibility.Visible;
    }

    private void OpenEditorForAction(CustomActionConfig action)
    {
        _editingActionId = action.Id;
        _isEditingFormOpen = true;
        ActionEditorTitleText.Text = $"编辑动作：{action.Name}";
        PopulateEditorFields(action, validateImmediately: true);
        ActionEditorBorder.Visibility = Visibility.Visible;
    }

    private void OnApplyPythonTemplateClick(object sender, RoutedEventArgs e) => ApplyTemplateById("python-script");

    private void OnApplyPowerShellTemplateClick(object sender, RoutedEventArgs e) => ApplyTemplateById("powershell-file");

    private void OnApplyCliToolTemplateClick(object sender, RoutedEventArgs e) => ApplyTemplateById("png-compress-cli");

    private void ApplyTemplateById(string templateId)
    {
        CustomActionTemplate? template = CustomActionTemplates.FindById(templateId);
        if (template is null || _isDisposed)
        {
            return;
        }

        PopulateEditorFields(template.CreateConfig(), validateImmediately: true);
    }

    private void PopulateEditorFields(CustomActionConfig config, bool validateImmediately)
    {
        _suppressFormValidation = true;
        try
        {
            ActionNameTextBox.Text = config.Name;
            ActionExecutableTextBox.Text = config.Executable;
            ActionArgumentsTextBox.Text = config.Arguments.Count == 0
                ? string.Empty
                : string.Join(Environment.NewLine, config.Arguments);
            ActionWorkingDirTextBox.Text = config.WorkingDirectory ?? string.Empty;
            ScopeSingleRadio.IsChecked = config.TargetScope == CustomActionTargetScope.Single;
            ScopeQueueRadio.IsChecked = config.TargetScope == CustomActionTargetScope.Queue;
            ScopeBothRadio.IsChecked = config.TargetScope == CustomActionTargetScope.Both;
            MediaScopeImageOnlyRadio.IsChecked = config.MediaScope == CustomActionMediaScope.ImageOnly;
            MediaScopeRecordingOnlyRadio.IsChecked = config.MediaScope == CustomActionMediaScope.RecordingOnly;
            MediaScopeAllRadio.IsChecked = config.MediaScope == CustomActionMediaScope.All;
            EncodingUtf8Radio.IsChecked = config.OutputEncoding == CustomActionOutputEncoding.Utf8;
            EncodingSystemRadio.IsChecked = config.OutputEncoding == CustomActionOutputEncoding.SystemDefault;
            ActionTimeoutTextBox.Text = config.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            CopyStdoutCheckBox.IsChecked = config.CopyStdoutToClipboard;
            TrimNewlinesCheckBox.IsChecked = config.TrimTrailingNewlines;
        }
        finally
        {
            _suppressFormValidation = false;
        }

        if (validateImmediately)
        {
            _ = ValidateEditorAndDisplayError(out _);
        }
        else
        {
            ActionValidationErrorBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void OnActionFormFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressFormValidation && _isEditingFormOpen && !_isDisposed)
        {
            _ = ValidateEditorAndDisplayError(out _);
        }
    }

    private void OnActionMediaScopeChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressFormValidation && _isEditingFormOpen && !_isDisposed)
        {
            _ = ValidateEditorAndDisplayError(out _);
        }
    }

    private void OnBrowseExecutableClick(object sender, RoutedEventArgs e)
    {
        string? selected = _bridge.BrowseExecutableFile?.Invoke();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            ActionExecutableTextBox.Text = selected;
        }
    }

    private void OnBrowseWorkingDirClick(object sender, RoutedEventArgs e)
    {
        string? selected = _bridge.BrowseWorkingDirectory?.Invoke();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            ActionWorkingDirTextBox.Text = selected;
        }
    }

    private void OnCancelEditActionClick(object sender, RoutedEventArgs e)
    {
        _isEditingFormOpen = false;
        _editingActionId = null;
        ActionValidationErrorBorder.Visibility = Visibility.Collapsed;
        ActionEditorBorder.Visibility = Visibility.Collapsed;
    }

    private void OnSaveActionClick(object sender, RoutedEventArgs e)
    {
        if (_isDisposed || !ValidateEditorAndDisplayError(out CustomActionConfig? validated) || validated is null)
        {
            return;
        }

        List<CustomActionConfig> updated = [.. (_lastSnapshot?.PipelinePreferences?.CustomActions ?? [])];
        int existingIndex = _editingActionId is null
            ? -1
            : updated.FindIndex(a => string.Equals(a.Id, _editingActionId, StringComparison.OrdinalIgnoreCase));

        if (existingIndex >= 0)
        {
            updated[existingIndex] = validated with { Id = updated[existingIndex].Id, Enabled = updated[existingIndex].Enabled };
        }
        else
        {
            if (updated.Count >= PipelinePreferences.MaxActionsCount)
            {
                ShowValidationError($"自定义动作数量已达上限（最多 {PipelinePreferences.MaxActionsCount} 条），请先删除不需要的动作后再新建。");
                return;
            }

            updated.Add(validated.Normalize());
        }

        _isEditingFormOpen = false;
        _editingActionId = null;
        ActionValidationErrorBorder.Visibility = Visibility.Collapsed;
        ActionEditorBorder.Visibility = Visibility.Collapsed;
        _bridge.UpdatePipelinePreferences?.Invoke(new PipelinePreferences { CustomActions = updated }.Normalize());
    }

    private bool ValidateEditorAndDisplayError(out CustomActionConfig? candidate)
    {
        candidate = null;
        if (!int.TryParse(ActionTimeoutTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeoutSeconds))
        {
            ShowValidationError($"超时时间必须是 {CustomActionConfig.MinTimeoutSeconds} 至 {CustomActionConfig.MaxTimeoutSeconds} 之间的整数秒。");
            return false;
        }

        CustomActionConfig draft = new()
        {
            Id = _editingActionId ?? string.Empty,
            Name = ActionNameTextBox.Text.Trim(),
            Enabled = true,
            Executable = ActionExecutableTextBox.Text.Trim(),
            Arguments = ParseArgumentsText(ActionArgumentsTextBox.Text),
            WorkingDirectory = string.IsNullOrWhiteSpace(ActionWorkingDirTextBox.Text) ? null : ActionWorkingDirTextBox.Text.Trim(),
            TargetScope = ScopeSingleRadio.IsChecked == true
                ? CustomActionTargetScope.Single
                : ScopeQueueRadio.IsChecked == true
                    ? CustomActionTargetScope.Queue
                    : CustomActionTargetScope.Both,
            MediaScope = MediaScopeRecordingOnlyRadio.IsChecked == true
                ? CustomActionMediaScope.RecordingOnly
                : MediaScopeAllRadio.IsChecked == true
                    ? CustomActionMediaScope.All
                    : CustomActionMediaScope.ImageOnly,
            OutputEncoding = EncodingSystemRadio.IsChecked == true
                ? CustomActionOutputEncoding.SystemDefault
                : CustomActionOutputEncoding.Utf8,
            TimeoutSeconds = timeoutSeconds,
            CopyStdoutToClipboard = CopyStdoutCheckBox.IsChecked == true,
            TrimTrailingNewlines = TrimNewlinesCheckBox.IsChecked == true
        };

        CustomActionValidationResult result = CustomActionValidator.Validate(draft);
        if (!result.IsValid)
        {
            ShowValidationError(result.FirstErrorMessage ?? "动作配置未通过安全校验。");
            return false;
        }

        ActionValidationErrorBorder.Visibility = Visibility.Collapsed;
        candidate = draft;
        return true;
    }

    private void ShowValidationError(string message)
    {
        ActionValidationErrorText.Text = message;
        ActionValidationErrorBorder.Visibility = Visibility.Visible;
    }

    private static string[] ParseArgumentsText(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return [];
        }

        string[] lines = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        List<string> args = new(lines.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length > 0)
            {
                args.Add(lines[i]);
            }
        }

        return [.. args];
    }

    private void SetActionEnabled(string actionId, bool enabled)
    {
        if (_isBinding || _isDisposed)
        {
            return;
        }

        List<CustomActionConfig> list = [.. (_lastSnapshot?.PipelinePreferences?.CustomActions ?? [])];
        int index = list.FindIndex(a => string.Equals(a.Id, actionId, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || list[index].Enabled == enabled)
        {
            return;
        }

        list[index] = list[index] with { Enabled = enabled };
        _bridge.UpdatePipelinePreferences?.Invoke(new PipelinePreferences { CustomActions = list }.Normalize());
    }

    private void MoveAction(string actionId, int delta)
    {
        List<CustomActionConfig> list = [.. (_lastSnapshot?.PipelinePreferences?.CustomActions ?? [])];
        int index = list.FindIndex(a => string.Equals(a.Id, actionId, StringComparison.OrdinalIgnoreCase));
        int targetIndex = index + delta;
        if (index < 0 || targetIndex < 0 || targetIndex >= list.Count)
        {
            return;
        }

        (list[index], list[targetIndex]) = (list[targetIndex], list[index]);
        _bridge.UpdatePipelinePreferences?.Invoke(new PipelinePreferences { CustomActions = list }.Normalize());
    }

    private void DeleteAction(string actionId)
    {
        List<CustomActionConfig> list = [.. (_lastSnapshot?.PipelinePreferences?.CustomActions ?? [])];
        int removed = list.RemoveAll(a => string.Equals(a.Id, actionId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return;
        }

        if (string.Equals(_editingActionId, actionId, StringComparison.OrdinalIgnoreCase))
        {
            OnCancelEditActionClick(this, new RoutedEventArgs());
        }

        _bridge.UpdatePipelinePreferences?.Invoke(new PipelinePreferences { CustomActions = list }.Normalize());
    }

    internal async Task StartTestRunAsync(CustomActionConfig action)
    {
        if (_isDisposed || _bridge.TestRunCustomAction is null)
        {
            return;
        }

        CancelActiveTestRun();
        int runVersion = _testRunVersion;
        CancellationTokenSource cts = new();
        _testRunCts = cts;

        ShowTestRunFeedback(
            $"正在对临时测试图片运行「{action.Name}」…",
            "安全隔离模式：绝不覆写系统剪贴板、绝不污染连拍队列，运行结束立即删除临时 PNG。",
            isSuccess: null);

        CustomActionTestRunResult result;
        try
        {
            result = await _bridge.TestRunCustomAction(action, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            result = new CustomActionTestRunResult(false, CustomActionExecutionStatus.StartFailed, null, TimeSpan.Zero, string.Empty, string.Empty, false, false, ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_testRunCts, cts))
            {
                _testRunCts = null;
            }

            cts.Dispose();
        }

        if (_isDisposed || runVersion != _testRunVersion)
        {
            return;
        }

        StringBuilder detail = new();
        detail.Append(CultureInfo.InvariantCulture, $"退出码：{(result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "无")} · 耗时：{(int)Math.Round(result.Elapsed.TotalMilliseconds)} ms");
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            detail.AppendLine().Append("错误：").Append(TruncateForDisplay(result.ErrorMessage, 240));
        }

        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            string truncTag = result.StandardOutputTruncated ? "（已截断）" : string.Empty;
            detail.AppendLine().Append(CultureInfo.InvariantCulture, $"stdout{truncTag}：").Append(TruncateForDisplay(result.StandardOutput, 240));
        }

        if (!string.IsNullOrWhiteSpace(result.StandardError))
        {
            string truncTag = result.StandardErrorTruncated ? "（已截断）" : string.Empty;
            detail.AppendLine().Append(CultureInfo.InvariantCulture, $"stderr{truncTag}：").Append(TruncateForDisplay(result.StandardError, 240));
        }

        string title = result.Succeeded
            ? $"测试运行成功：「{action.Name}」（未改动系统剪贴板与连拍队列）"
            : $"测试运行失败：「{action.Name}」（状态：{result.Status?.ToString() ?? "ValidationFailed"}）";
        ShowTestRunFeedback(title, detail.ToString(), isSuccess: result.Succeeded);
    }

    private void ShowTestRunFeedback(string title, string detail, bool? isSuccess)
    {
        ActionTestFeedbackTitleText.Text = title;
        ActionTestFeedbackDetailText.Text = detail;
        if (isSuccess == true)
        {
            ActionTestFeedbackBorder.Background = GetBrush("SettingsSuccessBgBrush");
            ActionTestFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x22, 0xC5, 0x5E));
            ActionTestFeedbackTitleText.Foreground = GetBrush("SettingsSuccessBrush");
        }
        else if (isSuccess == false)
        {
            ActionTestFeedbackBorder.Background = GetBrush("SettingsDangerBgBrush");
            ActionTestFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xEF, 0x44, 0x44));
            ActionTestFeedbackTitleText.Foreground = GetBrush("SettingsDangerBrush");
        }
        else
        {
            ActionTestFeedbackBorder.Background = GetBrush("SettingsAccentSoftBrush");
            ActionTestFeedbackBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0xA8, 0xFF));
            ActionTestFeedbackTitleText.Foreground = GetBrush("SettingsAccentBrush");
        }

        ActionTestFeedbackBorder.Visibility = Visibility.Visible;
    }
}
