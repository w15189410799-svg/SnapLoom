using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.Core.Stitching;

/// <summary>
/// 自动排除左右滚动条边距，并通过相邻帧逐行像素差分侦测顶部吸顶 Header 与底部固定 Footer，
/// 定位真正发生纵向位移的核心动态内容带。
/// </summary>
public static class ScrollRegionDetector
{
    private const int MaxHorizontalSamples = 256;
    private const int MinProtectedContentWidth = 16;

    public static (int ContentLeft, int ContentRight) ComputeHorizontalContentBounds(
        int frameWidth,
        ScrollStitchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (frameWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWidth), frameWidth, "Frame width must be positive.");
        }

        if (frameWidth <= MinProtectedContentWidth)
        {
            return (0, frameWidth);
        }

        int rawLeft = (int)Math.Round(frameWidth * options.LeftMarginRatio, MidpointRounding.AwayFromZero);
        int leftMargin = Math.Clamp(rawLeft, options.MinLeftMarginPixels, options.MaxLeftMarginPixels);

        int rawRight = (int)Math.Round(frameWidth * options.RightScrollbarMarginRatio, MidpointRounding.AwayFromZero);
        int rightMargin = Math.Clamp(rawRight, options.MinRightScrollbarMarginPixels, options.MaxRightScrollbarMarginPixels);

        int minContentWidth = Math.Max(MinProtectedContentWidth, frameWidth / 2);
        int maxTotalMargin = Math.Max(0, frameWidth - minContentWidth);
        int totalMargin = leftMargin + rightMargin;
        if (totalMargin > maxTotalMargin && totalMargin > 0)
        {
            double scale = (double)maxTotalMargin / totalMargin;
            leftMargin = (int)Math.Floor(leftMargin * scale);
            rightMargin = (int)Math.Floor(rightMargin * scale);
        }

        int contentLeft = Math.Clamp(leftMargin, 0, frameWidth - 1);
        int contentRight = Math.Clamp(frameWidth - rightMargin, contentLeft + 1, frameWidth);
        return (contentLeft, contentRight);
    }

    public static ScrollRegionDetectionResult Detect(
        CapturedImage previous,
        CapturedImage current,
        ScrollStitchOptions options)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(options);

        if (previous.Width != current.Width || previous.Height != current.Height)
        {
            throw new ArgumentException("Frames must have identical dimensions for region detection.");
        }

        int width = previous.Width;
        int height = previous.Height;
        (int contentLeft, int contentRight) = ComputeHorizontalContentBounds(width, options);
        int contentWidth = contentRight - contentLeft;

        int stepX = Math.Max(1, contentWidth / MaxHorizontalSamples);
        int pixelDiffSumThreshold = options.StaticPixelDiffThreshold * 3;

        ReadOnlySpan<byte> prevPixels = previous.GetPixelBytes();
        ReadOnlySpan<byte> currPixels = current.GetPixelBytes();
        int prevStride = previous.Stride;
        int currStride = current.Stride;

        bool[] isRowStatic = new bool[height];
        bool[] isLocalizedChangeRow = new bool[height];
        int maxCursorSamples = Math.Max(3, (int)Math.Ceiling(3.0 / stepX));
        long totalSampledPixels = 0;
        long totalChangedPixels = 0;
        long totalChannelDiff = 0;

        for (int y = 0; y < height; y++)
        {
            int prevRowBase = y * prevStride;
            int currRowBase = y * currStride;
            int rowSampled = 0;
            int rowChanged = 0;
            long rowDiffSum = 0;

            for (int x = contentLeft; x < contentRight; x += stepX)
            {
                int prevIdx = prevRowBase + (x * 4);
                int currIdx = currRowBase + (x * 4);

                int diffB = Math.Abs(prevPixels[prevIdx] - currPixels[currIdx]);
                int diffG = Math.Abs(prevPixels[prevIdx + 1] - currPixels[currIdx + 1]);
                int diffR = Math.Abs(prevPixels[prevIdx + 2] - currPixels[currIdx + 2]);
                int pixelDiff = diffB + diffG + diffR;

                rowSampled++;
                rowDiffSum += pixelDiff;
                if (pixelDiff > pixelDiffSumThreshold)
                {
                    rowChanged++;
                }
            }

            totalSampledPixels += rowSampled;
            totalChangedPixels += rowChanged;
            totalChannelDiff += rowDiffSum;

            double rowChangedRatio = rowSampled > 0 ? (double)rowChanged / rowSampled : 0.0;
            double rowMeanDiff = rowSampled > 0 ? rowDiffSum / (3.0 * rowSampled) : 0.0;
            bool isStrictStatic = rowChangedRatio <= options.StaticRowMaxChangedPixelRatio
                && rowMeanDiff <= options.StaticRowMaxMeanDiff;
            bool isNarrowCursorNoise = rowChanged <= maxCursorSamples
                && rowChangedRatio <= 0.02
                && rowMeanDiff <= 3.0;

            isRowStatic[y] = isStrictStatic || isNarrowCursorNoise;
            isLocalizedChangeRow[y] = !isRowStatic[y]
                && rowChangedRatio <= 0.12
                && rowMeanDiff <= 25.0;
        }

        double globalChangedRatio = totalSampledPixels > 0
            ? (double)totalChangedPixels / totalSampledPixels
            : 0.0;
        double globalMeanDiff = totalSampledPixels > 0
            ? totalChannelDiff / (3.0 * totalSampledPixels)
            : 0.0;

        int topStatic = ScanTopStaticBand(current, isRowStatic, isLocalizedChangeRow, contentLeft, contentRight, stepX, height);
        int bottomStatic = ScanBottomStaticBand(current, isRowStatic, isLocalizedChangeRow, contentLeft, contentRight, stepX, height, topStatic);

        bool isExactNoChange = topStatic == height
            || (globalChangedRatio <= 0.0005 && globalMeanDiff <= 0.25);

        bool isNearZeroChange = isExactNoChange
            || (globalChangedRatio <= options.NoChangeMaxChangedPixelRatio
                && globalMeanDiff <= options.NoChangeMaxMeanDiff);

        ScrollDynamicRegion region = new(
            FrameWidth: width,
            FrameHeight: height,
            ContentLeft: contentLeft,
            ContentRight: contentRight,
            DynamicTop: topStatic,
            DynamicBottom: height - bottomStatic);

        return new ScrollRegionDetectionResult(
            Region: region,
            IsExactNoChange: isExactNoChange,
            IsNearZeroChange: isNearZeroChange,
            GlobalChangedPixelRatio: globalChangedRatio,
            GlobalMeanDiff: globalMeanDiff);
    }

    private static int ScanTopStaticBand(
        CapturedImage current,
        bool[] isRowStatic,
        bool[] isLocalizedChangeRow,
        int contentLeft,
        int contentRight,
        int stepX,
        int height)
    {
        int topStatic = 0;
        while (topStatic < height && isRowStatic[topStatic])
        {
            topStatic++;
        }

        if (topStatic < 2 || topStatic >= height)
        {
            return topStatic;
        }

        int maxChromeHeight = (int)(height * 0.40);
        int maxBadgeSpan = Math.Min(28, Math.Max(8, height / 10));
        const int minTrailingStatic = 6;

        while (topStatic < maxChromeHeight)
        {
            int gapEnd = topStatic;
            while (gapEnd < height && gapEnd - topStatic < maxBadgeSpan && isLocalizedChangeRow[gapEnd])
            {
                gapEnd++;
            }

            if (gapEnd == topStatic || gapEnd >= height || !isRowStatic[gapEnd])
            {
                break;
            }

            int trailingEnd = gapEnd;
            while (trailingEnd < height && isRowStatic[trailingEnd])
            {
                trailingEnd++;
            }

            if (trailingEnd - gapEnd < minTrailingStatic || trailingEnd > maxChromeHeight)
            {
                break;
            }

            // 仅当静态区本身具有非单色视觉结构（如吸顶导航栏底色/标题/分隔线）时才桥接局部徽标，
            // 避免把纯白稀疏文档中的正文短词误吞进 Header。
            if (!HasNonUniformStaticChrome(current, contentLeft, contentRight, stepX, 0, topStatic, gapEnd, trailingEnd))
            {
                break;
            }

            topStatic = trailingEnd;
        }

        return topStatic;
    }

    private static int ScanBottomStaticBand(
        CapturedImage current,
        bool[] isRowStatic,
        bool[] isLocalizedChangeRow,
        int contentLeft,
        int contentRight,
        int stepX,
        int height,
        int topStatic)
    {
        int bottomStatic = 0;
        while (bottomStatic < height - topStatic && isRowStatic[height - 1 - bottomStatic])
        {
            bottomStatic++;
        }

        if (bottomStatic < 2 || topStatic + bottomStatic >= height)
        {
            return bottomStatic;
        }

        int maxChromeHeight = Math.Min(height - topStatic, (int)(height * 0.40));
        int maxBadgeSpan = Math.Min(28, Math.Max(8, height / 10));
        const int minTrailingStatic = 6;

        while (bottomStatic < maxChromeHeight)
        {
            int gapLen = 0;
            while (bottomStatic + gapLen < height - topStatic
                && gapLen < maxBadgeSpan
                && isLocalizedChangeRow[height - 1 - bottomStatic - gapLen])
            {
                gapLen++;
            }

            int trailingStartIdx = height - 1 - bottomStatic - gapLen;
            if (gapLen == 0 || trailingStartIdx < topStatic || !isRowStatic[trailingStartIdx])
            {
                break;
            }

            int trailingLen = 0;
            while (bottomStatic + gapLen + trailingLen < height - topStatic
                && isRowStatic[height - 1 - bottomStatic - gapLen - trailingLen])
            {
                trailingLen++;
            }

            int candidateBottom = bottomStatic + gapLen + trailingLen;
            if (trailingLen < minTrailingStatic || candidateBottom > maxChromeHeight)
            {
                break;
            }

            int leadStart = height - bottomStatic;
            int trailStart = height - candidateBottom;
            int trailEnd = trailStart + trailingLen;
            if (!HasNonUniformStaticChrome(current, contentLeft, contentRight, stepX, trailStart, trailEnd, leadStart, height))
            {
                break;
            }

            bottomStatic = candidateBottom;
        }

        return bottomStatic;
    }

    private static bool HasNonUniformStaticChrome(
        CapturedImage image,
        int contentLeft,
        int contentRight,
        int stepX,
        int startA,
        int endA,
        int startB,
        int endB)
    {
        ReadOnlySpan<byte> pixels = image.GetPixelBytes();
        int stride = image.Stride;
        byte minB = 255, maxB = 0, minG = 255, maxG = 0, minR = 255, maxR = 0;
        bool sampled = false;

        for (int pass = 0; pass < 2; pass++)
        {
            int startY = pass == 0 ? startA : startB;
            int endY = pass == 0 ? endA : endB;
            for (int y = startY; y < endY; y++)
            {
                int rowBase = y * stride;
                for (int x = contentLeft; x < contentRight; x += stepX)
                {
                    int idx = rowBase + (x * 4);
                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];
                    minB = Math.Min(minB, b);
                    maxB = Math.Max(maxB, b);
                    minG = Math.Min(minG, g);
                    maxG = Math.Max(maxG, g);
                    minR = Math.Min(minR, r);
                    maxR = Math.Max(maxR, r);
                    sampled = true;
                }
            }
        }

        return sampled && ((maxB - minB) > 8 || (maxG - minG) > 8 || (maxR - minR) > 8);
    }
}
