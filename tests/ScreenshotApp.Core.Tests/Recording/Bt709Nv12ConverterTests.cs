using ScreenshotApp.Core.Recording;
using Xunit;

namespace ScreenshotApp.Core.Tests.Recording;

public sealed class Bt709Nv12ConverterTests
{
    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    [InlineData(1, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 3)]
    [InlineData(-4, 4)]
    public void GetRequiredNv12ByteLength_InvalidOrOddDimensions_ThrowsArgumentException(int width, int height)
    {
        Assert.Throws<ArgumentException>(() => Bt709Nv12Converter.GetRequiredNv12ByteLength(width, height));
    }

    [Fact]
    public void ConvertBgraToNv12_InvalidStrideOrUndersizedBuffers_ThrowsArgumentException()
    {
        byte[] validBgra = new byte[4 * 4 * 4];
        byte[] validNv12 = new byte[Bt709Nv12Converter.GetRequiredNv12ByteLength(4, 4)];

        Assert.Throws<ArgumentException>(() => Bt709Nv12Converter.ConvertBgraToNv12(validBgra, 3, 4, 16, validNv12));
        Assert.Throws<ArgumentException>(() => Bt709Nv12Converter.ConvertBgraToNv12(validBgra, 4, 4, 12, validNv12));
        Assert.Throws<ArgumentException>(() => Bt709Nv12Converter.ConvertBgraToNv12(validBgra.AsSpan(0, 32), 4, 4, 16, validNv12));
        Assert.Throws<ArgumentException>(() => Bt709Nv12Converter.ConvertBgraToNv12(validBgra, 4, 4, 16, validNv12.AsSpan(0, validNv12.Length - 1)));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(255, 255, 255, 0)]
    [InlineData(30, 30, 30, 2)]
    [InlineData(255, 0, 0, 2)]
    [InlineData(0, 255, 0, 2)]
    [InlineData(0, 0, 255, 2)]
    public void ConvertBgraToNv12_ReferenceColorBars_MatchesBt709LimitedWithinTolerance(
        byte expectedR, byte expectedG, byte expectedB, int maxAllowedChannelError)
    {
        const int width = 8;
        const int height = 4;
        const int stride = (width * 4) + 12; // 含行尾对齐 padding
        byte[] bgra = new byte[height * stride];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = (y * stride) + (x * 4);
                bgra[offset] = expectedB;
                bgra[offset + 1] = expectedG;
                bgra[offset + 2] = expectedR;
                bgra[offset + 3] = 255;
            }
        }

        byte[] nv12 = new byte[Bt709Nv12Converter.GetRequiredNv12ByteLength(width, height)];
        Bt709Nv12Converter.ConvertBgraToNv12(bgra, width, height, stride, nv12);

        int yPlaneSize = width * height;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte yVal = nv12[(y * width) + x];
                int uvIndex = yPlaneSize + ((y >> 1) * width) + (x & ~1);
                byte uVal = nv12[uvIndex];
                byte vVal = nv12[uvIndex + 1];

                Assert.InRange(yVal, Bt709Nv12Converter.MinY, Bt709Nv12Converter.MaxY);
                Assert.InRange(uVal, Bt709Nv12Converter.MinUv, Bt709Nv12Converter.MaxUv);
                Assert.InRange(vVal, Bt709Nv12Converter.MinUv, Bt709Nv12Converter.MaxUv);

                (byte decodedR, byte decodedG, byte decodedB) = DecodeBt709LimitedToRgb(yVal, uVal, vVal);
                int maxErr = Math.Max(
                    Math.Abs(decodedR - expectedR),
                    Math.Max(Math.Abs(decodedG - expectedG), Math.Abs(decodedB - expectedB)));

                Assert.True(
                    maxErr <= maxAllowedChannelError,
                    $"RGB({expectedR},{expectedG},{expectedB}) -> NV12({yVal},{uVal},{vVal}) -> RGB({decodedR},{decodedG},{decodedB}), maxErr={maxErr} > {maxAllowedChannelError}");
            }
        }

        if (expectedR == expectedG && expectedG == expectedB)
        {
            // 所有纯灰阶色度严格为中性 128，绝不出现 BT.601 偏色
            Assert.Equal(128, nv12[yPlaneSize]);
            Assert.Equal(128, nv12[yPlaneSize + 1]);
        }
    }

    [Fact]
    public void ConvertBgraToNv12_TwoByTwoChromaSubsampling_AveragesFourPixels()
    {
        const int width = 2;
        const int height = 2;
        const int stride = width * 4;
        byte[] bgra =
        [
            0, 0, 200, 255,   0, 0, 40, 255,
            0, 0, 40, 255,    0, 0, 200, 255
        ];

        byte[] nv12 = new byte[Bt709Nv12Converter.GetRequiredNv12ByteLength(width, height)];
        Bt709Nv12Converter.ConvertBgraToNv12(bgra, width, height, stride, nv12);

        // 4 像素 R 均值 = (200 + 40 + 40 + 200 + 2) >> 2 = 120, G = 0, B = 0
        int expectedU = (((-6596 * 120) + 32768) >> 16) + 128;
        int expectedV = (((28785 * 120) + 32768) >> 16) + 128;

        Assert.Equal((byte)expectedU, nv12[4]);
        Assert.Equal((byte)expectedV, nv12[5]);
        Assert.True(nv12[0] > nv12[1]);
        Assert.Equal(nv12[0], nv12[3]);
        Assert.Equal(nv12[1], nv12[2]);
    }

    private static (byte R, byte G, byte B) DecodeBt709LimitedToRgb(byte y, byte u, byte v)
    {
        double yf = (y - 16.0) / 219.0;
        double cb = (u - 128.0) / 224.0;
        double cr = (v - 128.0) / 224.0;

        double r = yf + (1.5748 * cr);
        double g = yf - (0.1873242729 * cb) - (0.4681242729 * cr);
        double b = yf + (1.8556 * cb);

        return (
            (byte)Math.Clamp((int)Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round(b * 255.0), 0, 255));
    }
}
