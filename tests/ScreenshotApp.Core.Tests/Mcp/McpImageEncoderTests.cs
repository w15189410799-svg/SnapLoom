using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Mcp;

public sealed class McpImageEncoderTests
{
    [Fact]
    public void Encode_LargeSolidImage_DownscalesToMaxEdgeAndKeepsPngUnder300Kb()
    {
        CapturedImage source = CreateSolidImage(3200, 1800, 32, 64, 128);

        McpEncodedImage encoded = McpImageEncoder.Encode(source, maxEdge: 1568);

        Assert.Equal(1568, encoded.Width);
        Assert.Equal(882, encoded.Height);
        Assert.Equal(3200, encoded.OriginalWidth);
        Assert.Equal(1800, encoded.OriginalHeight);
        Assert.Equal(McpImageEncoder.MimePng, encoded.MimeType);
        Assert.True(encoded.Bytes.Length <= McpImageEncoder.PngPreferredMaxBytes);
        Assert.True(McpImageEncoder.HasPngSignature(encoded.Bytes));
        Assert.False(McpImageEncoder.HasJpegSignature(encoded.Bytes));
    }

    [Fact]
    public void Encode_ClampsMaxEdgeToAllowedRange()
    {
        CapturedImage source = CreateSolidImage(2000, 1000, 10, 20, 30);

        McpEncodedImage small = McpImageEncoder.Encode(source, maxEdge: 64);
        Assert.Equal(McpImageEncoder.MinMaxEdge, small.Width);
        Assert.Equal(128, small.Height);

        McpEncodedImage capped = McpImageEncoder.Encode(source, maxEdge: 4096);
        Assert.Equal(McpImageEncoder.MaxMaxEdge, capped.Width);
        Assert.Equal(784, capped.Height);
    }

    [Fact]
    public void Encode_HighEntropyImageExceeding300KbPng_DegradesToJpegUnder512KbWithMatchingSignature()
    {
        CapturedImage noisy = CreateHighEntropyImage(1600, 1200);

        McpEncodedImage encoded = McpImageEncoder.Encode(noisy, maxEdge: 1568);

        Assert.True(encoded.Width <= McpImageEncoder.MaxMaxEdge);
        Assert.True(encoded.Height <= McpImageEncoder.MaxMaxEdge);
        Assert.Equal(McpImageEncoder.MimeJpeg, encoded.MimeType);
        Assert.True(encoded.Bytes.Length <= McpImageEncoder.HardMaxBytes);
        Assert.True(McpImageEncoder.HasJpegSignature(encoded.Bytes));
        Assert.False(McpImageEncoder.HasPngSignature(encoded.Bytes));

        CapturedImage? roundTripped = ImageCodec.DecodeImage(encoded.Bytes);
        Assert.NotNull(roundTripped);
        Assert.Equal(encoded.Width, roundTripped!.Width);
        Assert.Equal(encoded.Height, roundTripped.Height);
    }

    [Fact]
    public void EncodeFromEncodedBytes_SmallPngUnder300Kb_PreservesPngAndSignature()
    {
        CapturedImage source = CreateSolidImage(400, 300, 200, 180, 90);
        byte[] rawPng = ImageCodec.EncodePng(source);

        McpEncodedImage encoded = McpImageEncoder.EncodeFromEncodedBytes(rawPng, maxEdge: 1568);

        Assert.Equal(McpImageEncoder.MimePng, encoded.MimeType);
        Assert.Equal(400, encoded.Width);
        Assert.Equal(300, encoded.Height);
        Assert.True(McpImageEncoder.HasPngSignature(encoded.Bytes));
    }

    private static CapturedImage CreateSolidImage(int width, int height, byte r, byte g, byte b)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }

    private static CapturedImage CreateHighEntropyImage(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        uint state = 0x13579BDFu;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            pixels[i] = (byte)(state & 0xFF);
            pixels[i + 1] = (byte)((state >> 8) & 0xFF);
            pixels[i + 2] = (byte)((state >> 16) & 0xFF);
            pixels[i + 3] = 255;
        }

        return new CapturedImage(new PixelRect(0, 0, width, height), width, height, stride, pixels);
    }
}
