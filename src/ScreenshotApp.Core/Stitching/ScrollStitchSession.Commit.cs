using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Stitching;

public sealed partial class ScrollStitchSession
{
    private ScrollStitchAppendResult AcceptInitialFrame(CapturedImage frame)
    {
        int effectiveMaxHeight = ComputeEffectiveMaxHeight(frame.Width, _options);
        if (effectiveMaxHeight <= 0)
        {
            IsLimitReached = true;
            SkippedFramesCount++;
            return CreateAppendResult(ScrollStitchFrameStatus.LimitReached, 0, 0, 0.0, "Frame width exceeds MaxTotalPixels budget.");
        }

        _effectiveMaxHeight = effectiveMaxHeight;
        _firstSourceBounds = frame.SourceBounds;
        FrameWidth = frame.Width;
        FrameHeight = frame.Height;

        (int contentLeft, int contentRight) = ScrollRegionDetector.ComputeHorizontalContentBounds(frame.Width, _options);
        DetectedLeftMargin = contentLeft;
        DetectedRightMargin = frame.Width - contentRight;

        _lastAcceptedFrame = frame;
        AcceptedFramesCount = 1;
        ConsecutiveNoChangeCount = 0;

        if (frame.Height > _effectiveMaxHeight)
        {
            CommitStripFrom(frame, 0, _effectiveMaxHeight);
            _lastFrameUncommittedStartY = frame.Height;
            IsLimitReached = true;
            return CreateAppendResult(
                ScrollStitchFrameStatus.LimitReached,
                0,
                _effectiveMaxHeight,
                1.0,
                "Initial frame truncated to configured maximum height/pixel limit.");
        }

        _lastFrameUncommittedStartY = 0;
        if (frame.Height == _effectiveMaxHeight)
        {
            IsLimitReached = true;
            return CreateAppendResult(
                ScrollStitchFrameStatus.LimitReached,
                0,
                frame.Height,
                1.0,
                "Initial frame reached configured maximum height/pixel limit.");
        }

        return CreateAppendResult(ScrollStitchFrameStatus.Appended, 0, frame.Height, 1.0, "Initial frame accepted.");
    }

    private ScrollStitchAppendResult CommitMatchedFrame(
        CapturedImage frame,
        ScrollDynamicRegion region,
        ScrollMatchResult match)
    {
        int dy = match.DeltaY;
        ConsecutiveNoChangeCount = 0;

        CapturedImage previousFrame = _lastAcceptedFrame!;
        int effectiveDynTop = ResolveEffectiveDynamicTop(previousFrame, frame, region, dy);

        DetectedHeaderHeight = effectiveDynTop;
        DetectedFooterHeight = region.FooterHeight;
        DetectedLeftMargin = region.LeftMargin;
        DetectedRightMargin = region.RightMargin;

        int remaining = _effectiveMaxHeight - TotalHeight;
        if (remaining <= 0)
        {
            IsLimitReached = true;
            SkippedFramesCount++;
            return CreateAppendResult(ScrollStitchFrameStatus.LimitReached, 0, 0, match.Confidence, "Maximum safe height/pixel limit reached.");
        }

        if (dy <= remaining)
        {
            int dynTop = effectiveDynTop;
            int cutY = Math.Min(FrameHeight, dynTop + dy);
            if (cutY > _lastFrameUncommittedStartY)
            {
                CommitStripFrom(previousFrame, _lastFrameUncommittedStartY, cutY - _lastFrameUncommittedStartY);
                _lastFrameUncommittedStartY = dynTop;
            }
            else
            {
                _lastFrameUncommittedStartY = Math.Max(0, _lastFrameUncommittedStartY - dy);
            }

            _lastAcceptedFrame = frame;
            AcceptedFramesCount++;

            bool hitLimit = TotalHeight >= _effectiveMaxHeight;
            if (hitLimit)
            {
                IsLimitReached = true;
            }

            return CreateAppendResult(
                hitLimit ? ScrollStitchFrameStatus.LimitReached : ScrollStitchFrameStatus.Appended,
                dy,
                dy,
                match.Confidence,
                hitLimit ? "Appended frame and reached maximum safe limit." : null);
        }

        // 触发上限时按剩余高度精准截断追加，同时保留顶部 Header 与底部 Footer 接缝对齐。
        int dynBottom = region.DynamicBottom;
        int prevTailRows = dynBottom - _lastFrameUncommittedStartY;
        int newSliceStart = dynBottom - dy;
        int footerRows = FrameHeight - dynBottom;

        if (prevTailRows >= 0 && newSliceStart >= 0 && newSliceStart + remaining <= dynBottom)
        {
            if (prevTailRows > 0)
            {
                CommitStripFrom(previousFrame, _lastFrameUncommittedStartY, prevTailRows);
            }

            CommitStripFrom(frame, newSliceStart, remaining);

            if (footerRows > 0)
            {
                CommitStripFrom(frame, dynBottom, footerRows);
            }
        }
        else
        {
            int fallbackTail = FrameHeight - _lastFrameUncommittedStartY;
            if (fallbackTail > 0)
            {
                CommitStripFrom(previousFrame, _lastFrameUncommittedStartY, fallbackTail);
            }

            int start = Math.Max(0, FrameHeight - remaining);
            CommitStripFrom(frame, start, Math.Min(remaining, FrameHeight - start));
        }

        _lastAcceptedFrame = frame;
        _lastFrameUncommittedStartY = FrameHeight;
        AcceptedFramesCount++;
        IsLimitReached = true;

        return CreateAppendResult(
            ScrollStitchFrameStatus.LimitReached,
            dy,
            remaining,
            match.Confidence,
            "Frame truncated at configured maximum safe height/pixel limit.");
    }

    private void CommitStripFrom(CapturedImage source, int startY, int rowCount)
    {
        if (rowCount <= 0)
        {
            return;
        }

        _committedStrips.Add(StitchStrip.Extract(source, startY, rowCount));
        _committedHeight += rowCount;
    }

    private CapturedImage AssembleFinalImage()
    {
        int width = TotalWidth;
        int height = TotalHeight;
        int stride = width * 4;
        byte[] output = new byte[stride * height];
        int dstRow = 0;

        for (int i = 0; i < _committedStrips.Count; i++)
        {
            StitchStrip strip = _committedStrips[i];
            if (strip.Height <= 0)
            {
                continue;
            }

            int copyBytes = strip.Height * stride;
            strip.Pixels.AsSpan(0, copyBytes).CopyTo(output.AsSpan(dstRow * stride, copyBytes));
            dstRow += strip.Height;
        }

        int tailRows = UncommittedTailRows;
        if (_lastAcceptedFrame is not null && tailRows > 0)
        {
            ReadOnlySpan<byte> srcPixels = _lastAcceptedFrame.GetPixelBytes();
            int srcStride = _lastAcceptedFrame.Stride;
            for (int r = 0; r < tailRows; r++)
            {
                int srcOffset = (_lastFrameUncommittedStartY + r) * srcStride;
                int dstOffset = (dstRow + r) * stride;
                srcPixels.Slice(srcOffset, stride).CopyTo(output.AsSpan(dstOffset, stride));
            }
        }

        PixelRect bounds = new(_firstSourceBounds.X, _firstSourceBounds.Y, width, height);
        return new CapturedImage(bounds, width, height, stride, output);
    }

    private static int ComputeEffectiveMaxHeight(int frameWidth, ScrollStitchOptions options)
    {
        if (frameWidth <= 0)
        {
            return 0;
        }

        long maxByPixels = options.MaxTotalPixels / frameWidth;
        long maxByBuffer = (int.MaxValue / 4L) / frameWidth;
        long effective = Math.Min(options.MaxTotalHeight, Math.Min(maxByPixels, maxByBuffer));
        return effective <= 0 ? 0 : (int)effective;
    }

    private int ResolveEffectiveDynamicTop(
        CapturedImage previousFrame,
        CapturedImage currentFrame,
        ScrollDynamicRegion region,
        int deltaY)
    {
        int detectedTop = region.DynamicTop;
        if (_lastFrameUncommittedStartY <= 0 || detectedTop >= _lastFrameUncommittedStartY)
        {
            return detectedTop;
        }

        // 当本次侦测的顶部边界回退到既有 Header 之内时，利用真实滚动位移 dy 逐行核验：
        // 若该行更贴近静态原位（吸顶栏局部徽标/时钟变化）而非下滚正文（curr[y] ≈ prev[y + dy]），
        // 则阻止误回退，杜绝把吸顶栏重复拼入正文并覆盖文档内容；若为顶部留白收敛则正常放行。
        int contentLeft = region.ContentLeft;
        int contentRight = region.ContentRight;
        int contentWidth = Math.Max(1, contentRight - contentLeft);
        int stepX = Math.Max(1, contentWidth / 160);

        ReadOnlySpan<byte> prevPixels = previousFrame.GetPixelBytes();
        ReadOnlySpan<byte> currPixels = currentFrame.GetPixelBytes();
        int prevStride = previousFrame.Stride;
        int currStride = currentFrame.Stride;

        for (int y = _lastFrameUncommittedStartY - 1; y >= detectedTop; y--)
        {
            int scrolledSourceY = y + deltaY;
            if (scrolledSourceY >= FrameHeight)
            {
                return y + 1;
            }

            double staticErr = ComputeRowMeanAbsDiff(prevPixels, prevStride, y, currPixels, currStride, y, contentLeft, contentRight, stepX);
            double scrollErr = ComputeRowMeanAbsDiff(prevPixels, prevStride, scrolledSourceY, currPixels, currStride, y, contentLeft, contentRight, stepX);

            if (scrollErr > _options.MaxMatchMeanAbsoluteError || scrollErr > staticErr + 1.5)
            {
                return y + 1;
            }
        }

        return detectedTop;
    }

    private static double ComputeRowMeanAbsDiff(
        ReadOnlySpan<byte> pixelsA,
        int strideA,
        int rowA,
        ReadOnlySpan<byte> pixelsB,
        int strideB,
        int rowB,
        int contentLeft,
        int contentRight,
        int stepX)
    {
        int baseA = rowA * strideA;
        int baseB = rowB * strideB;
        long diffSum = 0;
        int samples = 0;

        for (int x = contentLeft; x < contentRight; x += stepX)
        {
            int idxA = baseA + (x * 4);
            int idxB = baseB + (x * 4);
            diffSum += Math.Abs(pixelsA[idxA] - pixelsB[idxB])
                + Math.Abs(pixelsA[idxA + 1] - pixelsB[idxB + 1])
                + Math.Abs(pixelsA[idxA + 2] - pixelsB[idxB + 2]);
            samples++;
        }

        return samples > 0 ? diffSum / (3.0 * samples) : double.MaxValue;
    }
}
