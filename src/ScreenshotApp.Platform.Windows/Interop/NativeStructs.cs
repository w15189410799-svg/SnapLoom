using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Platform.Windows.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MinMaxInfo
{
    public NativePoint PtReserved;
    public NativePoint PtMaxSize;
    public NativePoint PtMaxPosition;
    public NativePoint PtMinTrackSize;
    public NativePoint PtMaxTrackSize;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;

    public readonly PixelRect ToPixelRect()
    {
        return new PixelRect(Left, Top, Right - Left, Bottom - Top);
    }
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct MonitorInfoExW
{
    public const int DeviceNameCapacity = 32;

    public uint Size;
    public NativeRect MonitorBounds;
    public NativeRect WorkAreaBounds;
    public uint Flags;
    public fixed char DeviceName[DeviceNameCapacity];

    public string GetDeviceName()
    {
        ReadOnlySpan<char> span = MemoryMarshal.CreateReadOnlySpan(ref DeviceName[0], DeviceNameCapacity);
        int nullTerminatorIndex = span.IndexOf('\0');
        return (nullTerminatorIndex >= 0 ? span[..nullTerminatorIndex] : span).ToString();
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct BitmapInfoHeader
{
    public uint Size;
    public int Width;
    public int Height;
    public ushort Planes;
    public ushort BitCount;
    public uint Compression;
    public uint SizeImage;
    public int XPelsPerMeter;
    public int YPelsPerMeter;
    public uint ClrUsed;
    public uint ClrImportant;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RgbQuad
{
    public byte Blue;
    public byte Green;
    public byte Red;
    public byte Reserved;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BitmapInfo
{
    public BitmapInfoHeader Header;
    public RgbQuad Colors;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GdiBitmap
{
    public int Type;
    public int Width;
    public int Height;
    public int WidthBytes;
    public ushort Planes;
    public ushort BitsPixel;
    public nint Bits;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WndClassExW
{
    public uint CbSize;
    public uint Style;
    public nint LpfnWndProc;
    public int CbClsExtra;
    public int CbWndExtra;
    public nint HInstance;
    public nint HIcon;
    public nint HCursor;
    public nint HbrBackground;
    public char* LpszMenuName;
    public char* LpszClassName;
    public nint HIconSm;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CreateStructW
{
    public nint LpCreateParams;
    public nint HInstance;
    public nint HMenu;
    public nint HWndParent;
    public int Cy;
    public int Cx;
    public int Y;
    public int X;
    public int Style;
    public char* LpszName;
    public char* LpszClass;
    public uint DwExStyle;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeMessage
{
    public nint HWnd;
    public uint Message;
    public nuint WParam;
    public nint LParam;
    public uint Time;
    public NativePoint Pt;
}

[StructLayout(LayoutKind.Sequential)]
internal struct IconInfo
{
    public int FIcon;
    public uint XHotspot;
    public uint YHotspot;
    public nint HbmMask;
    public nint HbmColor;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DropFiles
{
    public uint PFiles;
    public NativePoint Pt;
    public int FNc;
    public int FWide;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct NotifyIconDataW
{
    public const int TipCapacity = 128;
    public const int InfoCapacity = 256;
    public const int InfoTitleCapacity = 64;

    public uint CbSize;
    public nint HWnd;
    public uint UId;
    public uint UFlags;
    public uint UCallbackMessage;
    public nint HIcon;
    public fixed char SzTip[TipCapacity];
    public uint DwState;
    public uint DwStateMask;
    public fixed char SzInfo[InfoCapacity];
    public uint UTimeoutOrVersion;
    public fixed char SzInfoTitle[InfoTitleCapacity];
    public uint DwInfoFlags;
    public Guid GuidItem;
    public nint HBalloonIcon;

    public static void CopyToFixedBuffer(string? text, char* destination, int capacity)
    {
        if (capacity <= 0)
        {
            return;
        }

        if (string.IsNullOrEmpty(text))
        {
            destination[0] = '\0';
            return;
        }

        int copyLength = Math.Min(text.Length, capacity - 1);
        text.AsSpan(0, copyLength).CopyTo(new Span<char>(destination, capacity));
        destination[copyLength] = '\0';
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct Luid
{
    public uint LowPart;
    public int HighPart;
}

[StructLayout(LayoutKind.Sequential)]
internal struct LuidAndAttributes
{
    public Luid Luid;
    public uint Attributes;
}

[StructLayout(LayoutKind.Sequential)]
internal struct TokenPrivileges
{
    public uint PrivilegeCount;
    public LuidAndAttributes Privileges;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct StartupInfoW
{
    public uint Cb;
    public char* LpReserved;
    public char* LpDesktop;
    public char* LpTitle;
    public uint DwX;
    public uint DwY;
    public uint DwXSize;
    public uint DwYSize;
    public uint DwXCountChars;
    public uint DwYCountChars;
    public uint DwFillAttribute;
    public uint DwFlags;
    public ushort WShowWindow;
    public ushort CbReserved2;
    public byte* LpReserved2;
    public nint HStdInput;
    public nint HStdOutput;
    public nint HStdError;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ProcessInformation
{
    public nint HProcess;
    public nint HThread;
    public uint DwProcessId;
    public uint DwThreadId;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeMouseInput
{
    public int Dx;
    public int Dy;
    public uint MouseData;
    public uint DwFlags;
    public uint Time;
    public nuint DwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeKeyboardInput
{
    public ushort WVk;
    public ushort WScan;
    public uint DwFlags;
    public uint Time;
    public nuint DwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeHardwareInput
{
    public uint UMsg;
    public ushort WParamL;
    public ushort WParamH;
}

[StructLayout(LayoutKind.Explicit)]
internal struct NativeInputUnion
{
    [FieldOffset(0)]
    public NativeMouseInput Mouse;

    [FieldOffset(0)]
    public NativeKeyboardInput Keyboard;

    [FieldOffset(0)]
    public NativeHardwareInput Hardware;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeInput
{
    public uint Type;
    public NativeInputUnion Union;
}
