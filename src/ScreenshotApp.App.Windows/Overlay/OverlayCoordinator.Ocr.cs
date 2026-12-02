using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Overlay;

public sealed record OcrTextExtractedInfo(
    PixelRect PhysicalSelection,
    string Text,
    int CharacterCount,
    string? LanguageTag);

/// <summary>
/// 覆盖层协调器的选区一键智能脱敏与极速离线 OCR 取字异步编排（partial class）：
/// - 同步裁剪冻结底图并拷贝独立托管 byte[]，确保后台线程零 GDI/UI 句柄触碰且退出时 LiveDIBs = 0；
/// - 维护严格的操作代数（generation）与专属 CancellationTokenSource，杜绝并发重入与选区变更/退出后的过期回调写入。
/// </summary>
public sealed partial class OverlayCoordinator
{
    private readonly IOcrService? _ocrService;
    private PrivacyPreferences _privacyPreferences = new();
    private long _ocrOperationGeneration;
    private CancellationTokenSource? _activeOcrCts;
    private bool _isOcrBusy;

    public event Action<OcrTextExtractedInfo>? OcrTextExtracted;

    public event Action<OcrStatus>? SmartRedactionOcrCompleted;

    /// <summary>
    /// 解耦的剪贴板纯文本写入委托（由 App.xaml.cs 接入原生 Win32 OpenClipboard）。
    /// </summary>
    public Func<string, bool>? CopyTextToClipboard { get; set; }

    public PrivacyPreferences CurrentPrivacyPreferences => _privacyPreferences;

    public void ApplyPrivacyPreferences(PrivacyPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        _privacyPreferences = preferences.Normalize();
    }

    internal bool IsOcrBusy => _isOcrBusy;

    internal void HandleSmartRedactSelection()
    {
        ObserveOcrTask(HandleSmartRedactSelectionAsync());
    }

    internal void HandleExtractTextFromSelection()
    {
        ObserveOcrTask(HandleExtractTextFromSelectionAsync());
    }

    internal async Task HandleSmartRedactSelectionAsync()
    {
        if (!CanBeginOcrOperation())
        {
            return;
        }

        if (!_privacyPreferences.HasAnyEnabled)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.AllRulesDisabledMessage,
                OverlayTransientFeedbackKind.Info,
                autoHide: true);
            return;
        }

        if (!TryBeginOcrOperation(
                SensitiveRedactionSummaryFormatter.ScanningSensitiveMessage,
                out PixelRect snapshotSelection,
                out OcrImageInput? ocrInput,
                out long generation,
                out CancellationTokenSource? ownedCts))
        {
            return;
        }

        try
        {
            CancellationToken token = ownedCts!.Token;
            (OcrRecognitionResult? result, Exception? error) = await ExecuteRecognizeOffThreadAsync(ocrInput!, token)
                .ConfigureAwait(false);

            await RunOnUiDispatcherAsync(() => CompleteSmartRedactOnUiThread(generation, snapshotSelection, ownedCts, result, error, token))
                .ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.CompareExchange(ref _activeOcrCts, null, ownedCts);
            ownedCts!.Dispose();
        }
    }

    internal async Task HandleExtractTextFromSelectionAsync()
    {
        if (!TryBeginOcrOperation(
                SensitiveRedactionSummaryFormatter.RecognizingTextMessage,
                out PixelRect snapshotSelection,
                out OcrImageInput? ocrInput,
                out long generation,
                out CancellationTokenSource? ownedCts))
        {
            return;
        }

        try
        {
            CancellationToken token = ownedCts!.Token;
            (OcrRecognitionResult? result, Exception? error) = await ExecuteRecognizeOffThreadAsync(ocrInput!, token)
                .ConfigureAwait(false);

            await RunOnUiDispatcherAsync(() => CompleteExtractTextOnUiThread(generation, snapshotSelection, ownedCts, result, error, token))
                .ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.CompareExchange(ref _activeOcrCts, null, ownedCts);
            ownedCts!.Dispose();
        }
    }

    private bool TryBeginOcrOperation(
        string scanningMessage,
        out PixelRect snapshotSelection,
        out OcrImageInput? ocrInput,
        out long generation,
        out CancellationTokenSource? ownedCts)
    {
        snapshotSelection = PixelRect.Empty;
        ocrInput = null;
        generation = 0;
        ownedCts = null;

        if (!CanBeginOcrOperation())
        {
            return false;
        }

        if (_ocrService is null)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.ServiceUnavailableMessage,
                OverlayTransientFeedbackKind.Warning,
                autoHide: true);
            return false;
        }

        if (_activeFrames.Count == 0)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.RecognitionFailedMessage,
                OverlayTransientFeedbackKind.Warning,
                autoHide: true);
            return false;
        }

        snapshotSelection = _activeSession.Selection;

        try
        {
            // 仅从原始截屏冻结底图同步裁剪独立托管像素，绝不在后台线程触碰 UI/GDI 句柄，也避免既有标注干扰识别。
            CapturedImage cropped = ImageCropper.Crop(snapshotSelection, _activeFrames);
            ocrInput = CreateOcrImageInput(cropped);
        }
        catch (Exception ex)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.RecognitionFailedMessage,
                OverlayTransientFeedbackKind.Warning,
                autoHide: true);
            OperationFailed?.Invoke(ex);
            return false;
        }

        CancelAndDetachActiveOcrCts();
        generation = unchecked(++_ocrOperationGeneration);
        CancellationTokenSource cts = new();
        _activeOcrCts = cts;
        ownedCts = cts;

        _isOcrBusy = true;
        SyncOcrBusyStateAcrossOverlays();
        ShowTransientFeedbackOnToolbarOwner(scanningMessage, OverlayTransientFeedbackKind.Busy, autoHide: false);
        return true;
    }

    private async Task<(OcrRecognitionResult? Result, Exception? Error)> ExecuteRecognizeOffThreadAsync(
        OcrImageInput ocrInput,
        CancellationToken token)
    {
        try
        {
            OcrRecognitionResult result = await _ocrService!.RecognizeAsync(ocrInput, token).ConfigureAwait(false);
            return (result, null);
        }
        catch (OperationCanceledException)
        {
            return (null, null);
        }
        catch (Exception ex)
        {
            return (null, ex);
        }
    }

    private void CompleteSmartRedactOnUiThread(
        long generation,
        PixelRect snapshotSelection,
        CancellationTokenSource ownedCts,
        OcrRecognitionResult? result,
        Exception? error,
        CancellationToken token)
    {
        bool stillValid = IsOcrOperationStillValid(generation, snapshotSelection, token);
        bool releasedMatching = ReleaseOcrOperationIfMatching(generation, ownedCts);
        if (!stillValid)
        {
            if (releasedMatching)
            {
                HideTransientFeedbackAcrossOverlays();
            }

            return;
        }

        if (error is not null)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.RecognitionFailedMessage,
                OverlayTransientFeedbackKind.Warning,
                autoHide: true);
            OperationFailed?.Invoke(error);
            return;
        }

        if (result is null)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.RecognitionFailedMessage,
                OverlayTransientFeedbackKind.Warning,
                autoHide: true);
            return;
        }

        if (result.Status != OcrStatus.Success)
        {
            if (result.Status == OcrStatus.NoTextFound)
            {
                ShowTransientFeedbackOnToolbarOwner(
                    SensitiveRedactionSummaryFormatter.NoSensitiveDataMessage,
                    OverlayTransientFeedbackKind.Info,
                    autoHide: true);
                SmartRedactionOcrCompleted?.Invoke(result.Status);
            }
            else
            {
                ShowTransientFeedbackOnToolbarOwner(
                    SensitiveRedactionSummaryFormatter.FormatOverlayOcrStatusFailure(result.Status),
                    OverlayTransientFeedbackKind.Warning,
                    autoHide: true);
            }

            return;
        }

        SmartRedactionOcrCompleted?.Invoke(result.Status);

        PrivacyPreferences privacy = _privacyPreferences;
        if (!privacy.HasAnyEnabled)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.AllRulesDisabledMessage,
                OverlayTransientFeedbackKind.Info,
                autoHide: true);
            return;
        }

        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(
            result,
            snapshotSelection,
            privacy.ToRedactionOptions());
        if (!plan.HasSensitiveData)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.NoSensitiveDataMessage,
                OverlayTransientFeedbackKind.Info,
                autoHide: true);
            return;
        }

        IReadOnlyList<SensitiveRedactionRegion> uncoveredRegions = SensitiveRedactionWorkflowMath.FilterUncoveredLabeledRegions(
            plan.LabeledRegions,
            _activeAnnotations.CommittedItems);
        if (uncoveredRegions.Count == 0)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.AllSensitiveAlreadyCoveredMessage,
                OverlayTransientFeedbackKind.Info,
                autoHide: true);
            return;
        }

        AnnotationSizePreset mosaicPreset = _activeAnnotations.GetToolSizePreset(AnnotationToolGroup.Mosaic);
        List<AnnotationItem> batchItems = new(uncoveredRegions.Count);
        for (int i = 0; i < uncoveredRegions.Count; i++)
        {
            SensitiveRedactionRegion region = uncoveredRegions[i];
            PixelRect bounds = region.Bounds;
            double dpiScale = ResolveDpiScaleAt(
                bounds.Left + (bounds.Width / 2),
                bounds.Top + (bounds.Height / 2));
            int blockSize = AnnotationStyleMetrics.GetMosaicBlockSize(mosaicPreset, dpiScale);
            batchItems.Add(new MosaicRectAnnotation(
                bounds,
                blockSize,
                IsAutoRedacted: true,
                AutoRedactionLabel: region.DisplayLabel));
        }

        int addedCount = _activeAnnotations.AddCommittedBatch(batchItems);
        RefreshAllOverlays();

        string summary = SensitiveRedactionSummaryFormatter.FormatRedactionResult(plan, addedCount);
        ShowTransientFeedbackOnToolbarOwner(summary, OverlayTransientFeedbackKind.Success, autoHide: true);
    }

    private void CompleteExtractTextOnUiThread(
        long generation,
        PixelRect snapshotSelection,
        CancellationTokenSource ownedCts,
        OcrRecognitionResult? result,
        Exception? error,
        CancellationToken token)
    {
        bool stillValid = IsOcrOperationStillValid(generation, snapshotSelection, token);
        bool releasedMatching = ReleaseOcrOperationIfMatching(generation, ownedCts);
        if (!stillValid)
        {
            if (releasedMatching)
            {
                HideTransientFeedbackAcrossOverlays();
            }

            return;
        }

        if (error is not null)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.RecognitionFailedMessage,
                OverlayTransientFeedbackKind.Warning,
                autoHide: true);
            OperationFailed?.Invoke(error);
            return;
        }

        if (result is null || result.Status != OcrStatus.Success)
        {
            OcrStatus status = result?.Status ?? OcrStatus.Failed;
            OverlayTransientFeedbackKind kind = status == OcrStatus.NoTextFound
                ? OverlayTransientFeedbackKind.Info
                : OverlayTransientFeedbackKind.Warning;
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.FormatOverlayOcrStatusFailure(status),
                kind,
                autoHide: true);
            return;
        }

        string formattedText = OcrTextFormatter.Format(result);
        if (string.IsNullOrWhiteSpace(formattedText))
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.NoTextFoundMessage,
                OverlayTransientFeedbackKind.Info,
                autoHide: true);
            return;
        }

        bool copied = false;
        Exception? clipboardError = null;
        try
        {
            copied = CopyTextToClipboard?.Invoke(formattedText) ?? false;
        }
        catch (Exception ex)
        {
            clipboardError = ex;
        }

        if (!copied)
        {
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.ClipboardBusyMessage,
                OverlayTransientFeedbackKind.Warning,
                autoHide: true);
            if (clipboardError is not null)
            {
                OperationFailed?.Invoke(clipboardError);
            }

            return;
        }

        int charCount = SensitiveRedactionSummaryFormatter.CountExtractedCharacters(formattedText);
        OcrTextExtractedInfo extractedInfo = new(snapshotSelection, formattedText, charCount, result.LanguageTag);
        EndSessionInternal(
            confirmedSelection: null,
            outcome: SelectionOutcomeKind.CopyToClipboard,
            pickedColor: null,
            notifyCancelled: false,
            restorePreviousForeground: true,
            extractedOcrText: extractedInfo);
    }

    private void CancelActiveOcrOperation(bool clearFeedback)
    {
        unchecked
        {
            _ocrOperationGeneration++;
        }

        CancelAndDetachActiveOcrCts();

        if (_isOcrBusy)
        {
            _isOcrBusy = false;
            SyncOcrBusyStateAcrossOverlays();
        }

        if (clearFeedback)
        {
            HideTransientFeedbackAcrossOverlays();
        }
    }

    private void CancelOcrIfSelectionChanged(PixelRect previousSelection, SelectionPhase previousPhase)
    {
        if (_activeSession is null)
        {
            return;
        }

        if (_activeSession.Selection != previousSelection ||
            (previousPhase == SelectionPhase.Selected && _activeSession.Phase != SelectionPhase.Selected))
        {
            CancelActiveOcrOperation(clearFeedback: true);
        }
    }

    [MemberNotNullWhen(true, nameof(_activeSession))]
    private bool CanBeginOcrOperation()
    {
        return Volatile.Read(ref _disposed) == 0 &&
               _activeSession is not null &&
               _activeSession.Phase == SelectionPhase.Selected &&
               !_activeSession.Selection.IsEmpty &&
               !IsAnnotationEditingInProgress() &&
               !_isOcrBusy;
    }

    private bool IsAnnotationEditingInProgress()
    {
        return _activeAnnotations.IsEditingText ||
               _activeAnnotations.IsDrawing ||
               _activeAnnotations.IsClickPlacingLine ||
               _activeAnnotations.IsDraggingActiveHandle;
    }

    private bool IsOcrOperationStillValid(long generation, PixelRect snapshotSelection, CancellationToken token)
    {
        return Volatile.Read(ref _disposed) == 0 &&
               !token.IsCancellationRequested &&
               _ocrOperationGeneration == generation &&
               !IsAnnotationEditingInProgress() &&
               _activeSession is { Phase: SelectionPhase.Selected } session &&
               session.Selection == snapshotSelection;
    }

    private bool ReleaseOcrOperationIfMatching(long generation, CancellationTokenSource ownedCts)
    {
        _ = Interlocked.CompareExchange(ref _activeOcrCts, null, ownedCts);
        if (_ocrOperationGeneration != generation)
        {
            return false;
        }

        if (_isOcrBusy)
        {
            _isOcrBusy = false;
            SyncOcrBusyStateAcrossOverlays();
        }

        return true;
    }

    private void CancelAndDetachActiveOcrCts()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _activeOcrCts, null);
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

    private void SyncOcrBusyStateAcrossOverlays()
    {
        for (int i = 0; i < _overlayWindows.Count; i++)
        {
            _overlayWindows[i].SyncOcrToolbarBusyState();
        }
    }

    private void HideTransientFeedbackAcrossOverlays()
    {
        for (int i = 0; i < _overlayWindows.Count; i++)
        {
            _overlayWindows[i].HideTransientFeedback();
        }
    }

    private void ShowTransientFeedbackOnToolbarOwner(
        string message,
        OverlayTransientFeedbackKind kind,
        bool autoHide)
    {
        if (_activeSession is null || _activeSession.Phase != SelectionPhase.Selected || _activeSession.Selection.IsEmpty)
        {
            HideTransientFeedbackAcrossOverlays();
            return;
        }

        int toolbarOwnerIndex = ComputeToolbarOwnerIndex(_activeSession);
        for (int i = 0; i < _overlayWindows.Count; i++)
        {
            if (i == toolbarOwnerIndex)
            {
                _overlayWindows[i].ShowTransientFeedback(message, kind, _activeSession.Selection, autoHide);
            }
            else
            {
                _overlayWindows[i].HideTransientFeedback();
            }
        }
    }

    private async Task RunOnUiDispatcherAsync(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        try
        {
            await _dispatcher.InvokeAsync(action).Task.ConfigureAwait(false);
        }
        catch (TaskCanceledException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void ObserveOcrTask(Task task)
    {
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
                    _ = RunOnUiDispatcherAsync(() => OperationFailed?.Invoke(root));
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    internal static OcrImageInput CreateOcrImageInput(CapturedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (MemoryMarshal.TryGetArray(image.Pixels, out ArraySegment<byte> segment) &&
            segment.Array is not null &&
            segment.Offset == 0 &&
            segment.Count == segment.Array.Length)
        {
            return new OcrImageInput(image.Width, image.Height, image.Stride, segment.Array);
        }

        return new OcrImageInput(image.Width, image.Height, image.Stride, image.GetPixelBytes().ToArray());
    }
}
