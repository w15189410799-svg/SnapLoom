using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Overlay;

internal enum OverlayTransientFeedbackKind
{
    Busy,
    Success,
    Info,
    Warning
}

/// <summary>
/// 覆盖层窗口的智能脱敏 / 离线提取文字按钮状态与轻量非模态胶囊提示管理（partial class）。
/// </summary>
public sealed partial class OverlayWindow
{
    private static readonly TimeSpan DefaultTransientFeedbackDuration = TimeSpan.FromMilliseconds(2600);
    private static readonly SolidColorBrush BusyFeedbackBorderBrush = CreateFrozenFeedbackBrush(Color.FromArgb(0x88, 0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush SuccessFeedbackBorderBrush = CreateFrozenFeedbackBrush(Color.FromArgb(0x99, 0x22, 0xC5, 0x5E));
    private static readonly SolidColorBrush InfoFeedbackBorderBrush = CreateFrozenFeedbackBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush WarningFeedbackBorderBrush = CreateFrozenFeedbackBrush(Color.FromArgb(0xAA, 0xF5, 0x9E, 0x0B));

    private DispatcherTimer? _transientFeedbackTimer;

    internal Button SmartRedactButtonControl => SmartRedactButton;

    internal Button ExtractTextButtonControl => ExtractTextButton;

    internal bool IsTransientFeedbackVisible => TransientFeedbackBadge.Visibility == Visibility.Visible;

    internal string TransientFeedbackMessage => TransientFeedbackText.Text;

    internal LogicalRect TransientFeedbackPlacement { get; private set; } = LogicalRect.Empty;

    internal void SyncOcrToolbarBusyState()
    {
        bool enabled = !_coordinator.IsOcrBusy;
        SmartRedactButton.IsEnabled = enabled;
        ExtractTextButton.IsEnabled = enabled;
    }

    internal void ShowTransientFeedback(
        string message,
        OverlayTransientFeedbackKind kind,
        PixelRect physicalSelection,
        bool autoHide = true)
    {
        if (string.IsNullOrWhiteSpace(message) || ActionToolbar.Visibility != Visibility.Visible || ActionToolbarPlacement.IsEmpty)
        {
            HideTransientFeedback();
            return;
        }

        TransientFeedbackText.Text = message;
        TransientFeedbackBadge.BorderBrush = kind switch
        {
            OverlayTransientFeedbackKind.Busy => BusyFeedbackBorderBrush,
            OverlayTransientFeedbackKind.Success => SuccessFeedbackBorderBrush,
            OverlayTransientFeedbackKind.Warning => WarningFeedbackBorderBrush,
            _ => InfoFeedbackBorderBrush
        };

        TransientFeedbackBadge.Visibility = Visibility.Visible;
        PositionTransientFeedbackBadge(physicalSelection);

        if (autoHide)
        {
            RestartTransientFeedbackTimer(DefaultTransientFeedbackDuration);
        }
        else
        {
            _transientFeedbackTimer?.Stop();
        }
    }

    internal void HideTransientFeedback()
    {
        _transientFeedbackTimer?.Stop();
        TransientFeedbackBadge.Visibility = Visibility.Collapsed;
        TransientFeedbackText.Text = string.Empty;
        TransientFeedbackPlacement = LogicalRect.Empty;
    }

    private void SyncTransientFeedbackPlacement(PixelRect physicalSelection)
    {
        if (TransientFeedbackBadge.Visibility != Visibility.Visible)
        {
            return;
        }

        if (ActionToolbar.Visibility != Visibility.Visible || ActionToolbarPlacement.IsEmpty)
        {
            HideTransientFeedback();
            return;
        }

        PositionTransientFeedbackBadge(physicalSelection);
    }

    private void PositionTransientFeedbackBadge(PixelRect physicalSelection)
    {
        TransientFeedbackBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = TransientFeedbackBadge.DesiredSize.Width > 0 ? TransientFeedbackBadge.DesiredSize.Width : 180.0;
        double height = TransientFeedbackBadge.DesiredSize.Height > 0 ? TransientFeedbackBadge.DesiredSize.Height : 26.0;

        LogicalRect placement = SensitiveRedactionWorkflowMath.ComputeFeedbackBadgePlacement(
            ActionToolbarPlacement,
            physicalSelection,
            Monitor,
            width,
            height);

        if (placement.IsEmpty)
        {
            HideTransientFeedback();
            return;
        }

        Canvas.SetLeft(TransientFeedbackBadge, placement.X);
        Canvas.SetTop(TransientFeedbackBadge, placement.Y);
        TransientFeedbackPlacement = placement;
    }

    private void RestartTransientFeedbackTimer(TimeSpan duration)
    {
        if (_transientFeedbackTimer is null)
        {
            _transientFeedbackTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _transientFeedbackTimer.Tick += OnTransientFeedbackTimerTick;
        }

        _transientFeedbackTimer.Stop();
        _transientFeedbackTimer.Interval = duration;
        _transientFeedbackTimer.Start();
    }

    private void OnTransientFeedbackTimerTick(object? sender, EventArgs e)
    {
        HideTransientFeedback();
    }

    private void DisposeTransientFeedbackTimer()
    {
        if (_transientFeedbackTimer is not null)
        {
            _transientFeedbackTimer.Stop();
            _transientFeedbackTimer.Tick -= OnTransientFeedbackTimerTick;
            _transientFeedbackTimer = null;
        }
    }

    private void OnSmartRedactButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleSmartRedactSelection);
    }

    private void OnExtractTextButtonClick(object sender, RoutedEventArgs e)
    {
        ExecuteUiActionSafely(_coordinator.HandleExtractTextFromSelection);
    }

    private static SolidColorBrush CreateFrozenFeedbackBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
