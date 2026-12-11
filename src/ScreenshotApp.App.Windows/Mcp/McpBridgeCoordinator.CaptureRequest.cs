using System.Diagnostics;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Mcp;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Mcp;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Mcp;

public sealed partial class McpBridgeCoordinator
{
    private const string DoNotAutoRetrySuffix = "未经用户再次同意请勿自动重试。";

    private async Task<McpIpcFrame> HandleRequestUserCaptureAsync(byte[] payload, CancellationToken cancellationToken)
    {
        McpRequestUserCaptureRequest request = McpIpcProtocol.DeserializeJson<McpRequestUserCaptureRequest>(payload);
        string requestId = string.IsNullOrWhiteSpace(request.RequestId) ? Guid.NewGuid().ToString("N") : request.RequestId.Trim();
        string clientName = McpCaptureGuard.SanitizeClientName(request.ClientName);
        McpPreferences preferences = (_preferencesProvider() ?? new McpPreferences()).Normalize();

        if (!preferences.Enabled || !preferences.AllowCaptureRequests)
        {
            RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.Disabled, "Capture requests disabled");
            return CreateCaptureStatusFrame(
                McpCaptureRequestStatuses.Disabled,
                $"SnapLoom 未启用「允许 AI 发起截屏请求」开关。{DoNotAutoRetrySuffix}");
        }

        if (_isCaptureBusyProvider())
        {
            RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.Busy, "Active capture session");
            return CreateCaptureStatusFrame(
                McpCaptureRequestStatuses.Busy,
                $"SnapLoom 当前正在进行截屏或长截图会话。{DoNotAutoRetrySuffix}");
        }

        McpCaptureAcquireResult acquire = _guard.TryBeginRequest(requestId);
        if (acquire.Status == McpCaptureAcquireStatus.Busy)
        {
            RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.Busy, "Concurrent MCP request");
            return CreateCaptureStatusFrame(
                McpCaptureRequestStatuses.Busy,
                $"已有另一条截屏请求正在等待用户确认。{DoNotAutoRetrySuffix}");
        }

        if (acquire.Status == McpCaptureAcquireStatus.RateLimited)
        {
            string reasonSummary = acquire.IsSilenced ? "Silenced" : "Cooldown";
            RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.RateLimited, $"{reasonSummary} ({acquire.RetryAfterSeconds}s)");
            string msg = acquire.IsSilenced
                ? $"用户已开启或触发 5 分钟静默保护（剩余约 {acquire.RetryAfterSeconds} 秒）。{DoNotAutoRetrySuffix}"
                : $"截屏请求处于冷却期（剩余约 {acquire.RetryAfterSeconds} 秒）。{DoNotAutoRetrySuffix}";
            return CreateCaptureStatusFrame(McpCaptureRequestStatuses.RateLimited, msg, acquire.RetryAfterSeconds);
        }

        int timeoutSeconds = Math.Clamp(
            request.TimeoutSeconds > 0 ? request.TimeoutSeconds : preferences.DefaultCaptureTimeoutSeconds,
            McpPreferences.MinCaptureTimeoutSeconds,
            McpPreferences.MaxCaptureTimeoutSeconds);

        using CancellationTokenSource manualCancelCts = new();
        using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(timeoutSeconds), _timeProvider);
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            manualCancelCts.Token,
            timeoutCts.Token);

        RegisterActiveCancelCts(requestId, manualCancelCts);
        bool guardCompleted = false;

        try
        {
            McpCapturePromptRequest promptRequest = new(
                RequestId: requestId,
                ClientName: clientName,
                Reason: McpCaptureGuard.SanitizeReason(request.Reason),
                TimeoutSeconds: timeoutSeconds);

            McpCapturePromptDecision decision;
            try
            {
                decision = await _promptPresenter(promptRequest, linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                decision = McpCapturePromptDecision.Cancelled;
            }

            if (decision == McpCapturePromptDecision.Cancelled &&
                timeoutCts.IsCancellationRequested &&
                !manualCancelCts.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                decision = McpCapturePromptDecision.TimedOut;
            }

            switch (decision)
            {
                case McpCapturePromptDecision.Cancelled:
                    CompleteGuard(requestId, McpCaptureCompletionKind.UserCancelled, ref guardCompleted);
                    RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.UserCancelled, "Prompt cancelled");
                    return CreateCaptureStatusFrame(McpCaptureRequestStatuses.UserCancelled, $"截屏请求已被取消。{DoNotAutoRetrySuffix}");

                case McpCapturePromptDecision.TimedOut:
                    CompleteGuard(requestId, McpCaptureCompletionKind.Timeout, ref guardCompleted);
                    RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.Timeout, "Prompt timed out");
                    return CreateCaptureStatusFrame(McpCaptureRequestStatuses.Timeout, $"等待用户确认截屏超时（{timeoutSeconds} 秒）。{DoNotAutoRetrySuffix}");

                case McpCapturePromptDecision.Declined:
                    CompleteGuard(requestId, McpCaptureCompletionKind.UserDeclined, ref guardCompleted);
                    RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.UserDeclined, "User declined");
                    return CreateCaptureStatusFrame(McpCaptureRequestStatuses.UserDeclined, $"用户拒绝了本次截屏请求。{DoNotAutoRetrySuffix}");

                case McpCapturePromptDecision.SilencedFiveMinutes:
                    CompleteGuard(requestId, McpCaptureCompletionKind.UserSilencedFiveMinutes, ref guardCompleted);
                    RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.UserDeclined, "User silenced 5m");
                    return CreateCaptureStatusFrame(
                        McpCaptureRequestStatuses.UserDeclined,
                        $"用户拒绝了本次截屏请求，并开启 5 分钟静默。{DoNotAutoRetrySuffix}",
                        retryAfterSeconds: (int)McpCaptureGuard.CircuitBreakerSilenceDuration.TotalSeconds);
            }

            if (_isCaptureBusyProvider())
            {
                CompleteGuard(requestId, McpCaptureCompletionKind.AbortedWithoutCooldown, ref guardCompleted);
                RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.Busy, "Capture session became busy");
                return CreateCaptureStatusFrame(McpCaptureRequestStatuses.Busy, $"SnapLoom 当前正在进行其他截屏会话。{DoNotAutoRetrySuffix}");
            }

            McpInteractiveCaptureOutcome outcome;
            try
            {
                outcome = await _interactiveCaptureRunner(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                outcome = new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled);
            }

            if (outcome.Status == McpInteractiveCaptureStatus.Cancelled &&
                timeoutCts.IsCancellationRequested &&
                !manualCancelCts.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                outcome = new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.TimedOut);
            }

            if (outcome.Status == McpInteractiveCaptureStatus.Busy)
            {
                CompleteGuard(requestId, McpCaptureCompletionKind.AbortedWithoutCooldown, ref guardCompleted);
                RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.Busy, "Overlay busy");
                return CreateCaptureStatusFrame(McpCaptureRequestStatuses.Busy, $"SnapLoom 截屏会话忙碌。{DoNotAutoRetrySuffix}");
            }

            if (outcome.Status == McpInteractiveCaptureStatus.TimedOut)
            {
                CompleteGuard(requestId, McpCaptureCompletionKind.Timeout, ref guardCompleted);
                RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.Timeout, "Capture timed out");
                return CreateCaptureStatusFrame(McpCaptureRequestStatuses.Timeout, $"用户框选截屏超时。{DoNotAutoRetrySuffix}");
            }

            if (outcome.Status != McpInteractiveCaptureStatus.Captured || outcome.Image is null)
            {
                CompleteGuard(requestId, McpCaptureCompletionKind.UserCancelled, ref guardCompleted);
                RecordAuditAndNotify(clientName, "request_user_capture", McpCaptureRequestStatuses.UserCancelled, "Capture cancelled");
                return CreateCaptureStatusFrame(McpCaptureRequestStatuses.UserCancelled, $"用户取消了框选截屏。{DoNotAutoRetrySuffix}");
            }

            McpStagedCaptureMetadata metadata = PersistExplicitlyConfirmedCapture(
                outcome.Image,
                outcome.SourceWindowTitle,
                outcome.SourceProcessName,
                outcome.RedactionCount);
            _stagingQueue.MarkFilesDelivered([metadata.FilePath]);

            McpInlineImagePayload? inlineImage = null;
            string imageDelivery = "path_only";
            if (request.IncludeImage)
            {
                McpEncodedImage encoded = McpImageEncoder.Encode(outcome.Image, request.MaxEdge);
                inlineImage = new McpInlineImagePayload(
                    encoded.MimeType,
                    encoded.ToBase64(),
                    encoded.Width,
                    encoded.Height,
                    encoded.Bytes.Length);
                imageDelivery = "inline_base64";
            }

            string? ocrText = null;
            string ocrStatus = "skipped";
            if (request.IncludeOcr)
            {
                (ocrText, ocrStatus) = await TryRunOcrAsync(outcome.Image, cancellationToken).ConfigureAwait(false);
            }

            CompleteGuard(requestId, McpCaptureCompletionKind.Captured, ref guardCompleted);
            RecordAuditAndNotify(
                clientName,
                "request_user_capture",
                McpCaptureRequestStatuses.Captured,
                $"{metadata.Width}x{metadata.Height} img={request.IncludeImage} ocr={request.IncludeOcr}");

            return McpIpcProtocol.CreateJsonFrame(
                McpIpcMessageType.RequestUserCaptureResponse,
                new McpRequestUserCaptureResponse(
                    Status: McpCaptureRequestStatuses.Captured,
                    Message: "Capture completed by user.",
                    Capture: metadata,
                    OcrText: ocrText,
                    OcrStatus: ocrStatus,
                    ImageDelivery: imageDelivery,
                    Image: inlineImage));
        }
        finally
        {
            ClearActiveCancelCts(requestId, manualCancelCts);
            if (!guardCompleted)
            {
                _guard.CompleteRequest(requestId, McpCaptureCompletionKind.AbortedWithoutCooldown);
            }
        }
    }

    private McpIpcFrame HandleCancelCapture(ReadOnlySpan<byte> payload)
    {
        McpCancelCaptureRequest request = McpIpcProtocol.DeserializeJson<McpCancelCaptureRequest>(payload);
        bool cancelled = CancelActiveCaptureRequestInternal(request.RequestId);
        return McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.CancelCaptureResponse,
            new McpCancelCaptureResponse(cancelled));
    }

    private bool CancelActiveCaptureRequestInternal(string? requestId)
    {
        CancellationTokenSource? ctsToCancel = null;
        lock (_activeCancelLock)
        {
            if (_activeCaptureCancelCts is null)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(requestId) &&
                !string.Equals(_activeCaptureRequestId, requestId.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            ctsToCancel = _activeCaptureCancelCts;
        }

        try
        {
            ctsToCancel.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private void RegisterActiveCancelCts(string requestId, CancellationTokenSource cts)
    {
        lock (_activeCancelLock)
        {
            _activeCaptureRequestId = requestId;
            _activeCaptureCancelCts = cts;
        }
    }

    private void ClearActiveCancelCts(string requestId, CancellationTokenSource cts)
    {
        lock (_activeCancelLock)
        {
            if (ReferenceEquals(_activeCaptureCancelCts, cts) &&
                string.Equals(_activeCaptureRequestId, requestId, StringComparison.Ordinal))
            {
                _activeCaptureRequestId = null;
                _activeCaptureCancelCts = null;
            }
        }
    }

    private void CompleteGuard(string requestId, McpCaptureCompletionKind kind, ref bool completed)
    {
        if (!completed)
        {
            completed = true;
            _guard.CompleteRequest(requestId, kind);
        }
    }

    private McpStagedCaptureMetadata PersistExplicitlyConfirmedCapture(
        CapturedImage image,
        string sourceWindowTitle,
        string sourceProcessName,
        int redactionCount)
    {
        string sanitizedWindow = McpCaptureGuard.SanitizeSingleLine(sourceWindowTitle, 160);
        int safeRedactionCount = Math.Max(0, redactionCount);

        if (_stagingQueue.TryEnqueue(image, out StagingQueueItem? stagedItem) && stagedItem is not null)
        {
            RecordStagedCaptureMetadata(stagedItem.Id, sanitizedWindow, safeRedactionCount);
            CaptureEnqueuedToStaging?.Invoke(stagedItem.Id, sourceWindowTitle, sourceProcessName, safeRedactionCount);
            return BuildMetadataForQueueItem(stagedItem);
        }

        Guid captureId = Guid.NewGuid();
        DateTimeOffset capturedAt = _timeProvider.GetUtcNow();
        long sequence = Interlocked.Increment(ref _overflowSequence);
        byte[] pngBytes = ImageCodec.EncodePng(image);
        string filePath = _imageStore.SavePng(pngBytes, capturedAt, sequence, captureId);

        McpStagedCaptureMetadata overflowMeta = new(
            Id: captureId.ToString("D"),
            FilePath: filePath,
            Width: image.Width,
            Height: image.Height,
            CapturedAt: capturedAt,
            SourceWindow: sanitizedWindow,
            Redacted: safeRedactionCount > 0,
            RedactionCount: safeRedactionCount);

        lock (_metadataLock)
        {
            _mcpDeliveredOverflow.Add(overflowMeta);
            if (_mcpDeliveredOverflow.Count > MaxOverflowDeliveredEntries)
            {
                _mcpDeliveredOverflow.RemoveAt(0);
            }
        }

        return overflowMeta;
    }

    private bool TryResolveCaptureMetadata(
        string? rawId,
        out McpStagedCaptureMetadata? metadata,
        out string? errorMessage)
    {
        metadata = null;
        errorMessage = null;

        IReadOnlyList<StagingQueueItem> queueSnapshot = _stagingQueue.GetItemsSnapshot();
        List<McpStagedCaptureMetadata> candidates = new(queueSnapshot.Count);
        for (int i = 0; i < queueSnapshot.Count; i++)
        {
            StagingQueueItem item = queueSnapshot[i];
            if (_imageStore.Exists(item.FilePath))
            {
                candidates.Add(BuildMetadataForQueueItem(item));
            }
        }

        lock (_metadataLock)
        {
            for (int i = 0; i < _mcpDeliveredOverflow.Count; i++)
            {
                McpStagedCaptureMetadata overflow = _mcpDeliveredOverflow[i];
                if (_imageStore.Exists(overflow.FilePath))
                {
                    candidates.Add(overflow);
                }
            }
        }

        if (candidates.Count == 0)
        {
            errorMessage = "There are no staged captures available in SnapLoom.";
            return false;
        }

        string query = string.IsNullOrWhiteSpace(rawId) ? "latest" : rawId.Trim();
        if (string.Equals(query, "latest", StringComparison.OrdinalIgnoreCase))
        {
            McpStagedCaptureMetadata latest = candidates[0];
            for (int i = 1; i < candidates.Count; i++)
            {
                if (candidates[i].CapturedAt >= latest.CapturedAt)
                {
                    latest = candidates[i];
                }
            }

            metadata = latest;
            return true;
        }

        if (Guid.TryParse(query, out Guid exactGuid))
        {
            string exactCanonical = exactGuid.ToString("D");
            for (int i = 0; i < candidates.Count; i++)
            {
                if (string.Equals(candidates[i].Id, exactCanonical, StringComparison.OrdinalIgnoreCase))
                {
                    metadata = candidates[i];
                    return true;
                }
            }

            errorMessage = $"Staged capture '{query}' was not found.";
            return false;
        }

        string normalizedPrefix = query.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        if (normalizedPrefix.Length < 4)
        {
            errorMessage = "Capture ID prefix must be at least 4 characters (or 'latest').";
            return false;
        }

        McpStagedCaptureMetadata? prefixMatch = null;
        for (int i = 0; i < candidates.Count; i++)
        {
            string compactId = candidates[i].Id.Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
            if (compactId.StartsWith(normalizedPrefix, StringComparison.Ordinal))
            {
                if (prefixMatch is not null)
                {
                    errorMessage = $"Capture ID prefix '{query}' matched multiple staged captures; provide a longer ID.";
                    return false;
                }

                prefixMatch = candidates[i];
            }
        }

        if (prefixMatch is null)
        {
            errorMessage = $"Staged capture '{query}' was not found.";
            return false;
        }

        metadata = prefixMatch;
        return true;
    }

    private McpStagedCaptureMetadata BuildMetadataForQueueItem(StagingQueueItem item)
    {
        McpStagedCaptureExtraMetadata extra;
        lock (_metadataLock)
        {
            extra = _queueMetadata.TryGetValue(item.Id, out McpStagedCaptureExtraMetadata? found)
                ? found
                : McpStagedCaptureExtraMetadata.Empty;
        }

        return new McpStagedCaptureMetadata(
            Id: item.Id.ToString("D"),
            FilePath: item.FilePath,
            Width: item.Width,
            Height: item.Height,
            CapturedAt: item.CapturedAt,
            SourceWindow: extra.SourceWindow,
            Redacted: extra.Redacted,
            RedactionCount: extra.RedactionCount);
    }

    private async Task<(string Text, string Status)> TryRunOcrFromEncodedBytesAsync(
        byte[] pngBytes,
        CancellationToken cancellationToken)
    {
        if (_ocrService is null)
        {
            return (string.Empty, "unavailable");
        }

        CapturedImage? decoded = ImageCodec.DecodePng(pngBytes);
        if (decoded is null)
        {
            return (string.Empty, "failed");
        }

        return await TryRunOcrAsync(decoded, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(string Text, string Status)> TryRunOcrAsync(
        CapturedImage image,
        CancellationToken cancellationToken)
    {
        if (_ocrService is null)
        {
            return (string.Empty, "unavailable");
        }

        try
        {
            OcrImageInput input = new(image.Width, image.Height, image.Stride, image.GetPixelBytes().ToArray());
            OcrRecognitionResult result = await _ocrService.RecognizeAsync(input, cancellationToken).ConfigureAwait(false);
            if (result.Status != OcrStatus.Success)
            {
                return (string.Empty, result.Status.ToString().ToLowerInvariant());
            }

            return (OcrTextFormatter.Format(result), "ok");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[McpBridge] Lazy OCR degraded gracefully: {ex.Message}");
            return (string.Empty, "failed");
        }
    }

    private static McpIpcFrame CreateCaptureStatusFrame(string status, string message, int? retryAfterSeconds = null)
    {
        return McpIpcProtocol.CreateJsonFrame(
            McpIpcMessageType.RequestUserCaptureResponse,
            new McpRequestUserCaptureResponse(
                Status: status,
                Message: message,
                RetryAfterSeconds: retryAfterSeconds,
                ImageDelivery: "none"));
    }
}
