using System.Buffers.Binary;
using ScreenshotApp.Platform.Windows.Dpi;
using ScreenshotApp.Platform.Windows.Interop;

namespace ScreenshotApp.Platform.Windows.Tray;

public sealed unsafe partial class Win32TrayIcon
{
    /// <summary>
    /// 优先按当前系统小图标实际物理尺寸加载主程序嵌入应用图标（MAKEINTRESOURCE(32512)），
    /// 若运行在无嵌入图标宿主（如 testhost / dotnet）则依次回退至提供的 ICO 字节流或内置矢量回退图标。
    /// 返回的 HICON 由调用方独占所有权，必须在 CleanupHandles 中调用 DestroyIcon 释放。
    /// </summary>
    internal static nint CreateApplicationOrDefaultTrayIcon(ReadOnlySpan<byte> fallbackIcoBytes = default)
    {
        nint exeIcon = TryLoadExecutableAppIcon();
        if (exeIcon != nint.Zero)
        {
            return exeIcon;
        }

        if (!fallbackIcoBytes.IsEmpty)
        {
            nint resourceIcon = TryCreateIconFromIcoBytes(fallbackIcoBytes);
            if (resourceIcon != nint.Zero)
            {
                return resourceIcon;
            }
        }

        return CreateDefaultTrayIcon();
    }

    internal static nint TryLoadExecutableAppIcon()
    {
        (int cx, int cy) = GetSystemSmallIconSize();
        nint hModule = NativeMethods.GetModuleHandleW(null);
        if (hModule == nint.Zero)
        {
            return nint.Zero;
        }

        // 不使用 LR_SHARED，确保返回的 HICON 为独立副本且可被 CleanupHandles 安全 DestroyIcon。
        return NativeMethods.LoadImageByIdW(
            hModule,
            new nint(NativeMethods.IdiApplication),
            NativeMethods.ImageIcon,
            cx,
            cy,
            NativeMethods.LrDefaultColor);
    }

    internal static nint TryCreateIconFromIcoBytes(ReadOnlySpan<byte> icoBytes, int desiredWidth = 0, int desiredHeight = 0)
    {
        if (icoBytes.Length < 6)
        {
            return nint.Zero;
        }

        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(0, 2));
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(2, 2));
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(4, 2));
        if (reserved != 0 || type != 1 || count == 0 || 6 + (count * 16) > icoBytes.Length)
        {
            return nint.Zero;
        }

        int cx = desiredWidth;
        int cy = desiredHeight;
        if (cx <= 0 || cy <= 0)
        {
            (cx, cy) = GetSystemSmallIconSize();
        }

        int target = Math.Max(cx, cy);
        int bestOffset = -1;
        int bestSize = 0;
        int bestDim = 0;
        bool bestMeetsTarget = false;

        for (int i = 0; i < count; i++)
        {
            int entryOffset = 6 + (i * 16);
            int width = icoBytes[entryOffset] == 0 ? 256 : icoBytes[entryOffset];
            int height = icoBytes[entryOffset + 1] == 0 ? 256 : icoBytes[entryOffset + 1];
            uint bytesInRes = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.Slice(entryOffset + 8, 4));
            uint imageOffset = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.Slice(entryOffset + 12, 4));

            if (bytesInRes == 0 || (ulong)imageOffset + bytesInRes > (ulong)icoBytes.Length)
            {
                continue;
            }

            int dim = Math.Max(width, height);
            bool meetsTarget = dim >= target;
            bool isBetter = bestOffset < 0
                || (meetsTarget && !bestMeetsTarget)
                || (meetsTarget && bestMeetsTarget && dim < bestDim)
                || (!meetsTarget && !bestMeetsTarget && dim > bestDim);

            if (isBetter)
            {
                bestOffset = (int)imageOffset;
                bestSize = (int)bytesInRes;
                bestDim = dim;
                bestMeetsTarget = meetsTarget;
            }
        }

        if (bestOffset < 0 || bestSize <= 0)
        {
            return nint.Zero;
        }

        ReadOnlySpan<byte> frame = icoBytes.Slice(bestOffset, bestSize);
        fixed (byte* framePtr = frame)
        {
            return NativeMethods.CreateIconFromResourceEx(
                framePtr,
                (uint)bestSize,
                fIcon: true,
                NativeMethods.IconResourceFormatVersion,
                cx,
                cy,
                NativeMethods.LrDefaultColor);
        }
    }

    private static (int Width, int Height) GetSystemSmallIconSize()
    {
        using DpiAwarenessScope dpiScope = DpiAwarenessScope.EnterPerMonitorV2();
        int cx = NativeMethods.GetSystemMetrics(NativeMethods.SmCxSmIcon);
        int cy = NativeMethods.GetSystemMetrics(NativeMethods.SmCySmIcon);
        return (Math.Max(16, cx), Math.Max(16, cy));
    }
}
