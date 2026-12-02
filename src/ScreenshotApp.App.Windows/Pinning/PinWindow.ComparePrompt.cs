using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 双贴图拖拽重叠 >= 50% 时的非侵入式底部对比提示胶囊与右键对比菜单管理（partial class）。
/// 使用 WeakReference 引用目标贴图并在目标关窗/隐藏/磁吸或 3.5 秒超时后自动清理，绝不泄漏已关闭贴图。
/// </summary>
public sealed partial class PinWindow
{
    private static readonly TimeSpan ComparePromptAutoHideDuration = TimeSpan.FromMilliseconds(3500);

    private WeakReference<PinWindow>? _comparePromptTargetRef;
    private DispatcherTimer? _comparePromptTimer;

    internal bool IsComparePromptVisible => ComparePromptBanner.Visibility == Visibility.Visible;

    internal Button ComparePromptActionButtonControl => ComparePromptActionButton;

    internal Button ComparePromptDismissButtonControl => ComparePromptDismissButton;

    internal MenuItem ComparePinsMenuItemControl => ComparePinsMenuItem;

    internal MenuItem ComparePinsSubMenuItemControl => ComparePinsSubMenuItem;

    internal void ShowComparePrompt(PinWindow target)
    {
        if (_isClosed || _isBatchHidden || IsDocked || _isThumbnailCollapsed || _isAnnotationEditMode || _isRulerMode)
        {
            return;
        }

        if (ReferenceEquals(target, this) || target._isClosed || target._isBatchHidden)
        {
            return;
        }

        _comparePromptTargetRef = new WeakReference<PinWindow>(target);
        ComparePromptBanner.Visibility = Visibility.Visible;

        if (_comparePromptTimer is null)
        {
            _comparePromptTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = ComparePromptAutoHideDuration
            };
            _comparePromptTimer.Tick += OnComparePromptTimerTick;
        }

        _comparePromptTimer.Stop();
        _comparePromptTimer.Interval = ComparePromptAutoHideDuration;
        _comparePromptTimer.Start();
    }

    internal void DismissComparePrompt()
    {
        _comparePromptTimer?.Stop();
        _comparePromptTargetRef = null;
        if (ComparePromptBanner.Visibility != Visibility.Collapsed)
        {
            ComparePromptBanner.Visibility = Visibility.Collapsed;
        }
    }

    internal void ClearComparePromptIfTargeting(PinWindow target)
    {
        if (_comparePromptTargetRef is null)
        {
            return;
        }

        if (!_comparePromptTargetRef.TryGetTarget(out PinWindow? current) || ReferenceEquals(current, target))
        {
            DismissComparePrompt();
        }
    }

    internal bool TryGetActiveComparePromptTarget(out PinWindow target)
    {
        if (ComparePromptBanner.Visibility == Visibility.Visible &&
            _comparePromptTargetRef is not null &&
            _comparePromptTargetRef.TryGetTarget(out PinWindow? resolved) &&
            !ReferenceEquals(resolved, this) &&
            !resolved._isClosed &&
            !resolved._isBatchHidden)
        {
            target = resolved;
            return true;
        }

        target = null!;
        return false;
    }

    internal void RequestCompareWithOtherPin(PinWindow? explicitTarget = null)
    {
        if (_isClosed || _callbacks?.RequestCompareWithPin is null)
        {
            return;
        }

        PinWindow? target = explicitTarget;
        if (target is null && TryGetActiveComparePromptTarget(out PinWindow prompted))
        {
            target = prompted;
        }

        DismissComparePrompt();

        bool opened = false;
        ExecuteCallbackSafely(() => opened = _callbacks.RequestCompareWithPin(this, target));
        if (!opened)
        {
            ShowStatusBadge("至少需要 2 张贴图才能对比");
        }
    }

    private void CleanupComparePromptOnClose()
    {
        DismissComparePrompt();
        ClearCompareSubMenuItems();
        if (_comparePromptTimer is not null)
        {
            _comparePromptTimer.Stop();
            _comparePromptTimer.Tick -= OnComparePromptTimerTick;
            _comparePromptTimer = null;
        }
    }

    private void OnComparePromptTimerTick(object? sender, EventArgs e) => DismissComparePrompt();

    private void OnComparePromptActionButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (TryGetActiveComparePromptTarget(out PinWindow target))
        {
            RequestCompareWithOtherPin(target);
        }
        else
        {
            DismissComparePrompt();
        }
    }

    private void OnComparePromptDismissButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DismissComparePrompt();
    }
}
