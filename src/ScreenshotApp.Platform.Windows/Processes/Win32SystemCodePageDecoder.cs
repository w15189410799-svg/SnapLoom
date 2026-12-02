using System.Runtime.InteropServices;
using System.Text;

namespace ScreenshotApp.Platform.Windows.Processes;

/// <summary>
/// 零第三方 NuGet 依赖的 Windows 输出字节解码器：
/// - Utf8 模式：UTF-8 无 BOM 解码（自动容忍损坏尾字节并剥离意外 UTF-8 BOM）；
/// - SystemDefault 模式：通过原生 Win32 MultiByteToWideChar(CP_ACP) 精确还原当前 Windows 系统代码页（如中文 GBK/936）。
/// </summary>
internal static partial class Win32SystemCodePageDecoder
{
    private const uint CpAcp = 0;

    private static readonly UTF8Encoding Utf8NoBomLenient =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    public static string DecodeUtf8(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            bytes = bytes[3..];
        }

        return bytes.IsEmpty ? string.Empty : Utf8NoBomLenient.GetString(bytes);
    }

    public static unsafe string DecodeSystemDefault(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        fixed (byte* src = bytes)
        {
            int charCount = MultiByteToWideChar(CpAcp, 0, src, bytes.Length, null, 0);
            if (charCount <= 0)
            {
                return DecodeUtf8(bytes);
            }

            char[] buffer = new char[charCount];
            fixed (char* dst = buffer)
            {
                int written = MultiByteToWideChar(CpAcp, 0, src, bytes.Length, dst, charCount);
                return written > 0 ? new string(buffer, 0, written) : string.Empty;
            }
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int MultiByteToWideChar(
        uint codePage,
        uint dwFlags,
        byte* lpMultiByteStr,
        int cbMultiByte,
        char* lpWideCharStr,
        int cchWideChar);
}
