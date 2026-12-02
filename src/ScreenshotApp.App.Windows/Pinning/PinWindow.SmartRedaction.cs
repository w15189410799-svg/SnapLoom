using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图原地编辑态的一键本地智能脱敏异步编排（partial class）：
/// - 始终采样无损原始底图 _baseImage（绝不让已有框线/箭头干扰敏感文字识别）；
/// - 维护独立 CancellationTokenSource、防重入守卫与操作代数，退出编辑或关窗立即取消丢弃绝不回调 UI；
/// - 命中结果以单条原子批处理（AddCommittedBatch）追加为 MosaicRectAnnotation(IsAutoRedacted: true)，支持 Ctrl+Z 整体撤回与单击单块撤除。
/// </summary>
public sealed partial class PinWindow
{
    private static readonly TimeSpan SmartRedactionBadgeDuration = TimeSpan.FromMilliseconds(2600);

    private CancellationTokenSource? _smartRedactCts;
    private long _smartRedactGeneration;
    private bool _isSmartRedacting;

    internal bool IsSmartRedacting => _isSmartRedacting;

    internal bool CanSmartRedact => _callbacks?.RecognizeText is not null;

    internal void StartSmartRedaction()
    {
        Task task = SmartRedactAsync();
        if (task.IsCompletedSuccessfully)
        {
            return;
        }

        _ = task.ContinueWith(
            completed =>
            {
                if (completed.Exception is { } aggregate)
                {
                    Exception root = aggregate.Flatten().InnerException ?? aggregate;
                    _ = RunOnPinDispatcherAsync(() =>
                    {
                        if (!_isClosed)
                        {
                            _callbacks?.OperationFailed?.Invoke(root);
                        }
                    });
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    internal async Task SmartRedactAsync()
    {
        if (_isClosed || !_isAnnotationEditMode || _editSession is null || _isSmartRedacting)
        {
            return;
        }

        if (_editSession.IsDrawing || _editSession.IsDraggingActiveHandle || _editSession.IsClickPlacingLine)
        {
            return;
        }

        if (_editSession.IsEditingText)
        {
            _ = _editSession.CommitTextEdit();
            RefreshAnnotationEditUi(repositionToolbar: false);
        }

        if (_callbacks?.RecognizeText is not { } recognizeText)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.ServiceUnavailableMessage, SmartRedactionBadgeDuration);
            return;
        }

        PrivacyPreferences privacy = (_callbacks.GetPrivacyPreferences?.Invoke() ?? new PrivacyPreferences()).Normalize();
        if (!privacy.HasAnyEnabled)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.AllRulesDisabledMessage, SmartRedactionBadgeDuration);
            return;
        }

        OcrImageInput input;
        try
        {
            // 严禁采样合成图：必须基于无损原始底图 _baseImage 识别，防止既有红框/箭头遮挡敏感信息。
            input = CreateOcrImageInputFromImage(_baseImage);
        }
        catch (Exception ex)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.RecognitionFailedMessage, SmartRedactionBadgeDuration);
            _callbacks.OperationFailed?.Invoke(ex);
            return;
        }

        CancelAndDetachSmartRedactCts();
        long generation = unchecked(++_smartRedactGeneration);
        CancellationTokenSource cts = new();
        _smartRedactCts = cts;
        CancellationToken token = cts.Token;

        _isSmartRedacting = true;
        _annotationToolbar?.SyncState(_editSession, _dpiScaleX, CanSmartRedact, _isSmartRedacting);
        ShowStatusBadge(SensitiveRedactionSummaryFormatter.ScanningSensitiveMessage, autoHide: false);

        try
        {
            OcrRecognitionResult? result = null;
            Exception? error = null;
            try
            {
                result = await recognizeText(input, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 退出编辑或关窗取消属于正常生命周期，静默丢弃。
            }
            catch (Exception ex)
            {
                error = ex;
            }

            await RunOnPinDispatcherAsync(() => CompleteSmartRedactOnUiThread(generation, cts, result, error, token))
                .ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.CompareExchange(ref _smartRedactCts, null, cts);
            cts.Dispose();
        }
    }

    private void CompleteSmartRedactOnUiThread(
        long generation,
        CancellationTokenSource ownedCts,
        OcrRecognitionResult? result,
        Exception? error,
        CancellationToken token)
    {
        _ = Interlocked.CompareExchange(ref _smartRedactCts, null, ownedCts);
        bool stillMatching = _smartRedactGeneration == generation;
        if (stillMatching)
        {
            _isSmartRedacting = false;
        }

        if (_isClosed || !_isAnnotationEditMode || _editSession is null || token.IsCancellationRequested || !stillMatching)
        {
            return;
        }

        _annotationToolbar?.SyncState(_editSession, _dpiScaleX, CanSmartRedact, _isSmartRedacting);

        if (error is not null)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.RecognitionFailedMessage, SmartRedactionBadgeDuration);
            _callbacks?.OperationFailed?.Invoke(error);
            return;
        }

        if (result is null)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.RecognitionFailedMessage, SmartRedactionBadgeDuration);
            return;
        }

        if (result.Status != OcrStatus.Success)
        {
            if (result.Status == OcrStatus.NoTextFound)
            {
                ShowStatusBadge(SensitiveRedactionSummaryFormatter.NoSensitiveDataMessage, SmartRedactionBadgeDuration);
                _callbacks?.OcrCompleted?.Invoke(result);
            }
            else
            {
                ShowStatusBadge(SensitiveRedactionSummaryFormatter.FormatOverlayOcrStatusFailure(result.Status), SmartRedactionBadgeDuration);
            }

            return;
        }

        _callbacks?.OcrCompleted?.Invoke(result);

        PrivacyPreferences privacy = (_callbacks?.GetPrivacyPreferences?.Invoke() ?? new PrivacyPreferences()).Normalize();
        if (!privacy.HasAnyEnabled)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.AllRulesDisabledMessage, SmartRedactionBadgeDuration);
            return;
        }

        PixelRect localBounds = ImageLocalBounds;
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(result, localBounds, privacy.ToRedactionOptions());
        if (!plan.HasSensitiveData)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.NoSensitiveDataMessage, SmartRedactionBadgeDuration);
            return;
        }

        IReadOnlyList<SensitiveRedactionRegion> uncovered = SensitiveRedactionWorkflowMath.FilterUncoveredLabeledRegions(
            plan.LabeledRegions,
            _editSession.CommittedItems);
        if (uncovered.Count == 0)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.AllSensitiveAlreadyCoveredMessage, SmartRedactionBadgeDuration);
            return;
        }

        int blockSize = AnnotationStyleMetrics.GetMosaicBlockSize(
            _editSession.GetToolSizePreset(AnnotationToolGroup.Mosaic),
            _dpiScaleX);
        List<AnnotationItem> batchItems = new(uncovered.Count);
        for (int i = 0; i < uncovered.Count; i++)
        {
            SensitiveRedactionRegion region = uncovered[i];
            batchItems.Add(new MosaicRectAnnotation(
                region.Bounds,
                blockSize,
                IsAutoRedacted: true,
                AutoRedactionLabel: region.DisplayLabel));
        }

        int addedCount = _editSession.AddCommittedBatch(batchItems);
        RefreshAnnotationEditUi(repositionToolbar: true);

        string summary = SensitiveRedactionSummaryFormatter.FormatRedactionResult(plan, addedCount);
        ShowStatusBadge(summary, SmartRedactionBadgeDuration);
    }

    private void CancelSmartRedaction(bool hideBadge)
    {
        unchecked
        {
            _smartRedactGeneration++;
        }

        CancelAndDetachSmartRedactCts();
        if (_isSmartRedacting)
        {
            _isSmartRedacting = false;
            if (_editSession is not null)
            {
                _annotationToolbar?.SyncState(_editSession, _dpiScaleX, CanSmartRedact, _isSmartRedacting);
            }
        }

        if (hideBadge && !_isClosed)
        {
            HideStatusBadge();
        }
    }

    private void CancelAndDetachSmartRedactCts()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _smartRedactCts, null);
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
