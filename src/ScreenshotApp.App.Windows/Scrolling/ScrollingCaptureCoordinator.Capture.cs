using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Scrolling;

public sealed partial class ScrollingCaptureCoordinator
{
    private CapturedImage CaptureSelectionAsImage(PixelRect region)
    {
        ScrollControlPanelWindow? hiddenPanel = null;
        PixelRect restoreBounds = PixelRect.Empty;

        // 降级保护：在旧版系统（WDA_EXCLUDEFROMCAPTURE 不可用）且控制条与选区重叠时，抓帧前临时隐藏控制条并刷新 DWM，避免面板被 BitBlt 截入污染拼接。
        if (_isPanelOverlappingSelection &&
            _controlPanelWindow is { IsVisible: true, IsExcludedFromCapture: false } panel)
        {
            restoreBounds = Win32WindowHelper.TryGetWindowPhysicalRect(panel.WindowHandle, out PixelRect actual)
                ? actual
                : _lastPanelPlacement?.PanelPhysicalBounds ?? PixelRect.Empty;
            if (panel.HideForFallbackCapture())
            {
                hiddenPanel = panel;
                _flushDwmAction();
            }
        }

        try
        {
            // 每帧 ICapturedFrame 拷贝进独立托管像素缓冲区后必须在 finally 立即 Dispose()，确保 LiveDIBs=0。
            using ICapturedFrame rawFrame = _captureService.CaptureRegion(region);
            CapturedImage image = CopyFrameToCapturedImage(rawFrame);
            OnCaptureSucceeded();
            return image;
        }
        finally
        {
            if (hiddenPanel is not null && IsSessionActive && ReferenceEquals(_controlPanelWindow, hiddenPanel))
            {
                hiddenPanel.RestoreAfterFallbackCapture(restoreBounds);
            }
        }
    }

    private void OnCaptureSucceeded()
    {
        if (_consecutiveCaptureFailures > 0 || _captureFailureNotified)
        {
            _consecutiveCaptureFailures = 0;
            _captureFailureNotified = false;
            if (_state == ScrollingCaptureState.ManualReady && _pollTimer.Interval != _options.ManualPollInterval)
            {
                _pollTimer.Interval = _options.ManualPollInterval;
            }
        }
    }

    private static CapturedImage CopyFrameToCapturedImage(ICapturedFrame frame)
    {
        int width = frame.Width;
        int height = frame.Height;
        int compactStride = checked(width * 4);
        byte[] buffer = new byte[checked(compactStride * height)];
        ReadOnlySpan<byte> src = frame.GetPixelBytes();

        if (frame.Stride == compactStride)
        {
            src.Slice(0, buffer.Length).CopyTo(buffer);
        }
        else
        {
            for (int row = 0; row < height; row++)
            {
                src.Slice(row * frame.Stride, compactStride)
                    .CopyTo(buffer.AsSpan(row * compactStride, compactStride));
            }
        }

        return new CapturedImage(frame.Bounds, width, height, compactStride, buffer);
    }

    private void NotifySessionEndedIfNeeded()
    {
        if (!_beforeCaptureNotified)
        {
            return;
        }

        _beforeCaptureNotified = false;
        ScrollingSessionEnded?.Invoke();
    }
}
