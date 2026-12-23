using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.App.Windows.History;

public sealed partial class HistoryGalleryWindow
{
    private static readonly SolidColorBrush FeedbackInfoBorderBrush = FreezeBrush(Color.FromArgb(0x66, 0x4B, 0x7B, 0xF5));
    private static readonly SolidColorBrush FeedbackErrorBorderBrush = FreezeBrush(Color.FromArgb(0x88, 0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush MenuDarkBgBrush = FreezeBrush(Color.FromRgb(0x14, 0x14, 0x17));
    private static readonly SolidColorBrush MenuDarkFgBrush = FreezeBrush(Color.FromRgb(0xF4, 0xF4, 0xF6));
    private static readonly SolidColorBrush MenuDarkBorderBrush = FreezeBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

    private void RefreshPauseAndPolicyBanners()
    {
        if (_isClosed)
        {
            return;
        }

        bool enabled = _bridge.IsHistoryEnabled();
        DisabledBannerBorder.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;

        TimeSpan remaining = enabled ? _bridge.GetRemainingPauseDuration() : TimeSpan.Zero;
        bool isPaused = remaining > TimeSpan.Zero;
        PauseToggleButton.IsEnabled = enabled;

        if (isPaused)
        {
            int totalSeconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
            string countdown = string.Create(CultureInfo.InvariantCulture, $"{totalSeconds / 60:00}:{totalSeconds % 60:00}");
            PauseToggleButton.Content = $"恢复记录 ({countdown})";
            PauseBannerText.Text = $"历史记录已暂停（剩余 {countdown}），期间新截屏不会写入本地历史，到期自动恢复。";
            PauseBannerBorder.Visibility = Visibility.Visible;
            if (!_pauseCountdownTimer.IsEnabled)
            {
                _pauseCountdownTimer.Start();
            }
        }
        else
        {
            PauseToggleButton.Content = "暂停 15 分钟";
            PauseBannerBorder.Visibility = Visibility.Collapsed;
            _pauseCountdownTimer.Stop();
        }
    }

    private void OnPauseCountdownTick(object? sender, EventArgs e)
    {
        RefreshPauseAndPolicyBanners();
    }

    private void OnPauseToggleClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        if (_bridge.GetRemainingPauseDuration() > TimeSpan.Zero)
        {
            _bridge.ResumeHistory();
            ShowFeedbackBadge("已恢复历史记录");
        }
        else
        {
            _bridge.PauseHistoryFor15Minutes();
            ShowFeedbackBadge("已暂停历史记录 15 分钟");
        }

        RefreshPauseAndPolicyBanners();
    }

    private void OnResumeHistoryClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _bridge.ResumeHistory();
        RefreshPauseAndPolicyBanners();
        ShowFeedbackBadge("已恢复历史记录");
    }

    private void OnClearAllClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        ClearConfirmBannerBorder.Visibility = Visibility.Visible;
    }

    private void OnCancelClearAllClick(object sender, RoutedEventArgs e)
    {
        HideClearConfirmBanner();
    }

    private void HideClearConfirmBanner()
    {
        ClearConfirmBannerBorder.Visibility = Visibility.Collapsed;
    }

    private void OnConfirmClearAllClick(object sender, RoutedEventArgs e)
    {
        TriggerConfirmClearAllHistory();
    }

    internal void TriggerConfirmClearAllHistory()
    {
        if (_isClosed)
        {
            return;
        }

        HideClearConfirmBanner();
        CloseLightbox();
        CancelPreviewLoadingAndReleaseImage();
        CancelActiveOcr();

        for (int i = 0; i < _items.Count; i++)
        {
            _items[i].ClearThumbnailAndInvalidate();
        }

        _thumbnailCache.Clear();
        _bridge.ClearAllHistory();
        RefreshEntries(preserveSelection: false);
        ShowFeedbackBadge("已焚毁全部截屏历史");
    }

    private void OnCopyImageClick(object sender, RoutedEventArgs e) => TriggerCopySelectedImage();

    private void OnPinImageClick(object sender, RoutedEventArgs e) => TriggerPinSelectedImage();

    private void OnEnqueueImageClick(object sender, RoutedEventArgs e) => TriggerEnqueueSelectedImage();

    private void OnBeautifyImageClick(object sender, RoutedEventArgs e) => TriggerBeautifySelectedImage();

    private void OnTogglePinEntryClick(object sender, RoutedEventArgs e) => TriggerTogglePinSelectedEntry();

    private void OnRevealFileClick(object sender, RoutedEventArgs e) => TriggerRevealSelectedFile();

    private void OnCopyPathClick(object sender, RoutedEventArgs e) => TriggerCopySelectedFilePath();

    private void OnDeleteEntryClick(object sender, RoutedEventArgs e) => TriggerDeleteSelectedEntry();

    internal void TriggerCopySelectedImage()
    {
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        HistoryActionOutcome outcome = _bridge.CopyImage(_selectedItem.Entry, true);
        ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
    }

    internal void TriggerSaveSelectedImage()
    {
        if (_isClosed || _selectedItem is null || _bridge.SaveImage is null)
        {
            return;
        }

        HistoryActionOutcome outcome = _bridge.SaveImage(_selectedItem.Entry, true);
        if (!string.IsNullOrWhiteSpace(outcome.Message))
        {
            ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
        }
    }

    internal void TriggerQuickSaveSelectedImage()
    {
        if (_isClosed || _selectedItem is null || _bridge.QuickSaveImage is null)
        {
            return;
        }

        HistoryActionOutcome outcome = _bridge.QuickSaveImage(_selectedItem.Entry, true);
        if (!string.IsNullOrWhiteSpace(outcome.Message))
        {
            ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
        }
    }

    internal void TriggerPinSelectedImage()
    {
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        HistoryActionOutcome outcome = _bridge.PinImage(_selectedItem.Entry, true);
        ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
    }

    internal void TriggerEnqueueSelectedImage()
    {
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        HistoryActionOutcome outcome = _bridge.EnqueueImage(_selectedItem.Entry, true);
        ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
    }

    internal void TriggerBeautifySelectedImage()
    {
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        HistoryActionOutcome outcome = _bridge.BeautifyImage(_selectedItem.Entry, true);
        ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
    }

    internal void TriggerTogglePinSelectedEntry()
    {
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        HistoryListItemViewModel current = _selectedItem;
        bool desiredPinned = !current.IsPinned;
        HistoryEntry? updated = _bridge.SetPinned(current.EntryId, desiredPinned);
        if (updated is null)
        {
            ShowFeedbackBadge("更新收藏状态失败", isError: true);
            return;
        }

        current.UpdateEntry(updated);
        if (_activeFilter == HistoryFilterKind.Pinned && !updated.IsPinned)
        {
            RefreshEntries(preserveSelection: false);
        }
        else
        {
            UpdateDetailPanel(current);
            UpdateStatsSummary(_bridge.GetStats());
        }

        ShowFeedbackBadge(updated.IsPinned ? "已收藏（防自动淘汰）" : "已取消收藏");
    }

    internal void TriggerRevealSelectedFile()
    {
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        HistoryActionOutcome outcome = _bridge.RevealInExplorer(_selectedItem.Entry);
        ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
    }

    internal void TriggerCopySelectedFilePath()
    {
        if (_isClosed || _selectedItem is null || _bridge.CopyFilePath is null)
        {
            return;
        }

        HistoryActionOutcome outcome = _bridge.CopyFilePath(_selectedItem.Entry);
        ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
    }

    internal void TriggerDeleteSelectedEntry()
    {
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        HistoryListItemViewModel target = _selectedItem;
        int removedIndex = _items.IndexOf(target);

        CloseLightbox();
        CancelPreviewLoadingAndReleaseImage();
        CancelActiveOcr();

        target.ClearThumbnailAndInvalidate();
        _ = _thumbnailCache.RemoveByEntryId(target.EntryId);

        if (!_bridge.DeleteEntry(target.EntryId))
        {
            ShowFeedbackBadge("删除历史记录失败", isError: true);
            return;
        }

        _isSyncingSelection = true;
        try
        {
            if (removedIndex >= 0 && removedIndex < _items.Count)
            {
                _items.RemoveAt(removedIndex);
            }

            HistoryListItemViewModel? next = _items.Count > 0
                ? _items[Math.Clamp(removedIndex, 0, _items.Count - 1)]
                : null;
            HistoryListBox.SelectedItem = next;
            ApplySelectedItem(next, forceReloadPreview: true);
        }
        finally
        {
            _isSyncingSelection = false;
        }

        HistoryStats stats = _bridge.GetStats();
        UpdateStatsSummary(stats);
        UpdateEmptyState(stats, _items.Count, SearchTextBox.Text);
        ShowFeedbackBadge("已删除该条历史");
    }

    private void RefreshCustomActionsButtonVisibility()
    {
        IReadOnlyList<CustomActionConfig> actions = _bridge.GetEnabledSingleCustomActions?.Invoke() ?? [];
        CustomActionsButton.Visibility = actions.Count > 0 && _bridge.RunCustomActionAsync is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnCustomActionsButtonClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _selectedItem is null || _bridge.RunCustomActionAsync is null)
        {
            return;
        }

        IReadOnlyList<CustomActionConfig> actions = _bridge.GetEnabledSingleCustomActions?.Invoke() ?? [];
        if (actions.Count == 0)
        {
            CustomActionsButton.Visibility = Visibility.Collapsed;
            return;
        }

        ContextMenu menu = new()
        {
            Background = MenuDarkBgBrush,
            Foreground = MenuDarkFgBrush,
            BorderBrush = MenuDarkBorderBrush,
            BorderThickness = new Thickness(1)
        };

        for (int i = 0; i < actions.Count; i++)
        {
            CustomActionConfig action = actions[i];
            string label = string.IsNullOrWhiteSpace(action.Name) ? action.Executable : action.Name.Trim();
            MenuItem item = new()
            {
                Header = label,
                Foreground = MenuDarkFgBrush,
                Background = MenuDarkBgBrush
            };
            item.Click += (_, _) => _ = TriggerRunCustomActionAsync(action);
            _ = menu.Items.Add(item);
        }

        CustomActionsButton.ContextMenu = menu;
        menu.PlacementTarget = CustomActionsButton;
        menu.IsOpen = true;
    }

    private void CancelActiveOcr()
    {
        _ = Interlocked.Increment(ref _ocrRequestGeneration);
        CancelAndDetachCts(ref _ocrCts);
        _ocrTargetEntryId = null;
        _ocrTargetMediaSignature = null;
        _isRunningOcr = false;
    }

    internal async Task TriggerRunCustomActionAsync(CustomActionConfig action)
    {
        if (_isClosed || _selectedItem is null || _bridge.RunCustomActionAsync is null)
        {
            return;
        }

        HistoryEntry entry = _selectedItem.Entry;
        CancelAndDetachCts(ref _customActionCts);
        CancellationTokenSource cts = new();
        _customActionCts = cts;

        string label = string.IsNullOrWhiteSpace(action.Name) ? action.Executable : action.Name.Trim();
        ShowFeedbackBadge($"正在执行「{label}」…");

        try
        {
            HistoryActionOutcome outcome = await _bridge.RunCustomActionAsync(entry, action, true, cts.Token)
                .ConfigureAwait(false);
            await RunOnUiThreadAsync(() =>
            {
                if (!_isClosed && !cts.IsCancellationRequested)
                {
                    ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            await RunOnUiThreadAsync(() =>
            {
                if (!_isClosed && !cts.IsCancellationRequested)
                {
                    ShowFeedbackBadge($"CLI 执行失败：{ex.Message}", isError: true);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.CompareExchange(ref _customActionCts, null, cts);
            cts.Dispose();
        }
    }

    private void OnExtractOcrClick(object sender, RoutedEventArgs e)
    {
        _ = TriggerExtractOcrAsync();
    }

    internal async Task TriggerExtractOcrAsync()
    {
        if (_isClosed || _isRunningOcr || _selectedItem is null || _bridge.RecognizeAndSaveOcrAsync is null)
        {
            return;
        }

        HistoryEntry entrySnapshot = _selectedItem.Entry;
        string targetEntryId = entrySnapshot.Id;
        string targetMediaSignature = BuildMediaSignature(entrySnapshot);
        long requestGen = Interlocked.Increment(ref _ocrRequestGeneration);

        CancelAndDetachCts(ref _ocrCts);
        CancellationTokenSource cts = new();
        _ocrCts = cts;
        _ocrTargetEntryId = targetEntryId;
        _ocrTargetMediaSignature = targetMediaSignature;
        _isRunningOcr = true;
        UpdateOcrSection(_selectedItem);

        try
        {
            HistoryOcrOutcome outcome = await _bridge.RecognizeAndSaveOcrAsync(entrySnapshot, cts.Token)
                .ConfigureAwait(false);
            await RunOnUiThreadAsync(() =>
            {
                bool isCurrentRequest =
                    !_isClosed &&
                    Volatile.Read(ref _ocrRequestGeneration) == requestGen &&
                    ReferenceEquals(_ocrCts, cts);
                if (!isCurrentRequest)
                {
                    return;
                }

                _isRunningOcr = false;
                _ocrTargetEntryId = null;
                _ocrTargetMediaSignature = null;

                // 按 EntryId + 媒体签名回查当前 VM，避免 OCR 期间 RefreshEntries 重建 VM 实例后状态永久卡死。
                HistoryListItemViewModel? matchedVm = FindItemByEntryIdAndMedia(targetEntryId, targetMediaSignature);
                if (matchedVm is not null && outcome.UpdatedEntry is not null)
                {
                    matchedVm.UpdateEntry(outcome.UpdatedEntry);
                }

                if (_selectedItem is not null &&
                    string.Equals(_selectedItem.EntryId, targetEntryId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(BuildMediaSignature(_selectedItem.Entry), targetMediaSignature, StringComparison.OrdinalIgnoreCase))
                {
                    if (outcome.UpdatedEntry is not null && !ReferenceEquals(_selectedItem, matchedVm))
                    {
                        _selectedItem.UpdateEntry(outcome.UpdatedEntry);
                    }

                    if (outcome.Succeeded && _selectedItem.HasOcrText)
                    {
                        _isOcrExpanded = true;
                    }

                    UpdateDetailPanel(_selectedItem);
                }
                else if (_selectedItem is not null)
                {
                    UpdateOcrSection(_selectedItem);
                }

                ShowFeedbackBadge(outcome.Message, isError: !outcome.Succeeded);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await RunOnUiThreadAsync(() =>
            {
                if (_isClosed ||
                    Volatile.Read(ref _ocrRequestGeneration) != requestGen ||
                    !ReferenceEquals(_ocrCts, cts))
                {
                    return;
                }

                _isRunningOcr = false;
                _ocrTargetEntryId = null;
                _ocrTargetMediaSignature = null;
                if (_selectedItem is not null)
                {
                    UpdateOcrSection(_selectedItem);
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await RunOnUiThreadAsync(() =>
            {
                if (_isClosed ||
                    Volatile.Read(ref _ocrRequestGeneration) != requestGen ||
                    !ReferenceEquals(_ocrCts, cts))
                {
                    return;
                }

                _isRunningOcr = false;
                _ocrTargetEntryId = null;
                _ocrTargetMediaSignature = null;
                if (_selectedItem is not null)
                {
                    UpdateOcrSection(_selectedItem);
                }

                ShowFeedbackBadge($"OCR 识别失败：{ex.Message}", isError: true);
            }).ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.CompareExchange(ref _ocrCts, null, cts);
            cts.Dispose();
        }
    }

    private HistoryListItemViewModel? FindItemByEntryIdAndMedia(string entryId, string mediaSignature)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            HistoryListItemViewModel item = _items[i];
            if (string.Equals(item.EntryId, entryId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(BuildMediaSignature(item.Entry), mediaSignature, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        return null;
    }

    private async Task RunOnUiThreadAsync(Action action)
    {
        if (_isClosed)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        try
        {
            await Dispatcher.InvokeAsync(action);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private void OnCopyOcrTextClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _selectedItem is null || !_selectedItem.HasOcrText)
        {
            return;
        }

        bool copied = _bridge.CopyText(_selectedItem.OcrText);
        ShowFeedbackBadge(copied ? "已复制 OCR 文字" : "剪贴板被占用，请稍后重试", isError: !copied);
    }

    private void OnToggleOcrExpandClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _selectedItem is null || !_selectedItem.HasOcrText)
        {
            return;
        }

        _isOcrExpanded = !_isOcrExpanded;
        UpdateOcrSection(_selectedItem);
    }

    private void ShowFeedbackBadge(string message, bool isError = false)
    {
        if (_isClosed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        FeedbackBadgeText.Text = message;
        FeedbackBadgeBorder.BorderBrush = isError ? FeedbackErrorBorderBrush : FeedbackInfoBorderBrush;
        FeedbackBadgeBorder.Visibility = Visibility.Visible;
        _feedbackHideTimer.Stop();
        _feedbackHideTimer.Start();
    }

    private void OnFeedbackHideTick(object? sender, EventArgs e)
    {
        _feedbackHideTimer.Stop();
        if (!_isClosed)
        {
            FeedbackBadgeBorder.Visibility = Visibility.Collapsed;
        }
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
