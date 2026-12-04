using System.Runtime.InteropServices;
using System.Windows;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图窗一键离线取字（OCR Copy）异步编排、防重入守卫与关窗取消清理（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    private static readonly TimeSpan OcrResultBadgeDuration = TimeSpan.FromMilliseconds(1800);

    private CancellationTokenSource? _ocrCts;
    private bool _isExtractingText;
    private bool _isClosed;

    internal bool IsExtractingText => _isExtractingText;

    internal bool IsClosed => _isClosed;

    internal bool CanExtractText =>
        _callbacks?.RecognizeText is not null &&
        _callbacks?.CopyText is not null;

    internal void StartExtractText()
    {
        Task task = ExtractTextAsync();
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

    internal async Task ExtractTextAsync()
    {
        if (_isClosed || _isExtractingText || !CanExtractText)
        {
            return;
        }

        Func<OcrImageInput, CancellationToken, Task<OcrRecognitionResult>> recognizeText = _callbacks!.RecognizeText!;
        Func<string, bool> copyText = _callbacks.CopyText!;

        OcrImageInput input;
        try
        {
            input = CreateOcrImageInputFromPinImage();
        }
        catch (Exception ex)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.PinFailedBadge, OcrResultBadgeDuration);
            _callbacks.OperationFailed?.Invoke(ex);
            return;
        }

        CancelAndDetachOcrCts();
        CancellationTokenSource cts = new();
        _ocrCts = cts;
        CancellationToken token = cts.Token;

        _isExtractingText = true;
        SyncExtractTextMenuItemState();
        ShowStatusBadge(SensitiveRedactionSummaryFormatter.PinRecognizingBadge, autoHide: false);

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
                // 窗口关闭时取消属于正常生命周期，静默丢弃。
            }
            catch (Exception ex)
            {
                error = ex;
            }

            await RunOnPinDispatcherAsync(() => CompleteExtractTextOnUiThread(cts, copyText, result, error, token))
                .ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.CompareExchange(ref _ocrCts, null, cts);
            cts.Dispose();
        }
    }

    private void CompleteExtractTextOnUiThread(
        CancellationTokenSource ownedCts,
        Func<string, bool> copyText,
        OcrRecognitionResult? result,
        Exception? error,
        CancellationToken token)
    {
        bool stillActive = ReferenceEquals(Interlocked.CompareExchange(ref _ocrCts, null, ownedCts), ownedCts);
        if (stillActive)
        {
            _isExtractingText = false;
        }

        // 窗口已关闭或已取消时必须严格静默丢弃：绝不写剪贴板、绝不碰 UI、绝不抛异常。
        if (_isClosed || token.IsCancellationRequested || !stillActive)
        {
            return;
        }

        SyncExtractTextMenuItemState();

        if (error is not null)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.PinFailedBadge, OcrResultBadgeDuration);
            _callbacks?.OperationFailed?.Invoke(error);
            return;
        }

        if (result is null || result.Status != OcrStatus.Success)
        {
            OcrStatus status = result?.Status ?? OcrStatus.Failed;
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.FormatPinOcrStatusFailure(status), OcrResultBadgeDuration);
            if (result is { Status: OcrStatus.NoTextFound })
            {
                _callbacks?.OcrCompleted?.Invoke(result);
            }

            return;
        }

        string formattedText = OcrTextFormatter.Format(result);
        if (string.IsNullOrWhiteSpace(formattedText))
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.PinNoTextBadge, OcrResultBadgeDuration);
            _callbacks?.OcrCompleted?.Invoke(result);
            return;
        }

        bool copied = false;
        Exception? clipboardError = null;
        try
        {
            copied = copyText(formattedText);
        }
        catch (Exception ex)
        {
            clipboardError = ex;
        }

        if (!copied)
        {
            ShowStatusBadge(SensitiveRedactionSummaryFormatter.PinClipboardBusyBadge, OcrResultBadgeDuration);
            if (clipboardError is not null)
            {
                _callbacks?.OperationFailed?.Invoke(clipboardError);
            }

            return;
        }

        int charCount = SensitiveRedactionSummaryFormatter.CountExtractedCharacters(formattedText);
        ShowStatusBadge(SensitiveRedactionSummaryFormatter.FormatPinTextCopiedBadge(charCount), OcrResultBadgeDuration);
        _callbacks?.OcrCompleted?.Invoke(result);
        _callbacks?.ActiveTextExtracted?.Invoke(this, formattedText);
    }

    private void SyncExtractTextMenuItemState()
    {
        ExtractTextMenuItem.IsEnabled = CanExtractText && !_isExtractingText;
    }

    private void CancelInFlightOcrForImageChange()
    {
        if (!_isExtractingText && _ocrCts is null)
        {
            return;
        }

        _isExtractingText = false;
        CancelAndDetachOcrCts();
        HideStatusBadge();
        SyncExtractTextMenuItemState();
    }

    private void CancelOcrOnClose()
    {
        _isClosed = true;
        _isExtractingText = false;
        CancelAndDetachOcrCts();
    }

    private void CancelAndDetachOcrCts()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _ocrCts, null);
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

    private OcrImageInput CreateOcrImageInputFromPinImage()
    {
        return CreateOcrImageInputFromImage(GetCompositeImageForOutput());
    }

    private static OcrImageInput CreateOcrImageInputFromImage(CapturedImage image)
    {
        if (MemoryMarshal.TryGetArray(image.Pixels, out ArraySegment<byte> segment) &&
            segment.Array is not null &&
            segment.Offset == 0 &&
            segment.Count == segment.Array.Length)
        {
            return new OcrImageInput(image.Width, image.Height, image.Stride, segment.Array);
        }

        return new OcrImageInput(image.Width, image.Height, image.Stride, image.GetPixelBytes().ToArray());
    }

    private async Task RunOnPinDispatcherAsync(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        try
        {
            await Dispatcher.InvokeAsync(action).Task.ConfigureAwait(false);
        }
        catch (TaskCanceledException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnExtractTextMenuItemClick(object sender, RoutedEventArgs e)
    {
        StartExtractText();
    }
}
