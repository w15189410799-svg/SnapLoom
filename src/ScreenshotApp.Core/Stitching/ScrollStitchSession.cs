using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.Core.Stitching;

/// <summary>
/// 增量流式滚动长截图拼接会话：
/// 逐帧接收 CapturedImage，自动剔除滚动条与吸顶/吸底静态带，增量存储紧凑水平条带，
/// 实时输出累计尺寸与轻量预览缩略图，并在 Complete() 时一次性合成完整长图。
/// </summary>
public sealed partial class ScrollStitchSession
{
    private readonly ScrollStitchOptions _options;
    private readonly List<StitchStrip> _committedStrips = new();

    private PixelRect _firstSourceBounds;
    private CapturedImage? _lastAcceptedFrame;
    private int _committedHeight;
    private int _lastFrameUncommittedStartY;
    private int _effectiveMaxHeight;
    private ScrollStitchResult? _completedResult;

    public ScrollStitchSession(ScrollStitchOptions? options = null)
    {
        _options = options ?? ScrollStitchOptions.Default;
        _options.Validate();
    }

    public int FrameWidth { get; private set; }

    public int FrameHeight { get; private set; }

    public int TotalWidth => FrameWidth;

    public int TotalHeight => _committedHeight + UncommittedTailRows;

    public int TotalFramesReceived { get; private set; }

    public int AcceptedFramesCount { get; private set; }

    public int SkippedFramesCount { get; private set; }

    public int ConsecutiveNoChangeCount { get; private set; }

    public bool IsBottomReached => ConsecutiveNoChangeCount >= _options.MaxConsecutiveNoChangeFrames;

    public bool IsLimitReached { get; private set; }

    public bool IsCompleted => _completedResult is not null;

    public int DetectedHeaderHeight { get; private set; }

    public int DetectedFooterHeight { get; private set; }

    public int DetectedLeftMargin { get; private set; }

    public int DetectedRightMargin { get; private set; }

    public int CommittedStripCount => _committedStrips.Count;

    private int UncommittedTailRows => _lastAcceptedFrame is null
        ? 0
        : Math.Max(0, FrameHeight - _lastFrameUncommittedStartY);

    public ScrollStitchAppendResult AppendFrame(CapturedImage? frame)
    {
        if (IsCompleted)
        {
            return CreateAppendResult(ScrollStitchFrameStatus.InvalidFrameSkipped, 0, 0, 0.0, "Stitch session has already completed.");
        }

        TotalFramesReceived++;

        if (frame is null)
        {
            SkippedFramesCount++;
            return CreateAppendResult(ScrollStitchFrameStatus.InvalidFrameSkipped, 0, 0, 0.0, "Input frame is null.");
        }

        if (IsLimitReached)
        {
            SkippedFramesCount++;
            return CreateAppendResult(ScrollStitchFrameStatus.LimitReached, 0, 0, 0.0, "Maximum safe height or pixel limit already reached.");
        }

        if (_lastAcceptedFrame is null)
        {
            return AcceptInitialFrame(frame);
        }

        if (frame.Width != FrameWidth || frame.Height != FrameHeight)
        {
            SkippedFramesCount++;
            return CreateAppendResult(
                ScrollStitchFrameStatus.DimensionMismatchSkipped,
                0,
                0,
                0.0,
                $"Expected frame {FrameWidth}x{FrameHeight}, got {frame.Width}x{frame.Height}.");
        }

        ScrollRegionDetectionResult detection = ScrollRegionDetector.Detect(_lastAcceptedFrame, frame, _options);
        ScrollMatchResult match = ScrollOffsetMatcher.Match(_lastAcceptedFrame, frame, detection, _options);
        ScrollDynamicRegion activeRegion = detection.Region;

        // 若已知吸顶 Header / 固定 Footer 内出现超宽动态元素导致单帧静态带塌缩并污染首次匹配，
        // 按已确立的静态带边界约束动态带后重跑一次匹配，避免正常帧误拒或吸顶栏污染正文。
        if (match.Outcome == ScrollMatchOutcome.Unmatched
            && TryBuildConstrainedRegion(activeRegion, out ScrollDynamicRegion constrainedRegion))
        {
            ScrollRegionDetectionResult constrainedDetection = detection with { Region = constrainedRegion };
            ScrollMatchResult retryMatch = ScrollOffsetMatcher.Match(_lastAcceptedFrame, frame, constrainedDetection, _options);
            if (retryMatch.Outcome == ScrollMatchOutcome.Matched)
            {
                match = retryMatch;
                activeRegion = constrainedRegion;
            }
        }

        switch (match.Outcome)
        {
            case ScrollMatchOutcome.NoChange:
                ConsecutiveNoChangeCount++;
                SkippedFramesCount++;
                return CreateAppendResult(ScrollStitchFrameStatus.NoChange, 0, 0, match.Confidence, match.DiagnosticMessage);

            case ScrollMatchOutcome.LowTexture:
                SkippedFramesCount++;
                return CreateAppendResult(ScrollStitchFrameStatus.LowTextureSkipped, 0, 0, match.Confidence, match.DiagnosticMessage);

            case ScrollMatchOutcome.Unmatched:
                SkippedFramesCount++;
                return CreateAppendResult(ScrollStitchFrameStatus.UnmatchedSkipped, 0, 0, match.Confidence, match.DiagnosticMessage);

            case ScrollMatchOutcome.Matched:
                return CommitMatchedFrame(frame, activeRegion, match);

            default:
                SkippedFramesCount++;
                return CreateAppendResult(ScrollStitchFrameStatus.UnmatchedSkipped, 0, 0, 0.0, "Unexpected match outcome.");
        }
    }

    public ThumbnailData? BuildPreviewThumbnail(int maxEdge)
    {
        return BuildPreviewThumbnail(maxEdge, maxEdge);
    }

    public ThumbnailData? BuildPreviewThumbnail(int maxWidth = 240, int maxHeight = 600)
    {
        if (TotalWidth <= 0 || TotalHeight <= 0)
        {
            return null;
        }

        return ScrollStitchPreviewRenderer.RenderPreviewPng(
            TotalWidth,
            TotalHeight,
            _committedStrips,
            _lastAcceptedFrame,
            _lastFrameUncommittedStartY,
            UncommittedTailRows,
            maxWidth,
            maxHeight);
    }

    /// <summary>
    /// 渲染供悬浮控制条实时展示的尾部缩略预览：图像尚未超出视窗高度时完整展示，
    /// 长图持续向下增长后自动按宽度适配并裁剪展示最新拼接的底部区域，保持清晰可读。
    /// </summary>
    public ThumbnailData? RenderPreviewThumbnail(int maxWidth = 220, int maxHeight = 180)
    {
        if (TotalWidth <= 0 || TotalHeight <= 0)
        {
            return null;
        }

        return ScrollStitchPreviewRenderer.RenderTailPreviewPng(
            TotalWidth,
            TotalHeight,
            _committedStrips,
            _lastAcceptedFrame,
            _lastFrameUncommittedStartY,
            UncommittedTailRows,
            maxWidth,
            maxHeight);
    }

    /// <summary>
    /// 重置连续无变化帧计数（例如从手动停顿切换进入自动滚动前清零历史静态计数，避免误判已触底）。
    /// </summary>
    public void ResetConsecutiveNoChange()
    {
        if (!IsCompleted)
        {
            ConsecutiveNoChangeCount = 0;
        }
    }

    public ScrollStitchResult Complete()
    {
        if (_completedResult is not null)
        {
            return _completedResult;
        }

        if (AcceptedFramesCount == 0 || TotalWidth <= 0 || TotalHeight <= 0)
        {
            _completedResult = new ScrollStitchResult(
                Status: ScrollStitchCompletionStatus.Empty,
                Image: null,
                Width: 0,
                Height: 0,
                TotalFramesReceived: TotalFramesReceived,
                AcceptedFramesCount: AcceptedFramesCount,
                SkippedFramesCount: SkippedFramesCount,
                ConsecutiveNoChangeCount: ConsecutiveNoChangeCount,
                ReachedBottom: IsBottomReached,
                ReachedLimit: IsLimitReached,
                DetectedHeaderHeight: DetectedHeaderHeight,
                DetectedFooterHeight: DetectedFooterHeight);
            return _completedResult;
        }

        CapturedImage stitchedImage = AssembleFinalImage();
        ScrollStitchCompletionStatus status = IsLimitReached
            ? ScrollStitchCompletionStatus.CompletedAtLimit
            : AcceptedFramesCount == 1
                ? ScrollStitchCompletionStatus.SingleFrame
                : ScrollStitchCompletionStatus.Completed;

        _completedResult = new ScrollStitchResult(
            Status: status,
            Image: stitchedImage,
            Width: stitchedImage.Width,
            Height: stitchedImage.Height,
            TotalFramesReceived: TotalFramesReceived,
            AcceptedFramesCount: AcceptedFramesCount,
            SkippedFramesCount: SkippedFramesCount,
            ConsecutiveNoChangeCount: ConsecutiveNoChangeCount,
            ReachedBottom: IsBottomReached,
            ReachedLimit: IsLimitReached,
            DetectedHeaderHeight: DetectedHeaderHeight,
            DetectedFooterHeight: DetectedFooterHeight);

        return _completedResult;
    }

    private bool TryBuildConstrainedRegion(ScrollDynamicRegion detected, out ScrollDynamicRegion constrained)
    {
        int knownTop = Math.Max(DetectedHeaderHeight, _lastFrameUncommittedStartY);
        int knownBottom = FrameHeight - DetectedFooterHeight;
        int targetTop = Math.Max(detected.DynamicTop, knownTop);
        int targetBottom = Math.Min(detected.DynamicBottom, knownBottom);

        int minBand = Math.Min(_options.MinDynamicBandHeight, Math.Max(8, FrameHeight / 2));
        if ((targetTop > detected.DynamicTop || targetBottom < detected.DynamicBottom)
            && targetBottom - targetTop >= minBand)
        {
            constrained = detected with { DynamicTop = targetTop, DynamicBottom = targetBottom };
            return true;
        }

        constrained = detected;
        return false;
    }

    private ScrollStitchAppendResult CreateAppendResult(
        ScrollStitchFrameStatus status,
        int deltaY,
        int appendedRows,
        double confidence,
        string? diagnosticMessage)
    {
        return new ScrollStitchAppendResult(
            Status: status,
            DeltaY: deltaY,
            AppendedRows: appendedRows,
            TotalWidth: TotalWidth,
            TotalHeight: TotalHeight,
            AcceptedFramesCount: AcceptedFramesCount,
            ConsecutiveNoChangeCount: ConsecutiveNoChangeCount,
            IsBottomReached: IsBottomReached,
            IsLimitReached: IsLimitReached,
            MatchConfidence: confidence,
            DetectedHeaderHeight: DetectedHeaderHeight,
            DetectedFooterHeight: DetectedFooterHeight,
            DetectedLeftMargin: DetectedLeftMargin,
            DetectedRightMargin: DetectedRightMargin,
            DiagnosticMessage: diagnosticMessage);
    }
}
