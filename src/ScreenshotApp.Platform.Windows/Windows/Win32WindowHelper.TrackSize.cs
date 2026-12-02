using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Windows;

public static partial class Win32WindowHelper
{
    public const int DefaultUnboundedMaxTrackPixels = 32_768;

    /// <summary>
    /// 响应 WM_GETMINMAXINFO 放宽无边框放大/跨 DPI 窗口的最大跟踪尺寸，
    /// 防止 Windows 默认按主屏/虚拟屏分辨率 + 20px（如无头环境 1024+20=1044px）硬截断 SetWindowPos 物理尺寸。
    /// </summary>
    public static unsafe bool TryHandleUnboundedTrackSizeMessage(
        int msg,
        nint lParam,
        int maxTrackWidth = DefaultUnboundedMaxTrackPixels,
        int maxTrackHeight = DefaultUnboundedMaxTrackPixels)
    {
        if ((uint)msg != NativeMethods.WmGetMinMaxInfo || lParam == nint.Zero)
        {
            return false;
        }

        int safeMaxW = Math.Max(1, maxTrackWidth);
        int safeMaxH = Math.Max(1, maxTrackHeight);
        MinMaxInfo* info = (MinMaxInfo*)lParam;

        if (info->PtMinTrackSize.X <= 0)
        {
            info->PtMinTrackSize.X = 1;
        }

        if (info->PtMinTrackSize.Y <= 0)
        {
            info->PtMinTrackSize.Y = 1;
        }

        if (info->PtMaxTrackSize.X < safeMaxW)
        {
            info->PtMaxTrackSize.X = safeMaxW;
        }

        if (info->PtMaxTrackSize.Y < safeMaxH)
        {
            info->PtMaxTrackSize.Y = safeMaxH;
        }

        if (info->PtMaxSize.X < safeMaxW)
        {
            info->PtMaxSize.X = safeMaxW;
        }

        if (info->PtMaxSize.Y < safeMaxH)
        {
            info->PtMaxSize.Y = safeMaxH;
        }

        return true;
    }
}
