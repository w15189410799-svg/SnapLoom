using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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

    private BeautifyOptions _options;
    private BeautifyLayoutResult _currentFullLayout;
    private bool _isSyncingControls;
    private bool _isClosed;

    public BeautifyPreviewWindow(
        CapturedImage sourceImage,
        PinWindowCallbacks? callbacks = null,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        HistoryPinBinding? sourceHistoryBinding = null)
    {
        ArgumentNullException.ThrowIfNull(sourceImage);

        _sourceImage = sourceImage;
        _callbacks = callbacks;
        SourceWindowTitle = sourceWindowTitle ?? string.Empty;
        SourceProcessName = sourceProcessName ?? string.Empty;
        SourceHistoryBinding = sourceHistoryBinding;
        _options = (callbacks?.GetBeautifyPreferences?.Invoke() ?? BeautifyOptions.Default).Normalize();
        _currentFullLayout = BeautifyLayoutMath.ComputeLayout(_sourceImage.Width, _sourceImage.Height, _options);

        InitializeComponent();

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
                HistoryDeliveryKind.Beautify | HistoryDeliveryKind.Clipboard));
        }

        return copied;
    }

    public bool PushBeautifiedImageToQueue()
    {
        if (_isClosed || _callbacks?.PushToQueue is null)
        {
            return false;
        }

        CapturedImage fullImage = ImageBeautifier.Render(_sourceImage, _options);
        bool enqueued = false;
        if (!ExecuteCallbackSafely(() => enqueued = _callbacks.PushToQueue(fullImage)))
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
                HistoryDeliveryKind.Beautify | HistoryDeliveryKind.Queue));
        }

        return enqueued;
    }

    public void SaveBeautifiedImage()
    {
        if (_isClosed || _callbacks?.SaveImage is null)
        {
            return;
        }

        CapturedImage fullImage = ImageBeautifier.Render(_sourceImage, _options);
        ExecuteCallbackSafely(() => _callbacks.SaveImage(fullImage, this));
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

            case Key.S when ctrl && !alt:
                SaveBeautifiedImage();
                e.Handled = true;
                break;

            case Key.Space when !ctrl && !alt && !shift:
                _ = PushBeautifiedImageToQueue();
                e.Handled = true;
                break;
        }
    }

    private void OnCopyBeautifiedClick(object sender, RoutedEventArgs e) => _ = CopyBeautifiedImage();

    private void OnEnqueueBeautifiedClick(object sender, RoutedEventArgs e) => _ = PushBeautifiedImageToQueue();

    private void OnSaveBeautifiedClick(object sender, RoutedEventArgs e) => SaveBeautifiedImage();

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e) => ResetToDefaults();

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
