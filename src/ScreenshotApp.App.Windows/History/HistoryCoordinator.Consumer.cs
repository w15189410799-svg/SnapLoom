using System.Threading.Channels;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.App.Windows.History;

public sealed partial class HistoryCoordinator
{
    private bool TryWriteCommand(HistoryWriteCommand command)
    {
        lock (_pipelineLock)
        {
            if (Volatile.Read(ref _stopRequested) != 0)
            {
                return false;
            }

            if (_channel is null)
            {
                BoundedChannelOptions options = new(ChannelCapacity)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.DropOldest
                };

                _channel = Channel.CreateBounded<HistoryWriteCommand>(options);
                ChannelReader<HistoryWriteCommand> reader = _channel.Reader;
                _consumerTask = Task.Run(() => ConsumeLoopAsync(reader));
            }

            return _channel.Writer.TryWrite(command);
        }
    }

    private async Task ConsumeLoopAsync(ChannelReader<HistoryWriteCommand> reader)
    {
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out HistoryWriteCommand? command))
                {
                    if (command.ClearGeneration != Volatile.Read(ref _clearGeneration))
                    {
                        continue;
                    }

                    try
                    {
                        ProcessCommand(command);
                    }
                    catch (Exception ex)
                    {
                        _errorHandler?.Invoke(ex);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _errorHandler?.Invoke(ex);
        }
    }

    private void ProcessCommand(HistoryWriteCommand command)
    {
        switch (command.Kind)
        {
            case HistoryWriteCommandKind.RecordCapture:
                ProcessRecordCapture(command);
                break;

            case HistoryWriteCommandKind.PinSecondaryDelivery:
                ProcessPinSecondaryDelivery(command);
                break;

            case HistoryWriteCommandKind.UpdateOcrText:
                ProcessUpdateOcrText(command);
                break;
        }
    }

    private void ProcessRecordCapture(HistoryWriteCommand command)
    {
        HistoryPreferences prefs = GetNormalizedPreferences();
        if (!prefs.Enabled || command.Image is null || command.PinBinding is { IsExcludedFromHistory: true })
        {
            if (!prefs.Enabled)
            {
                command.PinBinding?.MarkExcludedFromHistory();
            }

            return;
        }

        // 隐私硬堵漏 #1：PinToScreen 落盘前必须先对 InitialPinAnnotations 执行 RenderLocal 烘焙脱敏/标注，严禁落盘裸图。
        CapturedImage imageToPersist = command.Image;
        byte[] pngBytes;
        if (command.LocalAnnotations is { Count: > 0 } localAnnotations)
        {
            imageToPersist = AnnotationRenderer.RenderLocal(command.Image, localAnnotations);
            pngBytes = ImageCodec.EncodePng(imageToPersist);
        }
        else
        {
            pngBytes = command.PreEncodedPngBytes is { Length: > 0 } preEncoded
                ? preEncoded
                : ImageCodec.EncodePng(imageToPersist);
        }

        BeforeStoreWriteHookForTesting?.Invoke();

        int redactionCount = Math.Max(command.RedactionCount, CountMosaicAnnotations(command.LocalAnnotations));
        HistoryStoreWriteRequest writeRequest = new(
            PngBytes: pngBytes,
            Width: imageToPersist.Width,
            Height: imageToPersist.Height,
            DeliveryKinds: command.DeliveryKinds,
            SourceWindowTitle: command.SourceWindowTitle,
            SourceProcessName: command.SourceProcessName,
            IsRedacted: redactionCount > 0,
            RedactionCount: redactionCount,
            CapturedAtUtc: command.EnqueuedAtUtc);

        HistoryStoreWriteResult? result = null;
        lock (_clearStoreGate)
        {
            if (command.ClearGeneration != Volatile.Read(ref _clearGeneration) ||
                command.PinBinding is { IsExcludedFromHistory: true })
            {
                return;
            }

            result = _store.RecordCapture(writeRequest, HistoryRetentionLimits.FromPreferences(prefs));
            if (result.Succeeded && result.Entry is { } entry)
            {
                command.PinBinding?.RecordPersisted(entry.Id, entry.Sha256Hex);
            }
        }

        if (result is { Succeeded: true, Entry: not null })
        {
            NotifyFirstCaptureIfNeeded(prefs, result);
            _stateChanged?.Invoke();
        }
    }

    private void ProcessPinSecondaryDelivery(HistoryWriteCommand command)
    {
        HistoryPreferences prefs = GetNormalizedPreferences();
        if (!prefs.Enabled || command.Image is null || command.PinBinding is { IsExcludedFromHistory: true })
        {
            return;
        }

        byte[] pngBytes = command.PreEncodedPngBytes is { Length: > 0 } preEncoded
            ? preEncoded
            : ImageCodec.EncodePng(command.Image);
        string newSha256 = DiskHistoryStore.ComputeSha256Hex(pngBytes);
        HistoryRetentionLimits limits = HistoryRetentionLimits.FromPreferences(prefs);

        BeforeStoreWriteHookForTesting?.Invoke();

        HistoryStoreWriteResult? fallbackResult = null;
        lock (_clearStoreGate)
        {
            if (command.ClearGeneration != Volatile.Read(ref _clearGeneration) ||
                command.PinBinding is { IsExcludedFromHistory: true })
            {
                return;
            }

            if (command.PinBinding is { } binding && binding.TryGetPersistedState(out string entryId, out string lastSha256))
            {
                if (string.Equals(newSha256, lastSha256, StringComparison.OrdinalIgnoreCase))
                {
                    if (_store.TouchEntryDelivery(entryId, command.DeliveryKinds, command.EnqueuedAtUtc))
                    {
                        _stateChanged?.Invoke();
                        return;
                    }
                }
                else
                {
                    HistoryReplaceImageResult replaceResult = _store.ReplaceEntryImage(
                        entryId,
                        pngBytes,
                        command.Image.Width,
                        command.Image.Height,
                        additionalDeliveryKinds: command.DeliveryKinds,
                        isRedacted: command.RedactionCount > 0 ? true : null,
                        redactionCount: command.RedactionCount,
                        updatedAtUtc: command.EnqueuedAtUtc,
                        limits: limits);
                    if (replaceResult.Succeeded && replaceResult.Entry is { } replaced)
                    {
                        binding.UpdatePersistedHash(replaced.Sha256Hex);
                        _stateChanged?.Invoke();
                        return;
                    }
                }
            }

            if (command.WasPausedAtEnqueue)
            {
                return;
            }

            HistoryPrivacyDecision decision = HistoryPrivacyFilter.Evaluate(
                command.SourceWindowTitle,
                command.SourceProcessName,
                prefs);
            if (decision.ShouldSkip)
            {
                return;
            }

            HistoryStoreWriteRequest fallbackRequest = new(
                PngBytes: pngBytes,
                Width: command.Image.Width,
                Height: command.Image.Height,
                DeliveryKinds: command.DeliveryKinds,
                SourceWindowTitle: decision.SanitizedWindowTitle,
                SourceProcessName: decision.NormalizedProcessName,
                IsRedacted: command.RedactionCount > 0,
                RedactionCount: Math.Max(0, command.RedactionCount),
                CapturedAtUtc: command.EnqueuedAtUtc);

            fallbackResult = _store.RecordCapture(fallbackRequest, limits);
            if (fallbackResult.Succeeded && fallbackResult.Entry is { } entry)
            {
                command.PinBinding?.RecordPersisted(entry.Id, entry.Sha256Hex);
            }
        }

        if (fallbackResult is { Succeeded: true, Entry: not null })
        {
            NotifyFirstCaptureIfNeeded(prefs, fallbackResult);
            _stateChanged?.Invoke();
        }
    }

    private void ProcessUpdateOcrText(HistoryWriteCommand command)
    {
        if (!GetNormalizedPreferences().Enabled || command.PinBinding is { IsExcludedFromHistory: true })
        {
            return;
        }

        BeforeStoreWriteHookForTesting?.Invoke();

        lock (_clearStoreGate)
        {
            if (command.ClearGeneration != Volatile.Read(ref _clearGeneration) ||
                command.PinBinding is { IsExcludedFromHistory: true })
            {
                return;
            }

            string? entryId = !string.IsNullOrEmpty(command.TargetEntryId)
                ? command.TargetEntryId
                : command.PinBinding?.EntryId;
            if (string.IsNullOrEmpty(entryId))
            {
                return;
            }

            HistoryEntry? updated = _store.UpdateOcrText(entryId, command.OcrText);
            if (updated is not null)
            {
                _stateChanged?.Invoke();
            }
        }
    }

    private void NotifyFirstCaptureIfNeeded(HistoryPreferences prefs, HistoryStoreWriteResult result)
    {
        if (prefs.HasShownFirstCaptureNotice ||
            result.Deduplicated ||
            result.Entry is null ||
            _onFirstCaptureStored is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _firstCaptureNoticeFired, 1) == 0)
        {
            _onFirstCaptureStored(result.Entry);
        }
    }

    private static int CountMosaicAnnotations(IReadOnlyList<AnnotationItem>? annotations)
    {
        if (annotations is null || annotations.Count == 0)
        {
            return 0;
        }

        int count = 0;
        for (int i = 0; i < annotations.Count; i++)
        {
            if (annotations[i].Tool == AnnotationTool.Mosaic)
            {
                count++;
            }
        }

        return count;
    }
}
