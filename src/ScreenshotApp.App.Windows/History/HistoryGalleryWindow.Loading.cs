using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.App.Windows.History;

public sealed partial class HistoryGalleryWindow
{
    internal void ExecuteSearchNowForTesting()
    {
        if (_isClosed)
        {
            return;
        }

        _searchDebounceTimer.Stop();
        RefreshEntries(preserveSelection: true);
    }

    internal Task FlushPreviewLoadNowForTestingAsync()
    {
        if (_isClosed)
        {
            return Task.CompletedTask;
        }

        _previewDebounceTimer.Stop();
        HistoryListItemViewModel? target = _selectedItem;
        if (target is null)
        {
            PreviewImage.Source = null;
            return Task.CompletedTask;
        }

        return StartPreviewDecodeAsync(target);
    }

    private void OnBridgeStateChanged()
    {
        if (_isClosed)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            RefreshFromBridge();
            return;
        }

        _ = Dispatcher.BeginInvoke(RefreshFromBridge);
    }

    private void RefreshFromBridge()
    {
        if (_isClosed)
        {
            return;
        }

        RefreshCustomActionsButtonVisibility();
        RefreshPauseAndPolicyBanners();
        RefreshEntries(preserveSelection: true);
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        bool hasText = !string.IsNullOrEmpty(SearchTextBox.Text);
        SearchPlaceholderText.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnSearchDebounceTick(object? sender, EventArgs e)
    {
        _searchDebounceTimer.Stop();
        if (_isClosed)
        {
            return;
        }

        RefreshEntries(preserveSelection: true);
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _searchDebounceTimer.Stop();
        SearchTextBox.Text = string.Empty;
        RefreshEntries(preserveSelection: true);
        FocusSearchBox();
    }

    private void OnFilterChipChecked(object sender, RoutedEventArgs e)
    {
        if (_isClosed || !IsInitialized || HistoryListBox is null)
        {
            return;
        }

        HistoryFilterKind nextFilter = sender == FilterPinnedChip
            ? HistoryFilterKind.Pinned
            : sender == FilterRedactedChip
                ? HistoryFilterKind.Redacted
                : sender == FilterHasTextChip
                    ? HistoryFilterKind.HasText
                    : HistoryFilterKind.All;

        if (nextFilter == _activeFilter)
        {
            return;
        }

        _activeFilter = nextFilter;
        _searchDebounceTimer.Stop();
        RefreshEntries(preserveSelection: true);
    }

    private void OnResetFilterClick(object sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _searchDebounceTimer.Stop();
        _activeFilter = HistoryFilterKind.All;
        FilterAllChip.IsChecked = true;
        SearchTextBox.Text = string.Empty;
        RefreshEntries(preserveSelection: false);
        FocusSearchBox();
    }

    internal void RefreshEntries(bool preserveSelection)
    {
        if (_isClosed)
        {
            return;
        }

        string? previousSelectedId = preserveSelection ? _selectedItem?.EntryId : null;
        string searchText = SearchTextBox.Text;
        IReadOnlyList<HistoryEntry> matched = _bridge.QueryEntries(new HistoryQuery(searchText, _activeFilter));
        HistoryStats stats = _bridge.GetStats();

        _isSyncingSelection = true;
        try
        {
            for (int i = 0; i < _items.Count; i++)
            {
                _items[i].ClearThumbnailAndInvalidate();
            }

            _items.Clear();

            HistoryListItemViewModel? restoredSelection = null;
            for (int i = 0; i < matched.Count; i++)
            {
                HistoryListItemViewModel vm = new(matched[i]);
                if (_thumbnailCache.TryGet(vm.EntryId, vm.Entry.ThumbnailFileName, out BitmapSource? cached))
                {
                    vm.Thumbnail = cached;
                }

                _items.Add(vm);
                if (previousSelectedId is not null &&
                    string.Equals(vm.EntryId, previousSelectedId, StringComparison.OrdinalIgnoreCase))
                {
                    restoredSelection = vm;
                }
            }

            HistoryListItemViewModel? targetSelection = restoredSelection ?? (_items.Count > 0 ? _items[0] : null);
            HistoryListBox.SelectedItem = targetSelection;
            ApplySelectedItem(targetSelection, forceReloadPreview: restoredSelection is null);
        }
        finally
        {
            _isSyncingSelection = false;
        }

        UpdateStatsSummary(stats);
        UpdateEmptyState(stats, matched.Count, searchText);
    }

    private void UpdateStatsSummary(HistoryStats stats)
    {
        StatsSummaryText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"共 {stats.TotalCount} 条 · {HistoryListItemViewModel.FormatByteSize(stats.TotalBytes)}");
        ClearAllButton.IsEnabled = stats.TotalCount > 0;
        if (stats.TotalCount == 0)
        {
            HideClearConfirmBanner();
        }
    }

    private void UpdateEmptyState(HistoryStats stats, int matchedCount, string searchText)
    {
        if (matchedCount > 0)
        {
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        bool hasFilter = !string.IsNullOrWhiteSpace(searchText) || _activeFilter != HistoryFilterKind.All;
        EmptyStateTitleText.Text = stats.TotalCount == 0
            ? "暂无截屏历史"
            : "未找到匹配的历史记录";
        EmptyStateSubtitleText.Text = stats.TotalCount == 0
            ? "完成一次截屏、贴图或入队后将自动记录在此处。"
            : hasFilter
                ? "请尝试更换关键词，或点击下方清除筛选条件。"
                : "当前条件下没有可展示的记录。";
        ResetFilterButton.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Visible;
    }

    private void OnItemContainerLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isClosed && sender is FrameworkElement { DataContext: HistoryListItemViewModel vm })
        {
            RequestThumbnailLoad(vm);
        }
    }

    private void OnItemContainerDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is HistoryListItemViewModel oldVm && oldVm.Thumbnail is null)
        {
            _ = oldVm.AdvanceLoadGeneration();
        }

        if (!_isClosed && e.NewValue is HistoryListItemViewModel newVm)
        {
            RequestThumbnailLoad(newVm);
        }
    }

    private void OnItemContainerUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: HistoryListItemViewModel vm } && vm.Thumbnail is null)
        {
            _ = vm.AdvanceLoadGeneration();
        }
    }

    internal void RequestThumbnailLoad(HistoryListItemViewModel vm)
    {
        if (_isClosed || vm.Thumbnail is not null)
        {
            return;
        }

        if (_thumbnailCache.TryGet(vm.EntryId, vm.Entry.ThumbnailFileName, out BitmapSource? cached) && cached is not null)
        {
            vm.Thumbnail = cached;
            return;
        }

        CancellationTokenSource? lifetimeCts = _windowLifetimeCts;
        if (lifetimeCts is null || lifetimeCts.IsCancellationRequested)
        {
            return;
        }

        long generation = vm.AdvanceLoadGeneration();
        _ = LoadThumbnailCoreAsync(
            new WeakReference<HistoryGalleryWindow>(this),
            Dispatcher,
            _thumbnailCache,
            _bridge.ReadThumbnailBytes,
            vm,
            generation,
            lifetimeCts.Token);
    }

    private static async Task LoadThumbnailCoreAsync(
        WeakReference<HistoryGalleryWindow> weakWindow,
        Dispatcher dispatcher,
        HistoryThumbnailCache cache,
        Func<HistoryEntry, byte[]?> readThumbnailBytes,
        HistoryListItemViewModel vm,
        long expectedGeneration,
        CancellationToken cancellationToken)
    {
        BitmapSource? bitmap = await cache.GetOrDecodeThumbnailAsync(
            vm.Entry,
            readThumbnailBytes,
            cancellationToken).ConfigureAwait(false);

        if (cancellationToken.IsCancellationRequested || bitmap is null || !weakWindow.TryGetTarget(out _))
        {
            return;
        }

        try
        {
            await dispatcher.InvokeAsync(() =>
            {
                if (!cancellationToken.IsCancellationRequested &&
                    weakWindow.TryGetTarget(out HistoryGalleryWindow? window) &&
                    !window._isClosed)
                {
                    _ = vm.TryApplyThumbnail(expectedGeneration, bitmap);
                }
            });
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private void OnHistorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isClosed || _isSyncingSelection)
        {
            return;
        }

        ApplySelectedItem(HistoryListBox.SelectedItem as HistoryListItemViewModel, forceReloadPreview: true);
    }

    private void ApplySelectedItem(HistoryListItemViewModel? item, bool forceReloadPreview)
    {
        bool entryChanged = !string.Equals(
            _selectedItem?.EntryId,
            item?.EntryId,
            StringComparison.OrdinalIgnoreCase);

        _selectedItem = item;

        if (entryChanged)
        {
            CancelAndDisposeCts(ref _ocrCts);
            _isRunningOcr = false;
            _isOcrExpanded = false;
        }

        UpdateDetailPanel(item);

        if (item is null)
        {
            CancelPreviewLoadingAndReleaseImage();
            return;
        }

        if (entryChanged || forceReloadPreview || PreviewImage.Source is null)
        {
            SchedulePreviewLoad(item);
        }
    }

    private void CancelPreviewLoadingAndReleaseImage()
    {
        _previewDebounceTimer.Stop();
        _ = Interlocked.Increment(ref _previewGeneration);
        CancelAndDisposeCts(ref _previewLoadCts);
        PreviewImage.Source = null;
        PreviewLoadingText.Visibility = Visibility.Collapsed;
    }

    private void SchedulePreviewLoad(HistoryListItemViewModel item)
    {
        // 切换选中项时立即取消前次 CTS 并释放前一张大图引用，防止双大图滞留与串图。
        CancelPreviewLoadingAndReleaseImage();
        PreviewLoadingText.Visibility = Visibility.Visible;
        _previewDebounceTimer.Start();
    }

    private void OnPreviewDebounceTick(object? sender, EventArgs e)
    {
        _previewDebounceTimer.Stop();
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        _ = StartPreviewDecodeAsync(_selectedItem);
    }

    private Task StartPreviewDecodeAsync(HistoryListItemViewModel target)
    {
        CancelAndDisposeCts(ref _previewLoadCts);
        if (_isClosed)
        {
            return Task.CompletedTask;
        }

        long generation = Interlocked.Increment(ref _previewGeneration);
        CancellationTokenSource cts = new();
        _previewLoadCts = cts;
        CancellationToken token = cts.Token;

        PreviewLoadingText.Visibility = Visibility.Visible;

        return DecodeAndApplyPreviewAsync(
            new WeakReference<HistoryGalleryWindow>(this),
            Dispatcher,
            _thumbnailCache,
            _bridge.ReadImageBytes,
            target,
            generation,
            token);
    }

    private static async Task DecodeAndApplyPreviewAsync(
        WeakReference<HistoryGalleryWindow> weakWindow,
        Dispatcher dispatcher,
        HistoryThumbnailCache cache,
        Func<HistoryEntry, byte[]?> readImageBytes,
        HistoryListItemViewModel target,
        long generation,
        CancellationToken token)
    {
        BitmapSource? decoded = await cache.DecodePreviewAsync(
            target.Entry,
            readImageBytes,
            token).ConfigureAwait(false);

        if (token.IsCancellationRequested || !weakWindow.TryGetTarget(out _))
        {
            return;
        }

        try
        {
            await dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested ||
                    !weakWindow.TryGetTarget(out HistoryGalleryWindow? window) ||
                    window._isClosed ||
                    Volatile.Read(ref window._previewGeneration) != generation ||
                    !ReferenceEquals(window._selectedItem, target))
                {
                    return;
                }

                window.PreviewImage.Source = decoded;
                window.PreviewLoadingText.Visibility = Visibility.Collapsed;
            });
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private void UpdateDetailPanel(HistoryListItemViewModel? item)
    {
        if (item is null)
        {
            NoSelectionPanel.Visibility = Visibility.Visible;
            DetailContentGrid.Visibility = Visibility.Collapsed;
            return;
        }

        NoSelectionPanel.Visibility = Visibility.Collapsed;
        DetailContentGrid.Visibility = Visibility.Visible;

        DetailTitleText.Text = item.DisplayTitle;
        string processPart = string.IsNullOrWhiteSpace(item.Entry.SourceProcessName)
            ? "未知进程"
            : item.Entry.SourceProcessName;
        DetailMetaText.Text = $"{processPart} · {item.CapturedTimeFullText} · {item.DimensionsAndSizeText} · {item.DeliveryBadgesText}";

        DetailPinnedBadge.Visibility = item.IsPinned ? Visibility.Visible : Visibility.Collapsed;
        DetailRedactedBadge.Visibility = item.IsRedacted ? Visibility.Visible : Visibility.Collapsed;
        DetailRedactedBadgeText.Text = item.RedactionBadgeText;
        TogglePinEntryButton.Content = item.IsPinned ? "取消收藏" : "收藏";

        UpdateOcrSection(item);
    }

    private void UpdateOcrSection(HistoryListItemViewModel item)
    {
        bool hasText = item.HasOcrText;
        CopyOcrTextButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        ToggleOcrExpandButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        ExtractOcrButton.IsEnabled = !_isRunningOcr && _bridge.RecognizeAndSaveOcrAsync is not null;
        ExtractOcrButton.Content = _isRunningOcr
            ? "正在识别..."
            : hasText ? "重新提取 (OCR)" : "提取文字 (OCR)";

        if (hasText)
        {
            OcrHeaderStatusText.Text = $"OCR 文字（{item.OcrText.Length} 字）：{item.OcrPreviewSnippet}";
            OcrTextBox.Text = item.OcrText;
            OcrTextBox.Visibility = _isOcrExpanded ? Visibility.Visible : Visibility.Collapsed;
            ToggleOcrExpandButton.Content = _isOcrExpanded ? "收起" : "展开";
        }
        else
        {
            OcrHeaderStatusText.Text = "OCR 文字：尚未提取（点击按需对已烘焙图识别，绝不触发自动脱敏）";
            OcrTextBox.Text = string.Empty;
            OcrTextBox.Visibility = Visibility.Collapsed;
        }
    }
}
