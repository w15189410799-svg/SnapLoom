using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Delivery;

public sealed class AiPathFormatterTests
{
    [Fact]
    public void Format_EmptyList_ReturnsEmptyString()
    {
        Assert.Equal(string.Empty, AiPathFormatter.Format(Array.Empty<string>()));
        Assert.Equal(string.Empty, AiPathFormatter.Format(Array.Empty<StagingQueueItem>()));
    }

    [Fact]
    public void Format_NewLineList_JoinsPathsWithNewLineWithoutUnnecessaryQuotes()
    {
        string[] paths =
        [
            @"C:\Users\Dev User\AppData\Local\ScreenshotApp\cache\queue\shot_001.png",
            @"C:\shots\shot_002.png"
        ];

        string formatted = AiPathFormatter.FormatNewLineList(paths);
        Assert.Equal(
            "C:\\Users\\Dev User\\AppData\\Local\\ScreenshotApp\\cache\\queue\\shot_001.png\nC:\\shots\\shot_002.png",
            formatted);

        string crlf = AiPathFormatter.Format(paths, new AiPathFormatOptions
        {
            Mode = AiPathFormatMode.NewLineList,
            NewLine = "\r\n"
        });
        Assert.Equal(
            "C:\\Users\\Dev User\\AppData\\Local\\ScreenshotApp\\cache\\queue\\shot_001.png\r\nC:\\shots\\shot_002.png",
            crlf);
    }

    [Fact]
    public void Format_AtMention_AutoQuotesPathsContainingWhitespaceOnly()
    {
        string[] paths =
        [
            @"C:\shots\shot_001.png",
            @"C:\Users\Alice Bob\cache\shot_002.png",
            @"D:\work\shot_003.png"
        ];

        string formatted = AiPathFormatter.FormatAtMentions(paths);
        Assert.Equal(
            @"@C:\shots\shot_001.png @""C:\Users\Alice Bob\cache\shot_002.png"" @D:\work\shot_003.png",
            formatted);
    }

    [Fact]
    public void Format_RespectsQuotingModeAndForwardSlashOptions()
    {
        string[] paths = [@"C:\shots\a.png", @"C:\my shots\b.png"];

        string alwaysQuoted = AiPathFormatter.Format(paths, new AiPathFormatOptions
        {
            Mode = AiPathFormatMode.AtMention,
            Quoting = PathQuotingMode.Always,
            UseForwardSlashes = true
        });
        Assert.Equal("@\"C:/shots/a.png\" @\"C:/my shots/b.png\"", alwaysQuoted);

        string neverQuoted = AiPathFormatter.Format(paths, new AiPathFormatOptions
        {
            Mode = AiPathFormatMode.AtMention,
            Quoting = PathQuotingMode.Never,
            AtMentionSeparator = "\n"
        });
        Assert.Equal("@C:\\shots\\a.png\n@C:\\my shots\\b.png", neverQuoted);
    }

    [Fact]
    public void Format_EscapesEmbeddedQuotesInAutoAtMentionAndAlwaysQuotedModes()
    {
        string[] pathsWithQuote = [@"C:\shots\quote""name.png"];

        string atMention = AiPathFormatter.FormatAtMentions(pathsWithQuote);
        Assert.Equal("@\"C:\\shots\\quote\\\"name.png\"", atMention);

        string alwaysQuotedLine = AiPathFormatter.Format(pathsWithQuote, new AiPathFormatOptions
        {
            Mode = AiPathFormatMode.NewLineList,
            Quoting = PathQuotingMode.Always
        });
        Assert.Equal("\"C:\\shots\\quote\\\"name.png\"", alwaysQuotedLine);
    }

    [Fact]
    public void Format_NormalizeToFullPath_ResolvesRelativePaths()
    {
        string relative = Path.Combine("relative_dir", "shot.png");
        string formatted = AiPathFormatter.Format(
            [relative],
            new AiPathFormatOptions { Mode = AiPathFormatMode.NewLineList, NormalizeToFullPath = true });

        Assert.Equal(Path.GetFullPath(relative), formatted);
    }

    [Fact]
    public void Format_StagingQueueItemsOverload_PreservesItemOrder()
    {
        DateTimeOffset now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
        StagingQueueItem[] items =
        [
            new(Guid.NewGuid(), 1, now, new PixelRect(0, 0, 10, 10), 10, 10, @"C:\cache\second.png", 100, 0, 0, ReadOnlyMemory<byte>.Empty),
            new(Guid.NewGuid(), 2, now, new PixelRect(0, 0, 10, 10), 10, 10, @"C:\cache\first.png", 100, 0, 0, ReadOnlyMemory<byte>.Empty)
        ];

        string formatted = AiPathFormatter.Format(items, new AiPathFormatOptions { Mode = AiPathFormatMode.AtMention });
        Assert.Equal(@"@C:\cache\second.png @C:\cache\first.png", formatted);
    }

    [Fact]
    public void Format_RejectsNullOrWhitespaceEntries()
    {
        Assert.Throws<ArgumentNullException>(() => AiPathFormatter.Format((IReadOnlyList<string>)null!));
        Assert.Throws<ArgumentNullException>(() => AiPathFormatter.Format((IReadOnlyList<StagingQueueItem>)null!));
        Assert.Throws<ArgumentException>(() => AiPathFormatter.Format(["C:\\ok.png", "   "]));
        Assert.Throws<ArgumentException>(() => AiPathFormatter.Format(new string[] { null! }));
        Assert.Throws<ArgumentException>(() => AiPathFormatter.Format(new StagingQueueItem[] { null! }));
    }
}
