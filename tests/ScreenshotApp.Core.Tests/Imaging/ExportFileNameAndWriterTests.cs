using System.IO;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using Xunit;

namespace ScreenshotApp.Core.Tests.Imaging;

public sealed class ExportFileNameAndWriterTests
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 11, 9, 8, 7, TimeSpan.FromHours(8));

    [Fact]
    public void FormatFileName_ExpandsAllPlaceholdersAndPreservesUnknownTokensWithoutDoubleExpansion()
    {
        string result = ExportFileNameTemplate.FormatFileName(
            "{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}_{yyyyMMdd}_{HHmmss}_{window}_{w}x{h}_{unknown}_{YYYY}",
            ExportImageFormat.Webp,
            FixedTime,
            width: 1920,
            height: 1080,
            sourceWindowTitle: "Notes {yyyy} - Editor");

        Assert.Equal(
            "2026-12-11_09-08-07_20261211_090807_Notes {yyyy} - Editor_1920x1080_{unknown}_{YYYY}.webp",
            result);
    }

    [Fact]
    public void FormatFileName_EmptyWindow_CollapsesAdjacentAndTrailingSeparatorsGracefully()
    {
        string trailing = ExportFileNameTemplate.FormatFileName(
            "SnapLoom_{yyyyMMdd}_{window}",
            ExportImageFormat.Png,
            FixedTime,
            800,
            600,
            sourceWindowTitle: "   ");
        Assert.Equal("SnapLoom_20261211.png", trailing);

        string middle = ExportFileNameTemplate.FormatFileName(
            "SnapLoom_{window}_{yyyyMMdd}",
            ExportImageFormat.Jpeg,
            FixedTime,
            800,
            600,
            sourceWindowTitle: null);
        Assert.Equal("SnapLoom_20261211.jpg", middle);

        string leading = ExportFileNameTemplate.FormatFileName(
            "{window}_{yyyyMMdd}",
            ExportImageFormat.Png,
            FixedTime,
            800,
            600,
            sourceWindowTitle: "\u200B\r\n");
        Assert.Equal("20261211.png", leading);
    }

    [Fact]
    public void FormatFileName_SanitizesWindowIllegalCharsTruncates48AndBlocksTraversalAndReservedNames()
    {
        string longWindow = "\u200B  My:<Bad>\"Title\"/With\\Chars|?*   " + new string('X', 80) + "... ";
        string windowSegment = ExportFileNameTemplate.SanitizeWindowSegment(longWindow);
        Assert.True(windowSegment.Length <= ExportFileNameTemplate.MaxWindowSegmentLength);
        Assert.DoesNotContain('/', windowSegment);
        Assert.DoesNotContain('\\', windowSegment);
        Assert.DoesNotContain(':', windowSegment);
        Assert.DoesNotContain('\u200B', windowSegment);
        Assert.False(windowSegment.EndsWith('.'));

        string traversal = ExportFileNameTemplate.FormatFileName(
            @"..\..\Windows\System32/../../evil",
            ExportImageFormat.Png,
            FixedTime,
            100,
            100);
        Assert.Equal("WindowsSystem32evil.png", traversal);
        Assert.DoesNotContain("..", traversal, StringComparison.Ordinal);
        Assert.DoesNotContain('/', traversal);
        Assert.DoesNotContain('\\', traversal);

        string pureTraversal = ExportFileNameTemplate.FormatFileName(
            "../../../",
            ExportImageFormat.Png,
            FixedTime,
            100,
            100);
        Assert.Equal("SnapLoom_20261211_090807.png", pureTraversal);

        foreach (string reserved in new[] { "CON", "prn", "AUX", "nul", "COM1", "com9.txt", "LPT1", "lpt9.backup" })
        {
            string formatted = ExportFileNameTemplate.FormatFileName(
                reserved,
                ExportImageFormat.Jpeg,
                FixedTime,
                100,
                100);
            Assert.Equal("SnapLoom_20261211_090807.jpg", formatted);
        }
    }

    [Fact]
    public void ExportFileWriter_WriteUnique_AppendsIncrementingSuffixesWithoutOverwriting()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SnapLoom_ExportWriter_" + Guid.NewGuid().ToString("N"));
        try
        {
            ExportWriteResult first = ExportFileWriter.WriteUnique(tempDir, "SnapLoom_20261211.png", [1, 2, 3], ExportImageFormat.Png);
            ExportWriteResult second = ExportFileWriter.WriteUnique(tempDir, "SnapLoom_20261211.png", [4, 5, 6, 7], ExportImageFormat.Png);
            ExportWriteResult third = ExportFileWriter.WriteUnique(tempDir, "SnapLoom_20261211.png", [8, 9], ExportImageFormat.Png);

            Assert.Equal("SnapLoom_20261211.png", Path.GetFileName(first.FilePath));
            Assert.Equal("SnapLoom_20261211_1.png", Path.GetFileName(second.FilePath));
            Assert.Equal("SnapLoom_20261211_2.png", Path.GetFileName(third.FilePath));

            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(first.FilePath));
            Assert.Equal(new byte[] { 4, 5, 6, 7 }, File.ReadAllBytes(second.FilePath));
            Assert.Equal(new byte[] { 8, 9 }, File.ReadAllBytes(third.FilePath));

            _ = Assert.Throws<ArgumentException>(() =>
                ExportFileWriter.WriteUnique(tempDir, @"..\escape.png", [1], ExportImageFormat.Png));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
