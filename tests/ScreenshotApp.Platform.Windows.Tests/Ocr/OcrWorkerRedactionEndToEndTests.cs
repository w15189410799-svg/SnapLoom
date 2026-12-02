using System.Runtime.InteropServices;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;
using Xunit.Abstractions;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

public sealed class OcrWorkerRedactionEndToEndTests(ITestOutputHelper output)
{
    [Fact]
    public async Task OptionalRealOcrPack_DarkObsidianUnderlinedEmailAndNoColonPassword_DetectsBothAndPreservesLabels()
    {
        string? configuredDir = Environment.GetEnvironmentVariable("SCREENSHOTAPP_OCR_PACK_DIR");
        OcrPackLocator locator = new(configuredDir);
        List<OcrDiscoveredPack> readyPacks = [.. locator.DiscoverAllPacks().Where(static p => p.Status.IsReady)];
        if (readyPacks.Count == 0)
        {
            // 无离线 OCR 模型包环境安全跳过，不阻断离线 check.ps1。
            return;
        }

        int liveBefore = GdiResourceTracker.LiveDIBs;
        (OcrImageInput image, int mailLabelRightX, int passwordLabelRightX) = RenderDarkObsidianCredentialsBgra();
        PixelRect selection = new(200, 120, image.Width, image.Height);
        SensitiveRedactionOptions zeroPad = new()
        {
            HorizontalPaddingPixels = 0,
            VerticalPaddingPixels = 0,
            MergeGapPixels = 4
        };

        foreach (OcrDiscoveredPack pack in readyPacks)
        {
            using OutOfProcessOcrService service = new(new OutOfProcessOcrOptions
            {
                PackLocator = locator,
                ActivePackId = pack.Descriptor.PackId,
                WorkerIdleTimeout = TimeSpan.FromSeconds(10)
            });

            OcrRecognitionResult ocr = await service.RecognizeAsync(image);
            output.WriteLine($"Pack={pack.Descriptor.PackId} Status={ocr.Status} Lines={ocr.Lines.Count}");
            foreach (OcrLine line in ocr.Lines)
            {
                string wordsPreview = string.Join("|", line.Words.Select(static w => $"{w.Text}@[{w.Bounds.Left},{w.Bounds.Right}]"));
                output.WriteLine($"  Line='{line.Text}' Bounds={line.Bounds} Words={wordsPreview}");
            }

            Assert.Equal(OcrStatus.Success, ocr.Status);

            SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, selection, zeroPad);
            output.WriteLine($"  Redaction Total={plan.TotalMatches} Email={plan.GetCategoryCount(SensitiveDataCategory.Email)} Secret={plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken)}");

            Assert.True(plan.HasSensitiveData, $"Pack '{pack.Descriptor.PackId}' should detect email and password.");
            Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.Email));
            Assert.Equal(1, plan.GetCategoryCount(SensitiveDataCategory.ApiKeyOrToken));
            Assert.Equal(2, plan.LabeledRegions.Count);

            SensitiveRedactionRegion emailRegion = Assert.Single(plan.LabeledRegions, static r => r.PrimaryCategory == SensitiveDataCategory.Email);
            SensitiveRedactionRegion secretRegion = Assert.Single(plan.LabeledRegions, static r => r.PrimaryCategory == SensitiveDataCategory.ApiKeyOrToken);

            // 真正保键打值：打码框必须位于左侧 `邮件` / `密码` 标签右侧，不遮挡中文标签。
            Assert.True(
                emailRegion.Bounds.Left >= selection.Left + mailLabelRightX - 4,
                $"Email mask {emailRegion.Bounds} overlapped '邮件' label (right={selection.Left + mailLabelRightX}).");
            Assert.True(
                secretRegion.Bounds.Left >= selection.Left + passwordLabelRightX - 4,
                $"Password mask {secretRegion.Bounds} overlapped '密码' label (right={selection.Left + passwordLabelRightX}).");
        }

        Assert.Equal(liveBefore, GdiResourceTracker.LiveDIBs);
    }

    private static (OcrImageInput Image, int MailLabelRightX, int PasswordLabelRightX) RenderDarkObsidianCredentialsBgra()
    {
        const int width = 458;
        const int height = 128;
        const int startX = 20;

        IntPtr hdc = CreateCompatibleDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to create compatible GDI DC.");
        }

        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        IntPtr regularFont = IntPtr.Zero;
        IntPtr underlineFont = IntPtr.Zero;
        IntPtr oldFont = IntPtr.Zero;

        try
        {
            BitmapInfoHeader bmi = new()
            {
                biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            hBitmap = CreateDIBSection(hdc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero)
            {
                throw new InvalidOperationException("Failed to allocate test DIBSection.");
            }

            oldBitmap = SelectObject(hdc, hBitmap);
            int byteCount = width * height * 4;
            byte[] background = new byte[byteCount];
            for (int i = 0; i < byteCount; i += 4)
            {
                // #1E1E1E 暗色 Obsidian 背景
                background[i] = 0x1E;
                background[i + 1] = 0x1E;
                background[i + 2] = 0x1E;
                background[i + 3] = 0xFF;
            }

            Marshal.Copy(background, 0, bitsPtr, byteCount);

            regularFont = CreateFontW(-22, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Microsoft YaHei UI");
            underlineFont = CreateFontW(-22, 0, 0, 0, 400, 0, 1, 0, 1, 0, 0, 4, 0, "Microsoft YaHei UI");
            oldFont = SelectObject(hdc, regularFont);

            _ = SetBkMode(hdc, 1);

            // 第 1 行：Google（浅灰白 #DCDCDC）
            _ = SetTextColor(hdc, 0x00DCDCDC);
            const string line1 = "Google";
            _ = TextOutW(hdc, startX, 14, line1, line1.Length);

            // 第 2 行：邮件 + 紫蓝色 #8B7CF6 带下划线超链接邮箱
            const string mailLabel = "邮件";
            _ = TextOutW(hdc, startX, 50, mailLabel, mailLabel.Length);
            _ = GetTextExtentPoint32W(hdc, mailLabel, mailLabel.Length, out NativeSize mailLabelSize);
            int mailLabelRightX = startX + mailLabelSize.cx;

            const string mailPrefix = "邮件 ";
            _ = GetTextExtentPoint32W(hdc, mailPrefix, mailPrefix.Length, out NativeSize mailPrefixSize);
            _ = SelectObject(hdc, underlineFont);
            _ = SetTextColor(hdc, 0x00F67C8B); // COLORREF 0x00BBGGRR = #8B7CF6
            const string emailValue = "user123@gmail.com";
            _ = TextOutW(hdc, startX + mailPrefixSize.cx, 50, emailValue, emailValue.Length);

            // 第 3 行：密码 a1b2c3d45（9 位小写字母数字混合无冒号）
            _ = SelectObject(hdc, regularFont);
            _ = SetTextColor(hdc, 0x00DCDCDC);
            const string pwdLabel = "密码";
            _ = GetTextExtentPoint32W(hdc, pwdLabel, pwdLabel.Length, out NativeSize pwdLabelSize);
            int passwordLabelRightX = startX + pwdLabelSize.cx;
            const string line3 = "密码 a1b2c3d45";
            _ = TextOutW(hdc, startX, 88, line3, line3.Length);

            _ = GdiFlush();

            byte[] pixels = new byte[byteCount];
            Marshal.Copy(bitsPtr, pixels, 0, byteCount);
            return (new OcrImageInput(width, height, width * 4, pixels), mailLabelRightX, passwordLabelRightX);
        }
        finally
        {
            if (oldFont != IntPtr.Zero)
            {
                _ = SelectObject(hdc, oldFont);
            }

            if (regularFont != IntPtr.Zero)
            {
                _ = DeleteObject(regularFont);
            }

            if (underlineFont != IntPtr.Zero)
            {
                _ = DeleteObject(underlineFont);
            }

            if (oldBitmap != IntPtr.Zero)
            {
                _ = SelectObject(hdc, oldBitmap);
            }

            if (hBitmap != IntPtr.Zero)
            {
                _ = DeleteObject(hBitmap);
            }

            _ = DeleteDC(hdc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BitmapInfoHeader pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFontW(
        int cHeight,
        int cWidth,
        int cEscapement,
        int cOrientation,
        int cWeight,
        uint bItalic,
        uint bUnderline,
        uint bStrikeOut,
        uint iCharSet,
        uint iOutPrecision,
        uint iClipPrecision,
        uint iQuality,
        uint iPitchAndFamily,
        string pszFaceName);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool TextOutW(IntPtr hdc, int x, int y, string lpString, int c);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetTextExtentPoint32W(IntPtr hdc, string lpString, int c, out NativeSize lpSize);

    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();
}
