using System.Runtime.InteropServices;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Ocr;
using Xunit;

namespace ScreenshotApp.Platform.Windows.Tests.Ocr;

public sealed class WinRtOcrServiceTests
{
    [Fact]
    public void ConstructionAndGetAvailability_RemainLazyWithoutInitializingEngine()
    {
        WinRtOcrService service = new();

        Assert.False(service.IsEngineInitialized);
        OcrAvailability availability = service.GetAvailability();
        Assert.False(service.IsEngineInitialized);

        if (availability.IsAvailable)
        {
            Assert.False(string.IsNullOrWhiteSpace(availability.PreferredLanguageTag));
        }
    }

    [Fact]
    public async Task RecognizeAsync_PreCancelledToken_ThrowsOperationCanceledWithoutLeakingDibs()
    {
        int liveBefore = GdiResourceTracker.LiveDIBs;
        WinRtOcrService service = new();
        OcrImageInput input = CreateSolidWhiteImage(64, 32);

        using CancellationTokenSource cts = new();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RecognizeAsync(input, cts.Token));

        Assert.Equal(liveBefore, GdiResourceTracker.LiveDIBs);
    }

    [Fact]
    public async Task RecognizeAsync_SyntheticTextImage_RecognizesWordsAndCoordinatesOrDegradesGracefully()
    {
        int liveBefore = GdiResourceTracker.LiveDIBs;
        WinRtOcrService service = new();
        OcrAvailability availability = service.GetAvailability();

        OcrImageInput textImage = RenderSyntheticTextBgra(560, 140, "WINRT OCR 2026");
        OcrRecognitionResult result = await service.RecognizeAsync(textImage);

        Assert.Equal(liveBefore, GdiResourceTracker.LiveDIBs);

        if (!availability.IsAvailable)
        {
            Assert.Equal(OcrStatus.NoLanguageInstalled, result.Status);
            Assert.Empty(result.Lines);
            return;
        }

        Assert.True(service.IsEngineInitialized);
        Assert.Equal(OcrStatus.Success, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.LanguageTag));
        Assert.NotEmpty(result.Lines);

        string combinedText = string.Join(' ', result.Lines.Select(static line => line.Text));
        Assert.Contains("OCR", combinedText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2026", combinedText, StringComparison.OrdinalIgnoreCase);

        foreach (OcrLine line in result.Lines)
        {
            Assert.False(line.Bounds.IsEmpty);
            Assert.True(line.Bounds.Left >= 0 && line.Bounds.Top >= 0);
            Assert.True(line.Bounds.Right <= textImage.Width && line.Bounds.Bottom <= textImage.Height);

            foreach (OcrWord word in line.Words)
            {
                Assert.False(word.Bounds.IsEmpty);
                Assert.True(word.Bounds.Left >= 0 && word.Bounds.Top >= 0);
                Assert.True(word.Bounds.Right <= textImage.Width && word.Bounds.Bottom <= textImage.Height);
            }
        }

        OcrRecognitionResult blankResult = await service.RecognizeAsync(CreateSolidWhiteImage(120, 60));
        Assert.Equal(OcrStatus.NoTextFound, blankResult.Status);
        Assert.Equal(liveBefore, GdiResourceTracker.LiveDIBs);
    }

    [Fact]
    public async Task RecognizeAsync_DarkTerminalSyntheticImage_RecognizesSecretAndEmailWithAccurateCoordinates()
    {
        int liveBefore = GdiResourceTracker.LiveDIBs;
        WinRtOcrService service = new();
        OcrAvailability availability = service.GetAvailability();

        // 模拟 VS Code / 终端暗色主题（#1E1E1E 深底 + #D4D4D4 常规字重等宽浅字，含合成密钥与邮箱）
        string syntheticAwsSecretLine = "SECRET=" + "AKIA" + "IOSFODNN7EXAMPLE";
        OcrImageInput darkTerminalImage = RenderSyntheticLinesBgra(
            width: 900,
            height: 180,
            lines: [syntheticAwsSecretLine, "EMAIL=user@test.com"],
            bgB: 0x1E,
            bgG: 0x1E,
            bgR: 0x1E,
            textColorRef: 0x00D4D4D4,
            fontHeight: -36,
            fontWeight: 400,
            startX: 32,
            startY: 28,
            lineStepY: 72);

        OcrRecognitionResult result = await service.RecognizeAsync(darkTerminalImage);
        Assert.Equal(liveBefore, GdiResourceTracker.LiveDIBs);

        if (!availability.IsAvailable)
        {
            Assert.Equal(OcrStatus.NoLanguageInstalled, result.Status);
            Assert.Empty(result.Lines);
            return;
        }

        Assert.Equal(OcrStatus.Success, result.Status);
        Assert.True(result.Lines.Count >= 2, $"Expected at least 2 OCR lines on dark terminal image, got {result.Lines.Count}.");

        // WinRT 中文/英文 OCR 可能在符号处切分 OcrWord 并在 OcrLine.Text 注入空格，比对紧凑文本
        string compactText = string.Concat(result.Lines.Select(static line => line.Text.Replace(" ", string.Empty, StringComparison.Ordinal)));
        Assert.Contains(syntheticAwsSecretLine, compactText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EMAIL=user@", compactText, StringComparison.OrdinalIgnoreCase);

        foreach (OcrLine line in result.Lines)
        {
            Assert.False(line.Bounds.IsEmpty);
            Assert.True(line.Bounds.Left >= 0 && line.Bounds.Top >= 0);
            Assert.True(line.Bounds.Right <= darkTerminalImage.Width && line.Bounds.Bottom <= darkTerminalImage.Height);

            foreach (OcrWord word in line.Words)
            {
                Assert.False(word.Bounds.IsEmpty);
                Assert.True(word.Bounds.Left >= 0 && word.Bounds.Top >= 0);
                Assert.True(word.Bounds.Right <= darkTerminalImage.Width && word.Bounds.Bottom <= darkTerminalImage.Height);
            }
        }

        OcrLine? keyLine = result.Lines.FirstOrDefault(
            static l => l.Text.Replace(" ", string.Empty, StringComparison.Ordinal).Contains("AKIA", StringComparison.OrdinalIgnoreCase));
        OcrLine? emailLine = result.Lines.FirstOrDefault(
            static l => l.Text.Replace(" ", string.Empty, StringComparison.Ordinal).Contains("user@", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(keyLine);
        Assert.NotNull(emailLine);
        Assert.True(keyLine.Bounds.Top < emailLine.Bounds.Top, "Expected key line to be positioned above email line.");
        Assert.InRange(keyLine.Bounds.Top, 10, 68);
        Assert.InRange(emailLine.Bounds.Top, 80, 145);
    }

    private static OcrImageInput CreateSolidWhiteImage(int width, int height)
    {
        byte[] bgra = new byte[width * height * 4];
        Array.Fill(bgra, (byte)255);
        return new OcrImageInput(width, height, width * 4, bgra);
    }

    private static OcrImageInput RenderSyntheticTextBgra(int width, int height, string text)
    {
        return RenderSyntheticLinesBgra(
            width,
            height,
            [text],
            bgB: 255,
            bgG: 255,
            bgR: 255,
            textColorRef: 0x00000000,
            fontHeight: -44,
            fontWeight: 700,
            startX: 40,
            startY: 44,
            lineStepY: 56);
    }

    private static OcrImageInput RenderSyntheticLinesBgra(
        int width,
        int height,
        string[] lines,
        byte bgB,
        byte bgG,
        byte bgR,
        uint textColorRef,
        int fontHeight,
        int fontWeight,
        int startX,
        int startY,
        int lineStepY)
    {
        IntPtr hdc = CreateCompatibleDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to create compatible GDI DC for OCR test.");
        }

        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        IntPtr hFont = IntPtr.Zero;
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
                background[i] = bgB;
                background[i + 1] = bgG;
                background[i + 2] = bgR;
                background[i + 3] = 255;
            }

            Marshal.Copy(background, 0, bitsPtr, byteCount);

            hFont = CreateFontW(fontHeight, 0, 0, 0, fontWeight, 0, 0, 0, 0, 0, 0, 4, 0, "Consolas");
            if (hFont != IntPtr.Zero)
            {
                oldFont = SelectObject(hdc, hFont);
            }

            _ = SetBkMode(hdc, 1);
            _ = SetTextColor(hdc, textColorRef);
            for (int i = 0; i < lines.Length; i++)
            {
                string lineText = lines[i];
                _ = TextOutW(hdc, startX, startY + (i * lineStepY), lineText, lineText.Length);
            }

            _ = GdiFlush();

            byte[] pixels = new byte[byteCount];
            Marshal.Copy(bitsPtr, pixels, 0, byteCount);
            return new OcrImageInput(width, height, width * 4, pixels);
        }
        finally
        {
            if (oldFont != IntPtr.Zero)
            {
                _ = SelectObject(hdc, oldFont);
            }

            if (hFont != IntPtr.Zero)
            {
                _ = DeleteObject(hFont);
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

    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();
}
