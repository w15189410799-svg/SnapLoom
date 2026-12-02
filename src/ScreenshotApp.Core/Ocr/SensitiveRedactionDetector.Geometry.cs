using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Ocr;

/// <summary>
/// 敏感信息检测的几何坐标映射与矩形合并扩展：
/// - 跨多 OcrWord 命中时取并集；
/// - 单 OcrWord 局部子串命中时按字符视觉宽度比例横向裁框（保键打值）；
/// - 平移至虚拟桌面物理选区（完整支持负坐标副屏）、加克制安全边距并严格钳位；
/// - 同行重叠或紧邻矩形自动合并。
/// </summary>
public static partial class SensitiveRedactionDetector
{
    internal static PixelRect MapSpanToImageRect(ReconstructedLine line, int spanStart, int spanEnd)
    {
        if (spanEnd <= spanStart || line.Segments.Count == 0)
        {
            return PixelRect.Empty;
        }

        bool hasRect = false;
        int minLeft = 0;
        int minTop = 0;
        int maxRight = 0;
        int maxBottom = 0;

        for (int i = 0; i < line.Segments.Count; i++)
        {
            WordSegment segment = line.Segments[i];
            if (segment.EndIndex <= spanStart)
            {
                continue;
            }

            if (segment.StartIndex >= spanEnd)
            {
                break;
            }

            int localStart = Math.Max(0, spanStart - segment.StartIndex);
            int localEnd = Math.Min(segment.Text.Length, spanEnd - segment.StartIndex);
            if (localEnd <= localStart)
            {
                continue;
            }

            PixelRect contributed = localStart == 0 && localEnd == segment.Text.Length
                ? segment.Word.Bounds
                : SliceWordBoundsHorizontally(segment.Word.Bounds, segment.Text, localStart, localEnd);

            if (contributed.IsEmpty)
            {
                continue;
            }

            if (!hasRect)
            {
                minLeft = contributed.Left;
                minTop = contributed.Top;
                maxRight = contributed.Right;
                maxBottom = contributed.Bottom;
                hasRect = true;
            }
            else
            {
                minLeft = Math.Min(minLeft, contributed.Left);
                minTop = Math.Min(minTop, contributed.Top);
                maxRight = Math.Max(maxRight, contributed.Right);
                maxBottom = Math.Max(maxBottom, contributed.Bottom);
            }
        }

        return hasRect && maxRight > minLeft && maxBottom > minTop
            ? new PixelRect(minLeft, minTop, maxRight - minLeft, maxBottom - minTop)
            : PixelRect.Empty;
    }

    internal static PixelRect SliceWordBoundsHorizontally(
        PixelRect wordBounds,
        string wordText,
        int localStart,
        int localEnd)
    {
        if (wordBounds.IsEmpty || string.IsNullOrEmpty(wordText) || localEnd <= localStart)
        {
            return PixelRect.Empty;
        }

        int clampedStart = Math.Clamp(localStart, 0, wordText.Length);
        int clampedEnd = Math.Clamp(localEnd, clampedStart, wordText.Length);
        if (clampedEnd <= clampedStart)
        {
            return PixelRect.Empty;
        }

        int totalWeight = 0;
        int startWeight = 0;
        int endWeight = 0;

        for (int i = 0; i < wordText.Length; i++)
        {
            int weight = GetVisualCharWeight(wordText[i]);
            if (i < clampedStart)
            {
                startWeight += weight;
            }

            if (i < clampedEnd)
            {
                endWeight += weight;
            }

            totalWeight += weight;
        }

        if (totalWeight <= 0)
        {
            return PixelRect.Empty;
        }

        double startRatio = (double)startWeight / totalWeight;
        double endRatio = (double)endWeight / totalWeight;

        int sliceLeft = wordBounds.Left + (int)Math.Floor(wordBounds.Width * startRatio);
        int sliceRight = wordBounds.Left + (int)Math.Ceiling(wordBounds.Width * endRatio);

        sliceLeft = Math.Clamp(sliceLeft, wordBounds.Left, wordBounds.Right - 1);
        sliceRight = Math.Clamp(sliceRight, sliceLeft + 1, wordBounds.Right);

        return new PixelRect(sliceLeft, wordBounds.Top, sliceRight - sliceLeft, wordBounds.Height);
    }

    internal static PixelRect TranslatePadAndClamp(
        PixelRect imageRelativeRect,
        PixelRect selectionBounds,
        int padX,
        int padY)
    {
        return TranslatePadAndClamp(imageRelativeRect, selectionBounds, padX, padX, padY);
    }

    internal static PixelRect TranslatePadAndClamp(
        PixelRect imageRelativeRect,
        PixelRect selectionBounds,
        int padLeft,
        int padRight,
        int padY)
    {
        if (imageRelativeRect.IsEmpty || selectionBounds.IsEmpty)
        {
            return PixelRect.Empty;
        }

        long left = (long)selectionBounds.Left + imageRelativeRect.Left - Math.Max(0, padLeft);
        long top = (long)selectionBounds.Top + imageRelativeRect.Top - Math.Max(0, padY);
        long right = (long)selectionBounds.Left + imageRelativeRect.Right + Math.Max(0, padRight);
        long bottom = (long)selectionBounds.Top + imageRelativeRect.Bottom + Math.Max(0, padY);

        long clampedLeft = Math.Clamp(left, selectionBounds.Left, selectionBounds.Right);
        long clampedTop = Math.Clamp(top, selectionBounds.Top, selectionBounds.Bottom);
        long clampedRight = Math.Clamp(right, selectionBounds.Left, selectionBounds.Right);
        long clampedBottom = Math.Clamp(bottom, selectionBounds.Top, selectionBounds.Bottom);

        if (clampedRight <= clampedLeft || clampedBottom <= clampedTop)
        {
            return PixelRect.Empty;
        }

        return new PixelRect(
            (int)clampedLeft,
            (int)clampedTop,
            (int)(clampedRight - clampedLeft),
            (int)(clampedBottom - clampedTop));
    }

    internal static void ComputeSafeHorizontalPaddings(
        ReconstructedLine line,
        IReadOnlyList<SensitiveSpanMatch> lineSpans,
        SensitiveSpanMatch currentSpan,
        PixelRect relativeRect,
        int requestedPadX,
        out int padLeft,
        out int padRight)
    {
        padLeft = Math.Max(0, requestedPadX);
        padRight = padLeft;
        if (padLeft == 0 || relativeRect.IsEmpty || string.IsNullOrEmpty(line.RawText))
        {
            return;
        }

        int prevIdx = currentSpan.StartIndex - 1;
        while (prevIdx >= 0 && char.IsWhiteSpace(line.RawText[prevIdx]))
        {
            prevIdx--;
        }

        if (prevIdx >= 0 && !IsCharCoveredByAnySpan(lineSpans, prevIdx))
        {
            PixelRect prevCharRect = MapSpanToImageRect(line, prevIdx, prevIdx + 1);
            if (!prevCharRect.IsEmpty && HasVerticalOverlapForPaddingGuard(prevCharRect, relativeRect))
            {
                int maxAllowedLeft = Math.Max(0, relativeRect.Left - (prevCharRect.Right + 1));
                padLeft = Math.Min(padLeft, maxAllowedLeft);
            }
        }

        int nextIdx = currentSpan.EndIndex;
        while (nextIdx < line.RawText.Length && char.IsWhiteSpace(line.RawText[nextIdx]))
        {
            nextIdx++;
        }

        if (nextIdx < line.RawText.Length &&
            !IsCharCoveredByAnySpan(lineSpans, nextIdx) &&
            !char.IsPunctuation(line.RawText[nextIdx]))
        {
            PixelRect nextCharRect = MapSpanToImageRect(line, nextIdx, nextIdx + 1);
            if (!nextCharRect.IsEmpty && HasVerticalOverlapForPaddingGuard(nextCharRect, relativeRect))
            {
                int maxAllowedRight = Math.Max(0, (nextCharRect.Left - 1) - relativeRect.Right);
                padRight = Math.Min(padRight, maxAllowedRight);
            }
        }
    }

    private static bool IsCharCoveredByAnySpan(IReadOnlyList<SensitiveSpanMatch> spans, int charIndex)
    {
        for (int i = 0; i < spans.Count; i++)
        {
            if (charIndex >= spans[i].StartIndex && charIndex < spans[i].EndIndex)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasVerticalOverlapForPaddingGuard(PixelRect a, PixelRect b)
    {
        return Math.Min(a.Bottom, b.Bottom) > Math.Max(a.Top, b.Top);
    }

    internal static IReadOnlyList<PixelRect> MergeAdjacentOrOverlappingRegions(
        IReadOnlyList<PixelRect> regions,
        PixelRect selectionBounds,
        int mergeGap)
    {
        if (regions.Count <= 1)
        {
            return regions.Count == 0 ? [] : [regions[0]];
        }

        List<PixelRect> working = new(regions.Count);
        for (int i = 0; i < regions.Count; i++)
        {
            if (!regions[i].IsEmpty)
            {
                working.Add(regions[i]);
            }
        }

        bool mergedAny = true;
        while (mergedAny && working.Count > 1)
        {
            mergedAny = false;
            working.Sort(static (a, b) =>
            {
                int topCmp = a.Top.CompareTo(b.Top);
                return topCmp != 0 ? topCmp : a.Left.CompareTo(b.Left);
            });

            for (int i = 0; i < working.Count && !mergedAny; i++)
            {
                for (int j = i + 1; j < working.Count; j++)
                {
                    if (ShouldMergeSameLineRects(working[i], working[j], mergeGap))
                    {
                        working[i] = UnionClamped(working[i], working[j], selectionBounds);
                        working.RemoveAt(j);
                        mergedAny = true;
                        break;
                    }
                }
            }
        }

        working.Sort(static (a, b) =>
        {
            int topCmp = a.Top.CompareTo(b.Top);
            return topCmp != 0 ? topCmp : a.Left.CompareTo(b.Left);
        });

        return working;
    }

    internal static IReadOnlyList<SensitiveRedactionRegion> MergeAdjacentOrOverlappingLabeledRegions(
        IReadOnlyList<SensitiveRedactionRegion> regions,
        PixelRect selectionBounds,
        int mergeGap)
    {
        if (regions.Count == 0)
        {
            return [];
        }

        List<SensitiveRedactionRegion> working = new(regions.Count);
        for (int i = 0; i < regions.Count; i++)
        {
            if (!regions[i].Bounds.IsEmpty)
            {
                working.Add(regions[i]);
            }
        }

        if (working.Count <= 1)
        {
            return working;
        }

        bool mergedAny = true;
        while (mergedAny && working.Count > 1)
        {
            mergedAny = false;
            working.Sort(static (a, b) =>
            {
                int topCmp = a.Bounds.Top.CompareTo(b.Bounds.Top);
                return topCmp != 0 ? topCmp : a.Bounds.Left.CompareTo(b.Bounds.Left);
            });

            for (int i = 0; i < working.Count && !mergedAny; i++)
            {
                for (int j = i + 1; j < working.Count; j++)
                {
                    if (ShouldMergeSameLineRects(working[i].Bounds, working[j].Bounds, mergeGap))
                    {
                        PixelRect mergedBounds = UnionClamped(working[i].Bounds, working[j].Bounds, selectionBounds);
                        SensitiveDataCategory primaryCategory =
                            GetCategoryPriority(working[i].PrimaryCategory) <= GetCategoryPriority(working[j].PrimaryCategory)
                                ? working[i].PrimaryCategory
                                : working[j].PrimaryCategory;
                        working[i] = new SensitiveRedactionRegion(mergedBounds, primaryCategory);
                        working.RemoveAt(j);
                        mergedAny = true;
                        break;
                    }
                }
            }
        }

        working.Sort(static (a, b) =>
        {
            int topCmp = a.Bounds.Top.CompareTo(b.Bounds.Top);
            return topCmp != 0 ? topCmp : a.Bounds.Left.CompareTo(b.Bounds.Left);
        });

        return working;
    }

    private static bool ShouldMergeSameLineRects(PixelRect a, PixelRect b, int mergeGap)
    {
        bool horizontallyClose =
            (long)a.Left <= (long)b.Right + mergeGap &&
            (long)b.Left <= (long)a.Right + mergeGap;
        if (!horizontallyClose)
        {
            return false;
        }

        int overlapTop = Math.Max(a.Top, b.Top);
        int overlapBottom = Math.Min(a.Bottom, b.Bottom);
        int overlapHeight = overlapBottom - overlapTop;
        if (overlapHeight <= 0)
        {
            return false;
        }

        int minHeight = Math.Min(a.Height, b.Height);
        return overlapHeight * 2 >= minHeight;
    }

    private static PixelRect UnionClamped(PixelRect a, PixelRect b, PixelRect bounds)
    {
        int left = Math.Clamp(Math.Min(a.Left, b.Left), bounds.Left, bounds.Right);
        int top = Math.Clamp(Math.Min(a.Top, b.Top), bounds.Top, bounds.Bottom);
        int right = Math.Clamp(Math.Max(a.Right, b.Right), bounds.Left, bounds.Right);
        int bottom = Math.Clamp(Math.Max(a.Bottom, b.Bottom), bounds.Top, bounds.Bottom);
        return right > left && bottom > top
            ? new PixelRect(left, top, right - left, bottom - top)
            : PixelRect.Empty;
    }

    private static int GetVisualCharWeight(char c)
    {
        return OcrTextFormatter.IsCjkCharacter(c) || OcrTextFormatter.IsFullwidthCjkPunctuation(c)
            ? 2
            : 1;
    }
}
