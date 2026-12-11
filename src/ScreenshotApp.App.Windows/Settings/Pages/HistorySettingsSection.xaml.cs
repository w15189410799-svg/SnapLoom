using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class HistorySettingsSection : UserControl
{
    private readonly SettingsWindowBridge _bridge;
    private AppSettingsSnapshot? _lastSnapshot;
    private HistoryPreferences _currentPreferences = new();
    private bool _isBinding;

    public HistorySettingsSection(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
    }

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _lastSnapshot = snapshot;
        _currentPreferences = (snapshot.HistoryPreferences ?? new HistoryPreferences()).Normalize();

        _isBinding = true;
        try
        {
            ApplyGeneralAndStats(_currentPreferences, snapshot);
            ApplyRetentionRadios(_currentPreferences);
            ApplyHistoryHotkeyState(_currentPreferences, snapshot);
            ApplyExcludedProcesses(_currentPreferences);
            ApplyDataActions(snapshot);
        }
        finally
        {
            _isBinding = false;
        }
    }

    public void ResetTransientUiState()
    {
        CancelHotkeyRecording();
        ClearAllConfirmPanel.Visibility = Visibility.Collapsed;
    }

    public void Cleanup()
    {
        ResetTransientUiState();
        ModifiersProviderOverride = null;
        ExcludedProcessesItemsControl.ItemsSource = null;
        _lastSnapshot = null;
    }

    private void ApplyGeneralAndStats(HistoryPreferences prefs, AppSettingsSnapshot snapshot)
    {
        HistoryEnabledToggle.IsChecked = prefs.Enabled;
        HistoryEnabledToggle.IsEnabled = _bridge.UpdateHistoryPreferences is not null;

        HistoryStats stats = snapshot.HistoryStats ?? new HistoryStats(0, 0, 0L);
        double megabytes = Math.Max(0L, stats.TotalBytes) / (1024d * 1024d);
        HistoryStatsSummaryText.Text = string.Create(CultureInfo.InvariantCulture, $"{stats.TotalCount} 条 · {megabytes:0.0} MB");
        HistoryPinnedSummaryText.Text = $"（收藏 {stats.PinnedCount} 条）";

        bool isPaused = prefs.Enabled && snapshot.HistoryRemainingPauseDuration > TimeSpan.Zero;
        if (isPaused)
        {
            int remainingMinutes = Math.Max(1, (int)Math.Ceiling(snapshot.HistoryRemainingPauseDuration.TotalMinutes));
            HistoryPauseRemainingText.Text = $"历史记录已暂停，剩余约 {remainingMinutes} 分钟自动恢复。";
            HistoryPauseBanner.Visibility = Visibility.Visible;
            ResumeHistoryButton.IsEnabled = _bridge.ResumeHistoryRecording is not null;

            HistoryStatusTagText.Text = "已暂停";
            HistoryStatusTagText.Foreground = (Brush)FindResource("SettingsWarningBrush");
        }
        else
        {
            HistoryPauseBanner.Visibility = Visibility.Collapsed;
            HistoryStatusTagText.Text = prefs.Enabled ? "已启用" : "已关闭";
            HistoryStatusTagText.Foreground = (Brush)FindResource(
                prefs.Enabled ? "SettingsSuccessBrush" : "SettingsTextMutedBrush");
        }
    }

    private void ApplyRetentionRadios(HistoryPreferences prefs)
    {
        MaxItems50Radio.IsChecked = prefs.MaxItems == 50;
        MaxItems100Radio.IsChecked = prefs.MaxItems == 100;
        MaxItems200Radio.IsChecked = prefs.MaxItems == 200;
        MaxItems500Radio.IsChecked = prefs.MaxItems == 500;

        MaxSize100Radio.IsChecked = prefs.MaxTotalMegabytes == 100;
        MaxSize150Radio.IsChecked = prefs.MaxTotalMegabytes == 150;
        MaxSize250Radio.IsChecked = prefs.MaxTotalMegabytes == 250;
        MaxSize500Radio.IsChecked = prefs.MaxTotalMegabytes == 500;

        bool canEdit = _bridge.UpdateHistoryPreferences is not null;
        MaxItems50Radio.IsEnabled = canEdit;
        MaxItems100Radio.IsEnabled = canEdit;
        MaxItems200Radio.IsEnabled = canEdit;
        MaxItems500Radio.IsEnabled = canEdit;
        MaxSize100Radio.IsEnabled = canEdit;
        MaxSize150Radio.IsEnabled = canEdit;
        MaxSize250Radio.IsEnabled = canEdit;
        MaxSize500Radio.IsEnabled = canEdit;
    }

    private void ApplyHistoryHotkeyState(HistoryPreferences prefs, AppSettingsSnapshot snapshot)
    {
        HotkeyConfig? configured = prefs.OpenHistoryHotkey;
        bool canApply = _bridge.TryApplyHistoryHotkey is not null;
        PresetCtrlShiftHButton.IsEnabled = canApply;
        RecordHistoryHotkeyButton.IsEnabled = canApply;

        if (configured is null)
        {
            HistoryHotkeyBadgeText.Text = "未绑定";
            HistoryHotkeyStatusText.Text = "未绑定";
            HistoryHotkeyStatusBadge.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x94, 0xA3, 0xB8));
            HistoryHotkeyStatusText.Foreground = (Brush)FindResource("SettingsTextSecondaryBrush");
            RebindHistoryHotkeyButton.Visibility = Visibility.Collapsed;
            ClearHistoryHotkeyButton.IsEnabled = false;
            UpdatePresetButtonHighlight(isActive: false);
            return;
        }

        HistoryHotkeyBadgeText.Text = configured.DisplayName;
        bool isRegistered = snapshot.IsHistoryHotkeyRegistered && !snapshot.IsHistoryHotkeyConflict;
        HistoryHotkeyStatusBadge.Background = (Brush)FindResource(isRegistered ? "SettingsSuccessBgBrush" : "SettingsWarningBgBrush");
        HistoryHotkeyStatusText.Foreground = (Brush)FindResource(isRegistered ? "SettingsSuccessBrush" : "SettingsWarningBrush");
        HistoryHotkeyStatusText.Text = isRegistered ? "已就绪" : "注册冲突";

        RebindHistoryHotkeyButton.Visibility = !isRegistered && _bridge.TryRebindHistoryHotkey is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        ClearHistoryHotkeyButton.IsEnabled = canApply;

        bool isPresetActive = isRegistered &&
            configured.Modifiers == HotkeyBinding.CtrlShiftH.Modifiers &&
            configured.VirtualKey == HotkeyBinding.CtrlShiftH.VirtualKey;
        UpdatePresetButtonHighlight(isPresetActive);
    }

    private void ApplyExcludedProcesses(HistoryPreferences prefs)
    {
        bool canEdit = _bridge.UpdateHistoryPreferences is not null;
        SkipSensitiveWindowsToggle.IsChecked = prefs.SkipSensitiveWindows;
        SkipSensitiveWindowsToggle.IsEnabled = canEdit;
        ExcludedProcessInputBox.IsEnabled = canEdit;
        AddExcludedProcessButton.IsEnabled = canEdit;

        IReadOnlyList<string> items = prefs.ExcludedProcessNames ?? [];
        ExcludedProcessesItemsControl.ItemsSource = items.Count == 0 ? Array.Empty<string>() : items.ToArray();
        ExcludedProcessesEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyDataActions(AppSettingsSnapshot snapshot)
    {
        string path = string.IsNullOrWhiteSpace(snapshot.HistoryDirectoryPath)
            ? DiskHistoryStore.GetDefaultHistoryDirectory()
            : snapshot.HistoryDirectoryPath;
        HistoryDirectoryText.Text = $"存储目录：{path}";
        HistoryDirectoryText.ToolTip = path;

        OpenHistoryGalleryButton.IsEnabled = _bridge.OpenHistoryGallery is not null;
        OpenHistoryDirectoryButton.IsEnabled = _bridge.OpenHistoryDirectory is not null;

        int totalCount = snapshot.HistoryStats?.TotalCount ?? 0;
        ClearAllHistoryButton.IsEnabled = totalCount > 0 && _bridge.ClearAllHistory is not null;
        if (totalCount == 0)
        {
            ClearAllConfirmPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void OnHistoryEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        PublishPreferences(_currentPreferences with { Enabled = HistoryEnabledToggle.IsChecked == true });
    }

    private void OnRetentionLimitChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        int maxItems = MaxItems50Radio.IsChecked == true ? 50
            : MaxItems200Radio.IsChecked == true ? 200
            : MaxItems500Radio.IsChecked == true ? 500
            : MaxItems100Radio.IsChecked == true ? 100
            : _currentPreferences.MaxItems;

        int maxSizeMb = MaxSize100Radio.IsChecked == true ? 100
            : MaxSize250Radio.IsChecked == true ? 250
            : MaxSize500Radio.IsChecked == true ? 500
            : MaxSize150Radio.IsChecked == true ? 150
            : _currentPreferences.MaxTotalMegabytes;

        PublishPreferences(_currentPreferences with { MaxItems = maxItems, MaxTotalMegabytes = maxSizeMb });
    }

    private void OnSkipSensitiveWindowsChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        PublishPreferences(_currentPreferences with { SkipSensitiveWindows = SkipSensitiveWindowsToggle.IsChecked == true });
    }

    private void OnExcludedProcessInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        TryAddExcludedProcess();
    }

    private void OnAddExcludedProcessClick(object sender, RoutedEventArgs e) => TryAddExcludedProcess();

    private void TryAddExcludedProcess()
    {
        string normalized = HistoryPreferences.NormalizeProcessFileName(ExcludedProcessInputBox.Text);
        if (string.IsNullOrEmpty(normalized))
        {
            ShowExcludedProcessFeedback("请输入有效的进程文件名（例如 MyVault.exe）。", isWarning: true);
            return;
        }

        IReadOnlyList<string> existing = _currentPreferences.ExcludedProcessNames ?? [];
        for (int i = 0; i < existing.Count; i++)
        {
            if (string.Equals(existing[i], normalized, StringComparison.OrdinalIgnoreCase))
            {
                ShowExcludedProcessFeedback($"「{normalized}」已在排除列表中。", isWarning: true);
                return;
            }
        }

        if (existing.Count >= HistoryPreferences.MaxExcludedProcessCount)
        {
            ShowExcludedProcessFeedback($"自定义排除进程已达上限（{HistoryPreferences.MaxExcludedProcessCount} 项）。", isWarning: true);
            return;
        }

        List<string> updated = [.. existing, normalized];
        ExcludedProcessInputBox.Text = string.Empty;
        ShowExcludedProcessFeedback($"已添加排除进程：{normalized}", isWarning: false);
        PublishPreferences(_currentPreferences with { ExcludedProcessNames = updated });
    }

    private void OnRemoveExcludedProcessClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string target } || string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        IReadOnlyList<string> existing = _currentPreferences.ExcludedProcessNames ?? [];
        List<string> remaining = new(existing.Count);
        for (int i = 0; i < existing.Count; i++)
        {
            if (!string.Equals(existing[i], target, StringComparison.OrdinalIgnoreCase))
            {
                remaining.Add(existing[i]);
            }
        }

        if (remaining.Count == existing.Count)
        {
            return;
        }

        ExcludedProcessFeedbackText.Visibility = Visibility.Collapsed;
        PublishPreferences(_currentPreferences with { ExcludedProcessNames = remaining });
    }

    private void OnResumeHistoryClick(object sender, RoutedEventArgs e) => _bridge.ResumeHistoryRecording?.Invoke();

    private void OnOpenHistoryGalleryClick(object sender, RoutedEventArgs e) => _bridge.OpenHistoryGallery?.Invoke();

    private void OnOpenHistoryDirectoryClick(object sender, RoutedEventArgs e) => _bridge.OpenHistoryDirectory?.Invoke();

    private void OnRequestClearAllHistoryClick(object sender, RoutedEventArgs e) => ClearAllConfirmPanel.Visibility = Visibility.Visible;

    private void OnCancelClearAllHistoryClick(object sender, RoutedEventArgs e) => ClearAllConfirmPanel.Visibility = Visibility.Collapsed;

    private void OnConfirmClearAllHistoryClick(object sender, RoutedEventArgs e)
    {
        ClearAllConfirmPanel.Visibility = Visibility.Collapsed;
        _bridge.ClearAllHistory?.Invoke();
    }

    private void PublishPreferences(HistoryPreferences next)
    {
        _currentPreferences = next.Normalize();
        _bridge.UpdateHistoryPreferences?.Invoke(_currentPreferences);
    }

    private void ShowExcludedProcessFeedback(string message, bool isWarning)
    {
        ExcludedProcessFeedbackText.Text = message;
        ExcludedProcessFeedbackText.Foreground = (Brush)FindResource(
            isWarning ? "SettingsWarningBrush" : "SettingsSuccessBrush");
        ExcludedProcessFeedbackText.Visibility = Visibility.Visible;
    }

    private void UpdatePresetButtonHighlight(bool isActive)
    {
        PresetCtrlShiftHButton.Background = isActive
            ? (Brush)FindResource("SettingsAccentSoftBrush")
            : new SolidColorBrush(Color.FromRgb(0x20, 0x28, 0x35));
        PresetCtrlShiftHButton.BorderBrush = isActive
            ? (Brush)FindResource("SettingsAccentBrush")
            : new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    }
}
