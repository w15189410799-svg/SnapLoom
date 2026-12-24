using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Text;

/// <summary>
/// 字体下拉列表的轻量展示行模型（携带规范字体族名、本地化展示名、预览 FontFamily 与选中态）。
/// </summary>
public sealed class FontPickerItemViewModel
{
    public FontPickerItemViewModel(string familyKey, string displayName, bool isSelected, bool isCommon)
    {
        FamilyKey = familyKey;
        DisplayName = displayName;
        IsSelected = isSelected;
        IsCommon = isCommon;
        PreviewFontFamily = SystemFontCatalog.ResolveWpfFontFamily(familyKey);
    }

    public string FamilyKey { get; }

    public string DisplayName { get; }

    public bool IsSelected { get; }

    public bool IsCommon { get; }

    public FontFamily PreviewFontFamily { get; }

    public Visibility CheckmarkVisibility => IsSelected ? Visibility.Visible : Visibility.Hidden;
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
