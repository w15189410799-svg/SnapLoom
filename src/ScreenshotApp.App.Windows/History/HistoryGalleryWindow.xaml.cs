using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Chrome;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 原生深色 Master-Detail 历史快搜浮窗：
/// - 零第三方 UI 依赖、AllowsTransparency="False" 硬件加速、VirtualizingStackPanel(Recycling) 真虚拟化；
/// - 关窗 OnClosed 严格执行 6 步彻底销毁，确保零内存泄漏、零事件订阅残留、LiveDIBs=0。
/// </summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "WPF Window owns HistoryThumbnailCache and CancellationTokenSource fields and disposes them deterministically in OnClosed.")]
public sealed partial class HistoryGalleryWindow : Window
{
    internal static readonly TimeSpan SearchDebounceDelay = TimeSpan.FromMilliseconds(80);
    internal static readonly TimeSpan PreviewDebounceDelay = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan PauseCountdownInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FeedbackBadgeDuration = TimeSpan.FromMilliseconds(2400);

    private readonly HistoryWindowBridge _bridge;
    private readonly HistoryThumbnailCache _thumbnailCache;
    private readonly ObservableCollection<HistoryListItemViewModel> _items = [];
    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly DispatcherTimer _previewDebounceTimer;
    private readonly DispatcherTimer _pauseCountdownTimer;
    private readonly DispatcherTimer _feedbackHideTimer;

    private RefCountedCts? _windowLifetimeCts = new();
    private CancellationTokenSource? _previewLoadCts;
    private CancellationTokenSource? _ocrCts;
    private CancellationTokenSource? _customActionCts;
    private HistoryFilterKind _activeFilter = HistoryFilterKind.All;
    private HistoryListItemViewModel? _selectedItem;
    private string? _selectedEntryId;
    private string? _selectedMediaSignature;
    private long _previewGeneration;
    private long _ocrRequestGeneration;
    private string? _ocrTargetEntryId;
    private string? _ocrTargetMediaSignature;
    private bool _isOcrExpanded;
    private bool _isRunningOcr;
    private bool _isSyncingSelection;
    private bool _isClosed;

    public HistoryGalleryWindow(HistoryWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        _thumbnailCache = new HistoryThumbnailCache();

        _searchDebounceTimer = new DispatcherTimer { Interval = SearchDebounceDelay };
        _searchDebounceTimer.Tick += OnSearchDebounceTick;

        _previewDebounceTimer = new DispatcherTimer { Interval = PreviewDebounceDelay };
        _previewDebounceTimer.Tick += OnPreviewDebounceTick;

        _pauseCountdownTimer = new DispatcherTimer { Interval = PauseCountdownInterval };
        _pauseCountdownTimer.Tick += OnPauseCountdownTick;

        _feedbackHideTimer = new DispatcherTimer { Interval = FeedbackBadgeDuration };
        _feedbackHideTimer.Tick += OnFeedbackHideTick;

        InitializeComponent();
        DarkWindowChromeHelper.Apply(this, WindowChromeRoot);

        HistoryListBox.ItemsSource = _items;
        _bridge.StateChanged += OnBridgeStateChanged;

        RefreshCustomActionsButtonVisibility();
        RefreshPauseAndPolicyBanners();
        RefreshEntries(preserveSelection: false);
    }

    internal ObservableCollection<HistoryListItemViewModel> Items => _items;

    internal HistoryListItemViewModel? SelectedItem => _selectedItem;

    internal HistoryThumbnailCache ThumbnailCache => _thumbnailCache;

    internal HistoryFilterKind ActiveFilter => _activeFilter;

    internal bool IsClearConfirmVisible => ClearConfirmBannerBorder.Visibility == Visibility.Visible;

    internal bool IsPauseBannerVisible => PauseBannerBorder.Visibility == Visibility.Visible;

    internal bool IsClosed => _isClosed;

    internal bool IsRunningOcr => _isRunningOcr;

    internal Func<ModifierKeys>? ModifiersResolverForTesting { get; set; }

    private ModifierKeys CurrentModifiers => ModifiersResolverForTesting?.Invoke() ?? Keyboard.Modifiers;

    /// <summary>
    /// 全局 Win32 F3 贴图热键在历史浮窗激活态下的定向转发：先刷新待执行搜索防抖，再贴图选中项；
    /// 即使当前无选中项也吞掉该热键，避免误回退贴系统剪贴板旧图。
    /// </summary>
    internal bool TryHandleGlobalPinHotkey()
    {
        return TryHandleGlobalPinHotkeyCore(isWindowActive: IsActive);
    }

    internal bool TryHandleGlobalPinHotkeyCore(bool isWindowActive)
    {
        if (_isClosed || !isWindowActive)
        {
            return false;
        }

        FlushPendingSearchIfNeeded();
        if (_selectedItem is not null)
        {
            TriggerPinSelectedImage();
        }

        return true;
    }

    public void FocusSearchBox(bool selectAll = false)
    {
        if (_isClosed)
        {
            return;
        }

        if (IsLightboxOpen)
        {
            CloseLightbox();
        }

        _ = SearchTextBox.Focus();
        _ = Keyboard.Focus(SearchTextBox);
        if (selectAll)
        {
            SearchTextBox.SelectAll();
        }
    }

    private void OnWindowPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_isClosed || !IsLightboxOpen)
        {
            return;
        }

        e.Handled = true;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        FocusSearchBox();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = CurrentModifiers;

        if (modifiers == ModifierKeys.Control && key == Key.F)
        {
            e.Handled = true;
            FocusSearchBox(selectAll: true);
            return;
        }

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.S)
        {
            FlushPendingSearchIfNeeded();
            if (_selectedItem is not null)
            {
                e.Handled = true;
                TriggerQuickSaveSelectedImage();
            }

            return;
        }

        if (modifiers == ModifierKeys.Control && key == Key.S)
        {
            FlushPendingSearchIfNeeded();
            if (_selectedItem is not null)
            {
                e.Handled = true;
                TriggerSaveSelectedImage();
            }

            return;
        }

        if (modifiers == ModifierKeys.None && key == Key.Escape)
        {
            e.Handled = true;
            if (IsLightboxOpen)
            {
                CloseLightbox();
            }
            else if (IsClearConfirmVisible)
            {
                HideClearConfirmBanner();
            }
            else
            {
                Close();
            }

            return;
        }

        if (IsLightboxOpen)
        {
            HandleLightboxKeyDown(key, modifiers, e);
            return;
        }

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.C)
        {
            bool hasTextSelection = (SearchTextBox.IsKeyboardFocusWithin && SearchTextBox.SelectionLength > 0) ||
                (OcrTextBox.IsKeyboardFocusWithin && OcrTextBox.SelectionLength > 0);
            if (!hasTextSelection)
            {
                FlushPendingSearchIfNeeded();
                if (_selectedItem is not null && _bridge.CopyFilePath is not null)
                {
                    e.Handled = true;
                    TriggerCopySelectedFilePath();
                }
            }

            return;
        }

        if (SearchTextBox.IsKeyboardFocusWithin)
        {
            HandleSearchBoxKeyDown(key, modifiers, e);
            return;
        }

        if (OcrTextBox.IsKeyboardFocusWithin)
        {
            if (modifiers == ModifierKeys.Control && key == Key.C &&
                OcrTextBox.SelectionLength == 0 && _selectedItem is not null)
            {
                e.Handled = true;
                TriggerCopySelectedImage();
            }

            return;
        }

        HandleListAndGlobalKeyDown(key, modifiers, e);
    }

    private void HandleSearchBoxKeyDown(Key key, ModifierKeys modifiers, KeyEventArgs e)
    {
        if (modifiers == ModifierKeys.None && key == Key.Down)
        {
            FlushPendingSearchIfNeeded();
            if (_items.Count > 0)
            {
                e.Handled = true;
                FocusHistoryList();
            }

            return;
        }

        if (modifiers == ModifierKeys.None && key == Key.Enter)
        {
            FlushPendingSearchIfNeeded();
            if (_selectedItem is not null)
            {
                e.Handled = true;
                TriggerCopySelectedImage();
            }

            return;
        }

        if (modifiers == ModifierKeys.None && key == Key.F3)
        {
            FlushPendingSearchIfNeeded();
            if (_selectedItem is not null)
            {
                e.Handled = true;
                TriggerPinSelectedImage();
            }

            return;
        }

        if (modifiers == ModifierKeys.Control && key == Key.C && SearchTextBox.SelectionLength == 0)
        {
            FlushPendingSearchIfNeeded();
            if (_selectedItem is not null)
            {
                e.Handled = true;
                TriggerCopySelectedImage();
            }
        }
    }

    private void HandleListAndGlobalKeyDown(Key key, ModifierKeys modifiers, KeyEventArgs e)
    {
        if (_selectedItem is null)
        {
            return;
        }

        if (modifiers == ModifierKeys.None && key == Key.Enter)
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase)
            {
                return;
            }

            e.Handled = true;
            TriggerCopySelectedImage();
            return;
        }

        if (modifiers == ModifierKeys.Control && key == Key.C)
        {
            e.Handled = true;
            TriggerCopySelectedImage();
            return;
        }

        if (modifiers == ModifierKeys.None && (key == Key.F3 || key == Key.P))
        {
            e.Handled = true;
            TriggerPinSelectedImage();
            return;
        }

        if (modifiers == ModifierKeys.None && key == Key.Space)
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase)
            {
                return;
            }

            e.Handled = true;
            TriggerEnqueueSelectedImage();
            return;
        }

        if (modifiers == ModifierKeys.None && key == Key.B)
        {
            e.Handled = true;
            TriggerBeautifySelectedImage();
            return;
        }

        if (modifiers == ModifierKeys.None && key == Key.Z)
        {
            e.Handled = true;
            OpenLightbox();
            return;
        }

        if (modifiers == ModifierKeys.None && key == Key.Delete)
        {
            e.Handled = true;
            TriggerDeleteSelectedEntry();
        }
    }

    private void FocusHistoryList()
    {
        if (_items.Count == 0)
        {
            return;
        }

        if (HistoryListBox.SelectedIndex < 0)
        {
            HistoryListBox.SelectedIndex = 0;
        }

        object? targetItem = HistoryListBox.SelectedItem ?? _items[0];
        HistoryListBox.ScrollIntoView(targetItem);
        HistoryListBox.UpdateLayout();

        if (HistoryListBox.ItemContainerGenerator.ContainerFromItem(targetItem) is ListBoxItem container)
        {
            _ = container.Focus();
            _ = Keyboard.Focus(container);
        }
        else
        {
            _ = HistoryListBox.Focus();
            _ = Keyboard.Focus(HistoryListBox);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;

        // 第 1 步：取消全部窗口级 CTS（各在途异步任务在其 finally 退出后安全 Dispose，杜绝并发 ObjectDisposedException）
        CloseLightbox();
        CancelAndDetachCts(ref _previewLoadCts);
        CancelActiveOcr();
        CancelAndDetachCts(ref _customActionCts);
        RefCountedCts? lifetimeCts = Interlocked.Exchange(ref _windowLifetimeCts, null);
        lifetimeCts?.CancelAndReleaseOwner();

        // 第 2 步：停止并解绑所有 DispatcherTimer 及 Bridge 事件订阅
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Tick -= OnSearchDebounceTick;
        _previewDebounceTimer.Stop();
        _previewDebounceTimer.Tick -= OnPreviewDebounceTick;
        _pauseCountdownTimer.Stop();
        _pauseCountdownTimer.Tick -= OnPauseCountdownTick;
        _feedbackHideTimer.Stop();
        _feedbackHideTimer.Tick -= OnFeedbackHideTick;
        _bridge.StateChanged -= OnBridgeStateChanged;

        // 第 3 步：彻底置空右侧预览 ImageSource 引用
        _ = Interlocked.Increment(ref _previewGeneration);
        PreviewImage.Source = null;

        // 第 4 步：置空每个列表项 VM 缩略图、断开 ItemsSource / 焦点与可视化树并清空 40 项 LRU 缩略图缓存
        FocusManager.SetFocusedElement(this, null);
        if (IsKeyboardFocusWithin ||
            (Keyboard.FocusedElement is DependencyObject focused && Window.GetWindow(focused) == this))
        {
            Keyboard.ClearFocus();
        }

        for (int i = 0; i < _items.Count; i++)
        {
            _items[i].ClearThumbnailAndInvalidate();
        }

        _items.Clear();
        HistoryListBox.SelectedItem = null;
        HistoryListBox.ItemsSource = null;
        _selectedItem = null;
        _selectedEntryId = null;
        _selectedMediaSignature = null;
        CustomActionsButton.ContextMenu = null;
        DataContext = null;
        Content = null;
        _thumbnailCache.Clear();
        _thumbnailCache.Dispose();

        // 第 5 步：触发 Closed 事件，使 App 侧同步置空 _historyWindow 与 _historyBridge
        base.OnClosed(e);

        // 第 6 步：非阻塞提示回收已释放的大图像内存
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
    }

    private static void CancelAndDetachCts(ref CancellationTokenSource? field)
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref field, null);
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
        }
    }

    /// <summary>
    /// 供多并发后台缩略图加载共享的引用计数 CTS：关窗时只 Cancel 并释放窗口自身持有的初始引用，
    /// 待最后一个在途任务退出 finally 后由归零方确定性 Dispose，彻底杜绝并发 ObjectDisposedException。
    /// </summary>
    private sealed class RefCountedCts
    {
        private readonly CancellationTokenSource _cts = new();
        private int _refCount = 1;
        private int _cancelled;

        public bool TryAcquire(out CancellationToken token)
        {
            while (true)
            {
                int current = Volatile.Read(ref _refCount);
                if (current <= 0 || Volatile.Read(ref _cancelled) != 0)
                {
                    token = default;
                    return false;
                }

                if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                {
                    token = _cts.Token;
                    return true;
                }
            }
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                _cts.Dispose();
            }
        }

        public void CancelAndReleaseOwner()
        {
            if (Interlocked.Exchange(ref _cancelled, 1) != 0)
            {
                return;
            }

            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            Release();
        }
    }
}
