using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenshotApp.Core.History;

namespace ScreenshotApp.App.Windows.History;

/// <summary>
/// 历史画廊窗口内全画布灯箱放大预览（零新弹窗、零额外 HWND）：
/// - 0 延迟复用当前预览图展开，若曾降采样则后台走 MemoryStream + OnLoad + Freeze 全分辨率无缝替换；
/// - 支持 25%~500% 缩放、拖拽平移、双击切换「适应 / 1:1」、Esc/暗幕/× 仅退出灯箱不关历史窗，严格零占锁零残留。
/// </summary>
public sealed partial class HistoryGalleryWindow
{
    internal const double MinLightboxZoom = 0.25;
    internal const double MaxLightboxZoom = 5.0;
    private const double MinFitScaleFloor = 1e-4;
    private const double LightboxWheelZoomFactor = 1.15;
    private const double LightboxButtonZoomFactor = 1.25;

    private CancellationTokenSource? _lightboxLoadCts;
    private long _lightboxGeneration;
    private string? _lightboxEntryId;
    private string? _lightboxMediaSignature;
    private double _lightboxNaturalWidth;
    private double _lightboxNaturalHeight;
    private bool _isLightboxFitMode = true;
    private double _lightboxZoomFactor = 1.0;
    private Task _lastLightboxDecodeTask = Task.CompletedTask;

    internal bool IsLightboxOpen => LightboxOverlayGrid.Visibility == Visibility.Visible;
    internal bool IsLightboxFitMode => _isLightboxFitMode;
    internal double LightboxZoomFactor => _isLightboxFitMode ? ComputeLightboxFitScale() : _lightboxZoomFactor;
    internal string LightboxZoomDisplayText => LightboxZoomText.Text;
    internal Task LastLightboxDecodeTask => _lastLightboxDecodeTask;

    internal void OpenLightbox()
    {
        if (_isClosed || _selectedItem is null)
        {
            return;
        }

        HistoryEntry entry = _selectedItem.Entry;
        string entryId = entry.Id;
        string mediaSignature = BuildMediaSignature(entry);

        CancelAndDetachCts(ref _lightboxLoadCts);
        long generation = Interlocked.Increment(ref _lightboxGeneration);
        _lightboxEntryId = entryId;
        _lightboxMediaSignature = mediaSignature;

        BitmapSource? currentPreview = PreviewImage.Source as BitmapSource;
        _lightboxNaturalWidth = entry.Width > 0 ? entry.Width : currentPreview?.PixelWidth ?? 0;
        _lightboxNaturalHeight = entry.Height > 0 ? entry.Height : currentPreview?.PixelHeight ?? 0;
        LightboxImageHost.MaxWidth = _lightboxNaturalWidth > 0 ? _lightboxNaturalWidth : double.PositiveInfinity;
        LightboxImageHost.MaxHeight = _lightboxNaturalHeight > 0 ? _lightboxNaturalHeight : double.PositiveInfinity;
        LightboxImage.Source = currentPreview;

        _isLightboxFitMode = true;
        _lightboxZoomFactor = ComputeLightboxFitScale();
        CancelLightboxPanning();
        LightboxOverlayGrid.Visibility = Visibility.Visible;
        ApplyLightboxTransform();
        _ = LightboxOverlayGrid.Focus();
        _ = Keyboard.Focus(LightboxOverlayGrid);

        bool needsFullRes = currentPreview is null ||
            (entry.Width > 0 && currentPreview.PixelWidth < entry.Width) ||
            (entry.Height > 0 && currentPreview.PixelHeight < entry.Height);
        _lastLightboxDecodeTask = needsFullRes
            ? StartLightboxFullImageDecodeAsync(entry, entryId, mediaSignature, generation)
            : Task.CompletedTask;
    }

    internal void CloseLightbox()
    {
        _ = Interlocked.Increment(ref _lightboxGeneration);
        CancelAndDetachCts(ref _lightboxLoadCts);
        CancelLightboxPanning();
        _lightboxEntryId = null;
        _lightboxMediaSignature = null;
        _lightboxNaturalWidth = 0;
        _lightboxNaturalHeight = 0;
        _isLightboxFitMode = true;
        _lightboxZoomFactor = 1.0;
        _lastLightboxDecodeTask = Task.CompletedTask;

        LightboxImage.Source = null;
        LightboxScaleTransform.ScaleX = 1.0;
        LightboxScaleTransform.ScaleY = 1.0;
        LightboxTranslateTransform.X = 0.0;
        LightboxTranslateTransform.Y = 0.0;
        bool hadLightboxFocus = LightboxOverlayGrid.IsKeyboardFocusWithin;
        LightboxZoomText.Text = "适应";
        LightboxOverlayGrid.Visibility = Visibility.Collapsed;
        if (hadLightboxFocus && !_isClosed)
        {
            Keyboard.ClearFocus();
            if (_items.Count > 0)
            {
                FocusHistoryList();
            }
        }
    }

    private void UpdatePreviewLightboxAffordance()
    {
        bool canOpen = !_isClosed && _selectedItem is not null && PreviewImage.Source is not null;
        OpenLightboxButton.Visibility = canOpen ? Visibility.Visible : Visibility.Collapsed;
        PreviewCanvasBorder.Cursor = canOpen ? Cursors.Hand : Cursors.Arrow;
    }

    private Task StartLightboxFullImageDecodeAsync(
        HistoryEntry entrySnapshot,
        string entryId,
        string mediaSignature,
        long generation)
    {
        if (_isClosed)
        {
            return Task.CompletedTask;
        }

        CancellationTokenSource cts = new();
        _lightboxLoadCts = cts;
        return DecodeAndApplyLightboxImageAsync(
            new WeakReference<HistoryGalleryWindow>(this),
            Dispatcher,
            _thumbnailCache,
            _bridge.ReadImageBytes,
            entrySnapshot,
            entryId,
            mediaSignature,
            generation,
            cts);
    }

    private static async Task DecodeAndApplyLightboxImageAsync(
        WeakReference<HistoryGalleryWindow> weakWindow,
        Dispatcher dispatcher,
        HistoryThumbnailCache cache,
        Func<HistoryEntry, byte[]?> readImageBytes,
        HistoryEntry entrySnapshot,
        string targetEntryId,
        string targetMediaSignature,
        long generation,
        CancellationTokenSource ownedCts)
    {
        CancellationToken token = ownedCts.Token;
        try
        {
            BitmapSource? decoded = await cache.DecodeFullImageAsync(entrySnapshot, readImageBytes, token)
                .ConfigureAwait(false);
            if (token.IsCancellationRequested || decoded is null || !weakWindow.TryGetTarget(out _))
            {
                return;
            }

            try
            {
                await dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested ||
                        !weakWindow.TryGetTarget(out HistoryGalleryWindow? window) ||
                        window._isClosed ||
                        !window.IsLightboxOpen ||
                        Volatile.Read(ref window._lightboxGeneration) != generation ||
                        !string.Equals(window._lightboxEntryId, targetEntryId, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(window._lightboxMediaSignature, targetMediaSignature, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    window._lightboxNaturalWidth = decoded.PixelWidth;
                    window._lightboxNaturalHeight = decoded.PixelHeight;
                    window.LightboxImageHost.MaxWidth = decoded.PixelWidth;
                    window.LightboxImageHost.MaxHeight = decoded.PixelHeight;
                    window.LightboxImage.Source = decoded;
                    window.ApplyLightboxTransform();
                });
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
            }
        }
        finally
        {
            if (weakWindow.TryGetTarget(out HistoryGalleryWindow? owner))
            {
                _ = Interlocked.CompareExchange(ref owner._lightboxLoadCts, null, ownedCts);
            }

            ownedCts.Dispose();
        }
    }

    private double ComputeLightboxFitScale()
    {
        if (_lightboxNaturalWidth <= 0 || _lightboxNaturalHeight <= 0)
        {
            return 1.0;
        }

        double availW = LightboxViewport.ActualWidth - 56.0;
        double availH = LightboxViewport.ActualHeight - 84.0;
        if (availW <= 1.0 || availH <= 1.0)
        {
            return 1.0;
        }

        return Math.Max(MinFitScaleFloor, Math.Min(1.0, Math.Min(availW / _lightboxNaturalWidth, availH / _lightboxNaturalHeight)));
    }

    private static double ComputeEffectiveMinLightboxZoom(double fitScale) => Math.Min(MinLightboxZoom, fitScale);

    private void ApplyLightboxTransform()
    {
        if (_isLightboxFitMode)
        {
            LightboxScaleTransform.ScaleX = 1.0;
            LightboxScaleTransform.ScaleY = 1.0;
            LightboxTranslateTransform.X = 0.0;
            LightboxTranslateTransform.Y = 0.0;
            LightboxZoomText.Text = "适应";
            return;
        }

        double fitScale = ComputeLightboxFitScale();
        double clamped = Math.Clamp(_lightboxZoomFactor, ComputeEffectiveMinLightboxZoom(fitScale), MaxLightboxZoom);
        _lightboxZoomFactor = clamped;
        double relativeScale = clamped / fitScale;
        LightboxScaleTransform.ScaleX = relativeScale;
        LightboxScaleTransform.ScaleY = relativeScale;
        int percent = Math.Max(1, (int)Math.Round(clamped * 100.0, MidpointRounding.AwayFromZero));
        LightboxZoomText.Text = string.Create(CultureInfo.InvariantCulture, $"{percent}%");
    }
}
