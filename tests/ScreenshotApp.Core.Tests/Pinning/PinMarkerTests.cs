using ScreenshotApp.Core.Pinning;
using Xunit;

namespace ScreenshotApp.Core.Tests.Pinning;

public sealed class PinMarkerTests
{
    [Fact]
    public void Normalize_SanitizesInvalidColorOutOfRangeNumberControlCharsAndSurrogateTruncation()
    {
        PinMarker invalid = new()
        {
            Color = (PinMarkerColor)999,
            Number = 0,
            Bookmark = "  \t\r\n   "
        };

        PinMarker normalizedEmpty = invalid.Normalize();
        Assert.True(normalizedEmpty.IsEmpty);
        Assert.Equal(PinMarker.Empty, normalizedEmpty);

        PinMarker tooHigh = new()
        {
            Color = PinMarkerColor.Blue,
            Number = 100,
            Bookmark = "  接口\r\n报\t错  "
        };
        PinMarker normTooHigh = tooHigh.Normalize();
        Assert.Equal(PinMarkerColor.Blue, normTooHigh.Color);
        Assert.Null(normTooHigh.Number);
        Assert.Equal("接口报错", normTooHigh.Bookmark);

        // 23 个 ASCII 字符 + 1 个占 2 个 UTF-16 code unit 的 emoji（共 25 字符）-> 安全截断至 23，绝不拆出孤立高代理项
        string withBoundaryEmoji = new string('a', PinMarker.MaxBookmarkLength - 1) + "🚀";
        PinMarker normEmoji = new PinMarker { Bookmark = withBoundaryEmoji }.Normalize();
        Assert.Equal(PinMarker.MaxBookmarkLength - 1, normEmoji.Bookmark!.Length);
        Assert.False(char.IsHighSurrogate(normEmoji.Bookmark[^1]));

        string longText = new string('文', 40);
        PinMarker normLong = new PinMarker { Number = 99, Bookmark = longText }.Normalize();
        Assert.Equal(99, normLong.Number);
        Assert.Equal(PinMarker.MaxBookmarkLength, normLong.Bookmark!.Length);
    }

    [Fact]
    public void FormatCompactLabel_FormatsNumberAndBookmarkCombinationsCleanly()
    {
        Assert.Equal(string.Empty, PinMarker.Empty.FormatCompactLabel());
        Assert.Equal(string.Empty, new PinMarker { Color = PinMarkerColor.Green }.FormatCompactLabel());
        Assert.Equal("#3", new PinMarker { Number = 3 }.FormatCompactLabel());
        Assert.Equal("接口报错", new PinMarker { Bookmark = "  接口报错\n" }.FormatCompactLabel());
        Assert.Equal(
            "#1 · 主页面",
            new PinMarker { Color = PinMarkerColor.Amber, Number = 1, Bookmark = " 主页面 " }.FormatCompactLabel());
    }

    [Fact]
    public void AllocateNextNumber_FillsGapsIgnoresInvalidAndCapsAtMaxNumber()
    {
        Assert.Equal(1, PinMarkerHelper.AllocateNextNumber(null));
        Assert.Equal(1, PinMarkerHelper.AllocateNextNumber([]));
        Assert.Equal(1, PinMarkerHelper.AllocateNextNumber([null, PinMarker.Empty, new PinMarker { Number = 0 }, new PinMarker { Number = 100 }]));

        PinMarker?[] withGap =
        [
            new PinMarker { Number = 1 },
            new PinMarker { Number = 3 },
            new PinMarker { Number = 2 },
            new PinMarker { Number = 5 }
        ];
        Assert.Equal(4, PinMarkerHelper.AllocateNextNumber(withGap));

        PinMarker[] allFull = Enumerable.Range(PinMarker.MinNumber, PinMarker.MaxNumber)
            .Select(n => new PinMarker { Number = n })
            .ToArray();
        Assert.Equal(PinMarker.MaxNumber, PinMarkerHelper.AllocateNextNumber(allFull));
    }
}
