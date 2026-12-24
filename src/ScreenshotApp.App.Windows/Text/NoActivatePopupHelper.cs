using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Text;

/// <summary>
/// 字体下拉列表的轻量展示行模型（携带规范字体族名、本地化展示名、懒加载预览 FontFamily 与选中态）。
/// </summary>
public sealed class FontPickerItemViewModel
{
    private FontFamily? _previewFontFamily;

    public FontPickerItemViewModel(string familyKey, string displayName, bool isSelected, bool isCommon)
    {
        FamilyKey = familyKey;
        DisplayName = displayName;
        IsSelected = isSelected;
        IsCommon = isCommon;
    }

    public string FamilyKey { get; }

    public string DisplayName { get; }

    public bool IsSelected { get; }

    public bool IsCommon { get; }

    public FontFamily PreviewFontFamily =>
        _previewFontFamily ??= SystemFontCatalog.ResolvePreviewWpfFontFamily(FamilyKey);

    public Visibility CheckmarkVisibility => IsSelected ? Visibility.Visible : Visibility.Hidden;
}

/// <summary>
/// 防止 StaysOpen="False" 的 WPF Popup 在用户再次点击自身触发按钮时，
/// 因外部点击捕获先关闭 Popup 再由同一次鼠标点击触发 Button.Click 而导致“闪关后立即重开”。
/// </summary>
internal sealed class PopupToggleReopenGuard
{
    private static readonly long DefaultSuppressWindowTicks = Stopwatch.Frequency / 4; // 250ms

    private readonly Func<long> _timestampProvider;
    private readonly Func<FrameworkElement, bool> _pointerInsideChecker;
    private readonly long _suppressWindowTicks;
    private bool _closingProgrammatically;
    private bool _suppressNextClick;
    private long _lastExternalCloseOnTriggerTicks;

    public PopupToggleReopenGuard(
        Func<long>? timestampProvider = null,
        Func<FrameworkElement, bool>? pointerInsideChecker = null,
        long? suppressWindowTicks = null)
    {
        _timestampProvider = timestampProvider ?? Stopwatch.GetTimestamp;
        _pointerInsideChecker = pointerInsideChecker ?? IsPointerInsideTriggerElement;
        _suppressWindowTicks = suppressWindowTicks ?? DefaultSuppressWindowTicks;
    }

    public void MarkProgrammaticClose()
    {
        _closingProgrammatically = true;
    }

    public void NotifyOpened()
    {
        _closingProgrammatically = false;
        _suppressNextClick = false;
        _lastExternalCloseOnTriggerTicks = 0;
    }

    public void NotifyClosed(FrameworkElement triggerElement)
    {
        if (_closingProgrammatically)
        {
            _closingProgrammatically = false;
            _suppressNextClick = false;
            _lastExternalCloseOnTriggerTicks = 0;
            return;
        }

        if (_pointerInsideChecker(triggerElement))
        {
            _lastExternalCloseOnTriggerTicks = _timestampProvider();
            _suppressNextClick = true;
        }
        else
        {
            _lastExternalCloseOnTriggerTicks = 0;
            _suppressNextClick = false;
        }
    }

    public bool ShouldHandleTriggerPreviewMouseLeftButtonDown()
    {
        if (_lastExternalCloseOnTriggerTicks > 0 &&
            (_timestampProvider() - _lastExternalCloseOnTriggerTicks) <= _suppressWindowTicks)
        {
            _lastExternalCloseOnTriggerTicks = 0;
            _suppressNextClick = false;
            return true;
        }

        _lastExternalCloseOnTriggerTicks = 0;
        _suppressNextClick = false;
        return false;
    }

    public bool ConsumeClickSuppression()
    {
        if (!_suppressNextClick)
        {
            return false;
        }

        bool withinWindow = _lastExternalCloseOnTriggerTicks > 0 &&
                            (_timestampProvider() - _lastExternalCloseOnTriggerTicks) <= _suppressWindowTicks;
        _suppressNextClick = false;
        _lastExternalCloseOnTriggerTicks = 0;
        return withinWindow;
    }

    private static bool IsPointerInsideTriggerElement(FrameworkElement element)
    {
        if (!element.IsVisible)
        {
            return false;
        }

        if (element.IsMouseOver)
        {
            return true;
        }

        if (PresentationSource.FromVisual(element) is null ||
            element.ActualWidth <= 0 ||
            element.ActualHeight <= 0)
        {
            return false;
        }

        Point pos = Mouse.GetPosition(element);
        return pos.X >= 0 &&
               pos.X <= element.ActualWidth &&
               pos.Y >= 0 &&
               pos.Y <= element.ActualHeight;
    }
}

/// <summary>
/// 为伴生非激活工具窗（WS_EX_NOACTIVATE）上的 WPF Popup 注入 Win32 不抢焦保护：
/// 打开时附加 WS_EX_NOACTIVATE 并钩住 WM_MOUSEACTIVATE => MA_NOACTIVATE，关闭时确定性摘除钩子。
/// </summary>
internal sealed class NoActivatePopupGuard
{
    private HwndSource? _attachedSource;

    public void Attach(Popup popup)
    {
        Detach();
        if (popup.Child is null)
        {
            return;
        }

        if (PresentationSource.FromVisual(popup.Child) is HwndSource source && source.Handle != nint.Zero)
        {
            Win32WindowHelper.ApplyNoActivateToolWindowStyle(source.Handle);
            source.AddHook(WndProc);
            _attachedSource = source;
        }
    }

    public void Detach()
    {
        if (_attachedSource is not null)
        {
            _attachedSource.RemoveHook(WndProc);
            _attachedSource = null;
        }
    }

    private static nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (Win32WindowHelper.TryHandleNoActivateMessage(msg, out nint result))
        {
            handled = true;
            return result;
        }

        return nint.Zero;
    }
}
