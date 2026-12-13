using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using ScreenshotApp.App.Windows.Mcp;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Queue;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Mcp;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows;

/// <summary>
/// 轻量本地 MCP 桥接的生命周期装配、按需二段确认胶囊与交互截屏编排（从 App.xaml.cs 按职责拆分）。
/// </summary>
public partial class App
{
    private readonly object _mcpCaptureSessionLock = new();
    private McpBridgeCoordinator? _mcpBridgeCoordinator;
    private IMonitorService? _mcpMonitorService;
    private TaskCompletionSource<McpInteractiveCaptureOutcome>? _pendingMcpCaptureTcs;

    private void InitializeMcpSubsystem(
        DiskQueueImageStore queueStore,
        StagingQueueController stagingQueue,
        IMonitorService monitorService)
    {
        ArgumentNullException.ThrowIfNull(queueStore);
        ArgumentNullException.ThrowIfNull(stagingQueue);
        ArgumentNullException.ThrowIfNull(monitorService);

        _mcpMonitorService = monitorService;
        _mcpBridgeCoordinator = new McpBridgeCoordinator(
            preferencesProvider: () => _appConfig.Mcp,
            stagingQueue: stagingQueue,
            imageStore: queueStore,
            serverFactory: () => new Win32McpPipeServer(errorHandler: HandleBackgroundCallbackError),
            isCaptureBusyProvider: IsActiveCaptureOrScrollingSession,
            promptPresenter: PresentMcpCapturePromptAsync,
            interactiveCaptureRunner: RunMcpInteractiveCaptureAsync,
            ocrService: _ocrService);
        _mcpBridgeCoordinator.CaptureEnqueuedToStaging += OnMcpCaptureEnqueuedToStaging;

        try
        {
            _mcpBridgeCoordinator.SyncPreferences(_appConfig.Mcp);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
            Debug.WriteLine($"[MCP] Failed to start local MCP pipe server: {ex.Message}");
        }
    }

    private void DisposeMcpSubsystem()
    {
        CompletePendingMcpCaptureIfAny(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled));
        if (_mcpBridgeCoordinator is not null)
        {
            _mcpBridgeCoordinator.CaptureEnqueuedToStaging -= OnMcpCaptureEnqueuedToStaging;
            _mcpBridgeCoordinator.Dispose();
            _mcpBridgeCoordinator = null;
        }

        _mcpMonitorService = null;
    }

    private void OnMcpCaptureEnqueuedToStaging(
        Guid itemId,
        string sourceWindowTitle,
        string sourceProcessName,
        int redactionCount)
    {
        RecordQueueItemHistoryMetadata(itemId, sourceWindowTitle, sourceProcessName, redactionCount);
    }

    internal void ApplyMcpPreferences(McpPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        PersistConfigMutation(config => config with
        {
            Mcp = preferences.Normalize()
        });

        try
        {
            _mcpBridgeCoordinator?.SyncPreferences(_appConfig.Mcp);
        }
        catch (Exception ex)
        {
            HandleBackgroundCallbackError(ex);
        }
        finally
        {
            NotifySettingsWindowStateChanged();
        }
    }

    internal static string ResolveMcpBridgeExecutablePath()
    {
        return Path.Combine(AppContext.BaseDirectory, "mcp", "SnapLoom.Mcp.exe");
    }

    private void ClearMcpSilenceFromSettings()
    {
        _mcpBridgeCoordinator?.ClearSilence();
        NotifySettingsWindowStateChanged();
    }

    private void ClearMcpAuditFromSettings()
    {
        _mcpBridgeCoordinator?.ClearAudit();
        NotifySettingsWindowStateChanged();
    }

    private bool TryConsumeMcpRequestedCapture(SelectionCompletedInfo args, out bool consumedByMcp)
    {
        consumedByMcp = false;
        TaskCompletionSource<McpInteractiveCaptureOutcome>? pending = TakePendingMcpCaptureTcs();
        if (pending is null)
        {
            return false;
        }

        CapturedImage deliveryImage = ResolveMcpDeliveryImage(args);
        _ = pending.TrySetResult(new McpInteractiveCaptureOutcome(
            Status: McpInteractiveCaptureStatus.Captured,
            Image: deliveryImage,
            SourceWindowTitle: args.SourceWindowTitle,
            RedactionCount: args.RedactionCount,
            SourceProcessName: args.SourceProcessName));

        consumedByMcp = args.Outcome is SelectionOutcomeKind.CopyToClipboard or SelectionOutcomeKind.EnqueueToStaging;
        return true;
    }

    internal static CapturedImage ResolveMcpDeliveryImage(SelectionCompletedInfo args)
    {
        ArgumentNullException.ThrowIfNull(args);

        // PinToScreen 保留原图 + 矢量标注供活贴图二次编辑；交付给 MCP 前必须独立烘焙脱敏与标注，严禁泄露裸图。
        if (args.InitialPinAnnotations is { Count: > 0 } localAnnotations)
        {
            return AnnotationRenderer.RenderLocal(args.Image, localAnnotations);
        }

        return args.Image;
    }

    private void OnMcpOverlaySessionCancelled()
    {
        CompletePendingMcpCaptureIfAny(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled));
    }

    private void OnMcpOverlaySessionEnded()
    {
        CompletePendingMcpCaptureIfAny(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled));
    }

    private Task<McpCapturePromptDecision> PresentMcpCapturePromptAsync(
        McpCapturePromptRequest request,
        CancellationToken cancellationToken)
    {
        return PresentMcpCapturePromptOnDispatcherAsync(
            Dispatcher,
            request,
            ComputeMcpCapsulePhysicalBounds,
            actual => ComputeMcpCapsulePhysicalBounds(actual.Width, actual.Height),
            Win32WindowHelper.FlushDwmComposition,
            cancellationToken);
    }

    internal static async Task<McpCapturePromptDecision> PresentMcpCapturePromptOnDispatcherAsync(
        Dispatcher dispatcher,
        McpCapturePromptRequest request,
        Func<McpCaptureRequestWindow, PixelRect> initialBoundsResolver,
        Func<PixelRect, PixelRect> alignActualBounds,
        Action flushDwmComposition,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(initialBoundsResolver);
        ArgumentNullException.ThrowIfNull(alignActualBounds);
        ArgumentNullException.ThrowIfNull(flushDwmComposition);

        if (cancellationToken.IsCancellationRequested)
        {
            return McpCapturePromptDecision.Cancelled;
        }

        McpCaptureRequestWindow? window = null;
        CancellationTokenRegistration cancelReg = default;
        try
        {
            (window, cancelReg) = await dispatcher.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return ((McpCaptureRequestWindow?)null, default(CancellationTokenRegistration));
                }

                McpCaptureRequestWindow capsule = new(request);
                try
                {
                    PixelRect initialBounds = initialBoundsResolver(capsule);
                    capsule.PresentNoActivate(initialBounds, alignActualBounds);

                    // 在 UI 线程展示胶囊后同步注册取消监听，消除“胶囊刚弹出、后台续体尚未 Register”的竞态空窗。
                    CancellationTokenRegistration registration = cancellationToken.Register(() =>
                    {
                        try
                        {
                            if (dispatcher.CheckAccess())
                            {
                                capsule.CloseWithDecision(McpCapturePromptDecision.Cancelled);
                            }
                            else
                            {
                                _ = dispatcher.BeginInvoke(() => capsule.CloseWithDecision(McpCapturePromptDecision.Cancelled));
                            }
                        }
                        catch
                        {
                            // App shutting down.
                        }
                    });

                    return ((McpCaptureRequestWindow?)capsule, registration);
                }
                catch
                {
                    try
                    {
                        capsule.CloseWithDecision(McpCapturePromptDecision.Cancelled);
                    }
                    catch
                    {
                        // Ignore cleanup error during partial presentation failure.
                    }

                    throw;
                }
            }).Task.ConfigureAwait(false);

            if (window is null)
            {
                return McpCapturePromptDecision.Cancelled;
            }

            McpCapturePromptDecision decision = await window.DecisionTask.ConfigureAwait(false);
            if (decision == McpCapturePromptDecision.Accepted)
            {
                await dispatcher.InvokeAsync(flushDwmComposition).Task.ConfigureAwait(false);
            }

            return decision;
        }
        catch (OperationCanceledException)
        {
            return McpCapturePromptDecision.Cancelled;
        }
        finally
        {
            try
            {
                cancelReg.Dispose();
            }
            catch
            {
                // Ignore secondary disposal error during shutdown.
            }

            if (window is not null && !window.IsClosed)
            {
                McpCaptureRequestWindow toClose = window;
                try
                {
                    if (dispatcher.CheckAccess())
                    {
                        toClose.CloseWithDecision(McpCapturePromptDecision.Cancelled);
                    }
                    else if (cancellationToken.IsCancellationRequested)
                    {
                        // 取消路径改用非阻塞 BeginInvoke，避免在 UI 线程触发关停/取消时形成 Dispatcher 互锁。
                        _ = dispatcher.BeginInvoke(() => toClose.CloseWithDecision(McpCapturePromptDecision.Cancelled));
                    }
                    else
                    {
                        await dispatcher.InvokeAsync(() => toClose.CloseWithDecision(McpCapturePromptDecision.Cancelled))
                            .Task.ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Already closed or shutting down.
                }
            }
        }
    }

    private async Task<McpInteractiveCaptureOutcome> RunMcpInteractiveCaptureAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled);
        }

        TaskCompletionSource<McpInteractiveCaptureOutcome> tcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        bool started;
        try
        {
            started = await Dispatcher.InvokeAsync(() =>
            {
                if (_overlayCoordinator is null || IsActiveCaptureOrScrollingSession())
                {
                    return false;
                }

                lock (_mcpCaptureSessionLock)
                {
                    if (_pendingMcpCaptureTcs is not null)
                    {
                        return false;
                    }

                    _pendingMcpCaptureTcs = tcs;
                }

                bool ok = _overlayCoordinator.StartCaptureSession();
                if (!ok)
                {
                    ClearPendingMcpCaptureTcsIfMatch(tcs);
                }

                return ok;
            }).Task.ConfigureAwait(false);
        }
        catch
        {
            ClearPendingMcpCaptureTcsIfMatch(tcs);
            return new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled);
        }

        if (!started)
        {
            return new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Busy);
        }

        using CancellationTokenRegistration cancelReg = cancellationToken.Register(() =>
        {
            _ = tcs.TrySetResult(new McpInteractiveCaptureOutcome(McpInteractiveCaptureStatus.Cancelled));
            try
            {
                if (Dispatcher.CheckAccess())
                {
                    _overlayCoordinator?.CancelSession();
                }
                else
                {
                    _ = Dispatcher.BeginInvoke(() => _overlayCoordinator?.CancelSession());
                }
            }
            catch
            {
                // Ignore during shutdown.
            }
        });

        try
        {
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            ClearPendingMcpCaptureTcsIfMatch(tcs);
        }
    }

    private PixelRect ComputeMcpCapsulePhysicalBounds(McpCaptureRequestWindow capsule)
    {
        MonitorInfo? primary = ResolvePrimaryMonitor();
        double scaleX = primary?.ScaleX ?? 1.0;
        double scaleY = primary?.ScaleY ?? 1.0;
        (double logicalWidth, double logicalHeight) = capsule.MeasureDesiredLogicalSize();
        int physWidth = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalWidth, scaleX));
        int physHeight = Math.Max(1, DpiScaleMath.ToPhysicalPixel(logicalHeight, scaleY));
        return ComputeMcpCapsulePhysicalBounds(physWidth, physHeight);
    }

    private PixelRect ComputeMcpCapsulePhysicalBounds(int physWidth, int physHeight)
    {
        MonitorInfo? primary = ResolvePrimaryMonitor();
        if (primary is null)
        {
            return new PixelRect(16, 16, physWidth, physHeight);
        }

        int marginPhys = Math.Max(12, DpiScaleMath.ToPhysicalPixel(QueueDockPlacementMath.DefaultEdgeMarginPhysical, primary.ScaleX));
        PixelRect bounds = QueueDockPlacementMath.ComputeDefaultBounds(primary, physWidth, physHeight, marginPhys);

        if (_queueDockManager is { IsDockVisible: true } && !_queueDockManager.LastDockPhysicalBounds.IsEmpty)
        {
            PixelRect dockRect = _queueDockManager.LastDockPhysicalBounds;
            bool overlaps = bounds.Left < dockRect.Right && bounds.Right > dockRect.Left &&
                bounds.Top < dockRect.Bottom && bounds.Bottom > dockRect.Top;
            if (overlaps)
            {
                int gapPhys = Math.Max(8, DpiScaleMath.ToPhysicalPixel(10.0, primary.ScaleY));
                int shiftedY = Math.Max(primary.WorkAreaBounds.Top + marginPhys, dockRect.Top - physHeight - gapPhys);
                bounds = new PixelRect(bounds.X, shiftedY, physWidth, physHeight);
            }
        }

        return bounds;
    }

    private MonitorInfo? ResolvePrimaryMonitor()
    {
        IReadOnlyList<MonitorInfo>? monitors = _mcpMonitorService?.GetMonitors();
        if (monitors is null || monitors.Count == 0)
        {
            return null;
        }

        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].IsPrimary)
            {
                return monitors[i];
            }
        }

        return monitors[0];
    }

    private TaskCompletionSource<McpInteractiveCaptureOutcome>? TakePendingMcpCaptureTcs()
    {
        lock (_mcpCaptureSessionLock)
        {
            TaskCompletionSource<McpInteractiveCaptureOutcome>? current = _pendingMcpCaptureTcs;
            _pendingMcpCaptureTcs = null;
            return current;
        }
    }

    private void ClearPendingMcpCaptureTcsIfMatch(TaskCompletionSource<McpInteractiveCaptureOutcome> expected)
    {
        lock (_mcpCaptureSessionLock)
        {
            if (ReferenceEquals(_pendingMcpCaptureTcs, expected))
            {
                _pendingMcpCaptureTcs = null;
            }
        }
    }

    private void CompletePendingMcpCaptureIfAny(McpInteractiveCaptureOutcome outcome)
    {
        TaskCompletionSource<McpInteractiveCaptureOutcome>? pending = TakePendingMcpCaptureTcs();
        _ = pending?.TrySetResult(outcome);
    }
}
