using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Chrome;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.App.Windows.Beautify;

/// <summary>
/// 按需懒创建的轻量美化出片预览窗（无透明层硬件加速，关闭即彻底释放零常驻内存）。
/// </summary>
public sealed partial class BeautifyPreviewWindow : Window
{
    private readonly CapturedImage _sourceImage;
    private readonly PinWindowCallbacks? _callbacks;
    private readonly DispatcherTimer _statusBadgeTimer;
    private readonly Dictionary<BeautifyBackgroundPreset, RadioButton> _swatchButtons = [];
    private readonly bool _allowPushToQueue;
    private readonly Action? _onDelivered;

    private BeautifyOptions _options;
    private BeautifyLayoutResult _currentFullLayout;
    private bool _isSyncingControls;
    private bool _isClosed;
    private int _deliveredNotified;

    public BeautifyPreviewWindow(
        CapturedImage sourceImage,
        PinWindowCallbacks? callbacks = null,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        HistoryPinBinding? sourceHistoryBinding = null,
        int sourceRedactionCount = 0,
        bool allowPushToQueue = true,
        Action? onDelivered = null)
    {
        ArgumentNullException.ThrowIfNull(sourceImage);

        _sourceImage = sourceImage;
        _callbacks = callbacks;
        _allowPushToQueue = allowPushToQueue;
        _onDelivered = onDelivered;
        SourceWindowTitle = sourceWindowTitle ?? string.Empty;
        SourceProcessName = sourceProcessName ?? string.Empty;
        SourceHistoryBinding = sourceHistoryBinding;
        SourceRedactionCount = Math.Max(0, sourceRedactionCount);
        _options = (callbacks?.GetBeautifyPreferences?.Invoke() ?? BeautifyOptions.Default).Normalize();
        _currentFullLayout = BeautifyLayoutMath.ComputeLayout(_sourceImage.Width, _sourceImage.Height, _options);

        InitializeComponent();
        DarkWindowChromeHelper.Apply(this, WindowChromeRoot);

        if (!_allowPushToQueue)
        {
            EnqueueBeautifiedButton.Visibility = Visibility.Collapsed;
            SecondaryActionsGrid.Columns = 1;
        }

        _statusBadgeTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1250)
        };
        _statusBadgeTimer.Tick += OnStatusBadgeTimerTick;

        BuildBackgroundSwatches();
        SyncControlsFromOptions();
        RefreshPreview();

        PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    public BeautifyOptions CurrentOptions => _options;

    public BeautifyLayoutResult CurrentFullLayout => _currentFullLayout;

    internal string SourceWindowTitle { get; }

    internal string SourceProcessName { get; }

    internal HistoryPinBinding? SourceHistoryBinding { get; }

    internal int SourceRedactionCount { get; }

    internal bool AllowPushToQueue => _allowPushToQueue;

    internal bool IsEnqueueButtonVisible => EnqueueBeautifiedButton.Visibility == Visibility.Visible;

    internal bool IsClosed => _isClosed;

    internal string ResolutionBadgeLabelText => ResolutionBadgeText.Text;

    internal string StatusBadgeLabelText => StatusBadgeText.Text;

    internal bool IsStatusBadgeVisible => StatusBadge.Visibility == Visibility.Visible;

    internal ImageSource? CurrentPreviewSource => PreviewImage.Source;

    internal IReadOnlyDictionary<BeautifyBackgroundPreset, RadioButton> SwatchButtons => _swatchButtons;

    internal Func<ModifierKeys>? ModifiersResolverForTesting { get; set; }

    private ModifierKeys CurrentModifiers => ModifiersResolverForTesting?.Invoke() ?? Keyboard.Modifiers;

    public void ApplyOptions(BeautifyOptions options, bool persist = true)
    {
        if (_isClosed)
        {
            return;
        }

        BeautifyOptions normalized = (options ?? BeautifyOptions.Default).Normalize();
        if (normalized == _options)
        {
            return;
        }

        _options = normalized;
        SyncControlsFromOptions();
        RefreshPreview();

        if (persist)
        {
            PersistPreferences();
        }
    }

    public void ResetToDefaults()
    {
        if (_isClosed)
        {
            return;
        }

        bool changed = _options != BeautifyOptions.Default;
        _options = BeautifyOptions.Default;
        SyncControlsFromOptions();
        RefreshPreview();
        if (changed)
        {
            PersistPreferences();
        }

        ShowStatusBadge("已恢复默认");
    }

    public bool CopyBeautifiedImage()
    {
        if (_isClosed || _callbacks?.CopyImage is null)
        {
            return false;
        }

        CapturedImage fullImage = ImageBeautifier.Render(_sourceImage, _options);
        bool copied = false;
        ExecuteCallbackSafely(() => copied = _callbacks.CopyImage(fullImage));
        if (copied)
        {
            ShowStatusBadge("已复制美化图");
            ExecuteCallbackSafely(() => _callbacks.BeautifyDelivered?.Invoke(
                SourceWindowTitle,
                SourceProcessName,
                SourceHistoryBinding,
                fullImage,
                HistoryDeliveryKind.Beautify | HistoryDeliveryKind.Clipboard,
                SourceRedactionCount));
            NotifyDeliveredOnce();
        }

        return copied;
    }

    public bool PushBeautifiedImageToQueue()
    {
        if (_isClosed || !_allowPushToQueue || (_callbacks?.PushToQueueWithContext is null && _callbacks?.PushToQueue is null))
        {
            return false;
        }

        CapturedImage fullImage = ImageBeautifier.Render(_sourceImage, _options);
        bool enqueued = false;
        bool callbackSucceeded = _callbacks.PushToQueueWithContext is not null
            ? ExecuteCallbackSafely(() => enqueued = _callbacks.PushToQueueWithContext(
                fullImage,
                new PinQueueEnqueueContext(SourceWindowTitle, SourceProcessName, SourceHistoryBinding, SourceRedactionCount)))
            : ExecuteCallbackSafely(() => enqueued = _callbacks.PushToQueue!(fullImage));
        if (!callbackSucceeded)
        {
            return false;
        }

        ShowStatusBadge(enqueued ? "已加入队列" : "队列已满");
        if (enqueued)
        {
            ExecuteCallbackSafely(() => _callbacks.BeautifyDelivered?.Invoke(
                SourceWindowTitle,
                SourceProcessName,
                SourceHistoryBinding,
                fullImage,
                HistoryDeliveryKind.Beautify | HistoryDeliveryKind.Queue,
                SourceRedactionCount));
        }

        return enqueued;
    }

    public bool SaveBeautifiedImage()
    {
        if (_isClosed || (_callbacks?.SaveImageWithResult is null && _callbacks?.SaveImage is null))
        {
            return false;
        }

        CapturedImage fullImage = ImageBeautifier.Render(_sourceImage, _options);
        bool saved = false;
        if (_callbacks.SaveImageWithResult is not null)
        {
            if (!ExecuteCallbackSafely(() => saved = _callbacks.SaveImageWithResult(fullImage, this)))
            {
                return false;
            }
        }
        else if (_callbacks.SaveImage is not null)
        {
            if (!ExecuteCallbackSafely(() => _callbacks.SaveImage(fullImage, this)))
            {
                return false;
            }

            saved = true;
        }

        if (saved)
        {
            ShowStatusBadge("已保存图像");
            NotifyDeliveredOnce();
        }

        return saved;
    }

    public bool QuickSaveBeautifiedImage()
    {
        if (_isClosed || _callbacks?.QuickSaveImage is null)
        {
            return false;
        }

        CapturedImage fullImage = ImageBeautifier.Render(_sourceImage, _options);
        bool saved = false;
        if (!ExecuteCallbackSafely(() => saved = _callbacks.QuickSaveImage(fullImage, this)))
        {
            return false;
        }

        if (saved)
        {
            ShowStatusBadge("已快速保存");
            NotifyDeliveredOnce();
        }

        return saved;
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        PreviewKeyDown -= OnWindowPreviewKeyDown;
        _statusBadgeTimer.Stop();
        _statusBadgeTimer.Tick -= OnStatusBadgeTimerTick;
        PreviewImage.Source = null;

        foreach (RadioButton swatch in _swatchButtons.Values)
        {
            swatch.Checked -= OnBackgroundSwatchChecked;
        }

        _swatchButtons.Clear();
        BackgroundSwatchesGrid.Children.Clear();
        base.OnClosed(e);
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = CurrentModifiers;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;

        switch (key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;

            case Key.C when ctrl && !alt:
                _ = CopyBeautifiedImage();
                e.Handled = true;
                break;

            case Key.S when ctrl && shift && !alt:
                _ = QuickSaveBeautifiedImage();
                e.Handled = true;
                break;

            case Key.S when ctrl && !shift && !alt:
                _ = SaveBeautifiedImage();
                e.Handled = true;
                break;

            case Key.Space when !ctrl && !alt && !shift:
                if (_allowPushToQueue)
                {
                    _ = PushBeautifiedImageToQueue();
                }

                e.Handled = true;
                break;
        }
    }

    private void OnCopyBeautifiedClick(object sender, RoutedEventArgs e) => _ = CopyBeautifiedImage();

    private void OnEnqueueBeautifiedClick(object sender, RoutedEventArgs e) => _ = PushBeautifiedImageToQueue();

    private void OnSaveBeautifiedClick(object sender, RoutedEventArgs e) => _ = SaveBeautifiedImage();

    private void OnQuickSaveBeautifiedClick(object sender, RoutedEventArgs e) => _ = QuickSaveBeautifiedImage();

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e) => ResetToDefaults();

    private void NotifyDeliveredOnce()
    {
        if (_onDelivered is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _deliveredNotified, 1) == 0)
        {
            ExecuteCallbackSafely(_onDelivered);
        }
    }

    private void PersistPreferences()
    {
        ExecuteCallbackSafely(() => _callbacks?.UpdateBeautifyPreferences?.Invoke(_options));
    }

    private void ShowStatusBadge(string message)
    {
        StatusBadgeText.Text = message;
        StatusBadge.Visibility = Visibility.Visible;
        _statusBadgeTimer.Stop();
        _statusBadgeTimer.Start();
    }

    private void OnStatusBadgeTimerTick(object? sender, EventArgs e)
    {
        _statusBadgeTimer.Stop();
        StatusBadge.Visibility = Visibility.Collapsed;
    }

    private bool ExecuteCallbackSafely(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            _callbacks?.OperationFailed?.Invoke(ex);
            return false;
        }
    }
}
