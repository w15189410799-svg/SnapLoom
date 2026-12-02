using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Annotations;

/// <summary>
/// 聚光灯前景橡皮擦单趟还原所需的纯托管 BitmapSource / ImageBrush 懒缓存：
/// - 仅在存在聚光灯且存在前景后橡皮擦时按需构建，零 GDI HBITMAP（严格保持 LiveDIBs=0）；
/// - 分为 clean（不含底层马赛克）与 post（含底层马赛克/擦除）双槽位，拖动当前橡皮擦期间零重建；
/// - 一旦聚光灯移动/缩放/改暗度/删除、底层马赛克变化、Alt 透视切换或会话结束，自动失效或立即释放。
/// </summary>
internal sealed class SpotlightEraserBrushCache
{
    private CacheSlot? _cleanSlot;
    private CacheSlot? _postSlot;

    public int BuildCount { get; private set; }

    public bool HasCleanSnapshot => _cleanSlot is not null;

    public bool HasPostSnapshot => _postSlot is not null;

    public bool HasAnySnapshot => _cleanSlot is not null || _postSlot is not null;

    public ImageBrush? GetOrCreateBrush(
        object sourceToken,
        PixelRect snapshotBounds,
        PixelRect mosaicSelectionBounds,
        IReadOnlyList<AnnotationItem> committed,
        AnnotationItem? inProgress,
        bool includeBaseLayerAnnotations,
        bool excludeAutoRedactedMosaic,
        Rect brushViewport,
        BitmapScalingMode scalingMode,
        double dpiX,
        double dpiY,
        Func<CapturedImage?> sourceImageFactory,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler)
    {
        if (snapshotBounds.IsEmpty || brushViewport.Width <= 0 || brushViewport.Height <= 0)
        {
            return null;
        }

        // post 槽位中正在拖动的橡皮擦不会影响其后马赛克语义（正在拖动的橡皮擦本身走 clean 槽位），忽略之以保证拖动零重建。
        AnnotationItem? effectiveInProgress = includeBaseLayerAnnotations
            ? (inProgress is MosaicAnnotation or MosaicRectAnnotation or SpotlightAnnotation ? inProgress : null)
            : (inProgress is SpotlightAnnotation ? inProgress : null);

        CacheSlot? existing = includeBaseLayerAnnotations ? _postSlot : _cleanSlot;
        if (existing is not null &&
            existing.Matches(
                sourceToken,
                snapshotBounds,
                mosaicSelectionBounds,
                includeBaseLayerAnnotations,
                excludeAutoRedactedMosaic,
                committed,
                effectiveInProgress))
        {
            if (existing.BrushViewport == brushViewport && existing.BrushScalingMode == scalingMode)
            {
                return existing.Brush;
            }

            ImageBrush resizedBrush = CreateFrozenImageBrush(existing.Bitmap, brushViewport, scalingMode);
            existing.UpdateBrush(resizedBrush, brushViewport, scalingMode);
            return resizedBrush;
        }

        CapturedImage? sourceImage = sourceImageFactory();
        if (sourceImage is null)
        {
            return null;
        }

        CapturedImage snapshot = AnnotationRenderer.RenderSpotlightBackdropSnapshot(
            sourceImage,
            committed,
            effectiveInProgress,
            originBounds: snapshotBounds,
            includeBaseLayerAnnotations: includeBaseLayerAnnotations,
            excludeAutoRedactedMosaic: excludeAutoRedactedMosaic,
            mosaicSelectionBounds: mosaicSelectionBounds,
            mosaicColorSampler: mosaicColorSampler);

        BitmapSource bitmap = CreateFrozenManagedBitmap(snapshot, dpiX, dpiY);
        ImageBrush brush = CreateFrozenImageBrush(bitmap, brushViewport, scalingMode);
        CacheSlot created = CacheSlot.Create(
            sourceToken,
            snapshotBounds,
            mosaicSelectionBounds,
            includeBaseLayerAnnotations,
            excludeAutoRedactedMosaic,
            committed,
            effectiveInProgress,
            bitmap,
            brush,
            brushViewport,
            scalingMode);

        if (includeBaseLayerAnnotations)
        {
            _postSlot = created;
        }
        else
        {
            _cleanSlot = created;
        }

        BuildCount++;
        return brush;
    }

    public void PruneUnused(bool usedClean, bool usedPost)
    {
        if (!usedClean)
        {
            _cleanSlot = null;
        }

        if (!usedPost)
        {
            _postSlot = null;
        }
    }

    public void Clear()
    {
        _cleanSlot = null;
        _postSlot = null;
    }

    public static CapturedImage? CropFrameToCapturedImage(ICapturedFrame frame, PixelRect cropBounds)
    {
        if (cropBounds.IsEmpty ||
            cropBounds.Left < frame.Bounds.Left ||
            cropBounds.Top < frame.Bounds.Top ||
            cropBounds.Right > frame.Bounds.Right ||
            cropBounds.Bottom > frame.Bounds.Bottom)
        {
            return null;
        }

        int width = cropBounds.Width;
        int height = cropBounds.Height;
        long dstStride64 = (long)width * 4L;
        long totalBytes64 = dstStride64 * height;
        if (dstStride64 > int.MaxValue || totalBytes64 > int.MaxValue)
        {
            return null;
        }

        int dstStride = (int)dstStride64;
        byte[] cropped = new byte[(int)totalBytes64];
        ReadOnlySpan<byte> src = frame.GetPixelBytes();
        int srcStride = frame.Stride;
        int offsetX = cropBounds.Left - frame.Bounds.Left;
        int offsetY = cropBounds.Top - frame.Bounds.Top;

        for (int row = 0; row < height; row++)
        {
            int srcOffset = ((offsetY + row) * srcStride) + (offsetX * 4);
            src.Slice(srcOffset, dstStride).CopyTo(cropped.AsSpan(row * dstStride, dstStride));
        }

        return new CapturedImage(cropBounds, width, height, dstStride, cropped);
    }

    private static unsafe BitmapSource CreateFrozenManagedBitmap(CapturedImage image, double dpiX, double dpiY)
    {
        double safeDpiX = double.IsFinite(dpiX) && dpiX > 0d ? dpiX : 96.0;
        double safeDpiY = double.IsFinite(dpiY) && dpiY > 0d ? dpiY : 96.0;
        ReadOnlySpan<byte> pixels = image.GetPixelBytes();
        fixed (byte* ptr = pixels)
        {
            BitmapSource bitmap = BitmapSource.Create(
                image.Width,
                image.Height,
                safeDpiX,
                safeDpiY,
                PixelFormats.Bgra32,
                palette: null,
                buffer: (nint)ptr,
                bufferSize: pixels.Length,
                stride: image.Stride);
            bitmap.Freeze();
            return bitmap;
        }
    }

    private static ImageBrush CreateFrozenImageBrush(BitmapSource bitmap, Rect viewport, BitmapScalingMode scalingMode)
    {
        ImageBrush brush = new(bitmap)
        {
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = viewport,
            TileMode = TileMode.None,
            Stretch = Stretch.Fill
        };
        RenderOptions.SetBitmapScalingMode(brush, scalingMode);
        brush.Freeze();
        return brush;
    }

    private readonly record struct BaseLayerEntry(AnnotationItem Item, int PointCount, PixelPoint LastPoint)
    {
        public static BaseLayerEntry From(AnnotationItem item)
        {
            return item switch
            {
                MosaicAnnotation mosaic => new BaseLayerEntry(
                    mosaic,
                    mosaic.Points.Count,
                    mosaic.Points.Count > 0 ? mosaic.Points[^1] : default),
                EraserAnnotation eraser => new BaseLayerEntry(
                    eraser,
                    eraser.Points.Count,
                    eraser.Points.Count > 0 ? eraser.Points[^1] : default),
                _ => new BaseLayerEntry(item, 0, default)
            };
        }

        public bool Matches(AnnotationItem candidate)
        {
            return Item switch
            {
                MosaicAnnotation => ReferenceEquals(Item, candidate) &&
                    candidate is MosaicAnnotation m &&
                    m.Points.Count == PointCount &&
                    (PointCount == 0 || m.Points[^1] == LastPoint),
                EraserAnnotation => ReferenceEquals(Item, candidate) &&
                    candidate is EraserAnnotation e &&
                    e.Points.Count == PointCount &&
                    (PointCount == 0 || e.Points[^1] == LastPoint),
                _ => Item.Equals(candidate)
            };
        }
    }

    private sealed class CacheSlot
    {
        private readonly object _sourceToken;
        private readonly PixelRect _snapshotBounds;
        private readonly PixelRect _mosaicSelectionBounds;
        private readonly bool _includeBaseLayerAnnotations;
        private readonly bool _excludeAutoRedactedMosaic;
        private readonly SpotlightAnnotation[] _spotlights;
        private readonly BaseLayerEntry[] _baseLayers;

        private CacheSlot(
            object sourceToken,
            PixelRect snapshotBounds,
            PixelRect mosaicSelectionBounds,
            bool includeBaseLayerAnnotations,
            bool excludeAutoRedactedMosaic,
            SpotlightAnnotation[] spotlights,
            BaseLayerEntry[] baseLayers,
            BitmapSource bitmap,
            ImageBrush brush,
            Rect brushViewport,
            BitmapScalingMode brushScalingMode)
        {
            _sourceToken = sourceToken;
            _snapshotBounds = snapshotBounds;
            _mosaicSelectionBounds = mosaicSelectionBounds;
            _includeBaseLayerAnnotations = includeBaseLayerAnnotations;
            _excludeAutoRedactedMosaic = excludeAutoRedactedMosaic;
            _spotlights = spotlights;
            _baseLayers = baseLayers;
            Bitmap = bitmap;
            Brush = brush;
            BrushViewport = brushViewport;
            BrushScalingMode = brushScalingMode;
        }

        public BitmapSource Bitmap { get; }

        public ImageBrush Brush { get; private set; }

        public Rect BrushViewport { get; private set; }

        public BitmapScalingMode BrushScalingMode { get; private set; }

        public void UpdateBrush(ImageBrush brush, Rect viewport, BitmapScalingMode scalingMode)
        {
            Brush = brush;
            BrushViewport = viewport;
            BrushScalingMode = scalingMode;
        }

        public static CacheSlot Create(
            object sourceToken,
            PixelRect snapshotBounds,
            PixelRect mosaicSelectionBounds,
            bool includeBaseLayerAnnotations,
            bool excludeAutoRedactedMosaic,
            IReadOnlyList<AnnotationItem> committed,
            AnnotationItem? effectiveInProgress,
            BitmapSource bitmap,
            ImageBrush brush,
            Rect brushViewport,
            BitmapScalingMode brushScalingMode)
        {
            List<SpotlightAnnotation> spotlights = [];
            List<BaseLayerEntry> baseLayers = [];

            for (int i = 0; i < committed.Count; i++)
            {
                CollectItem(committed[i], includeBaseLayerAnnotations, spotlights, baseLayers);
            }

            if (effectiveInProgress is not null)
            {
                CollectItem(effectiveInProgress, includeBaseLayerAnnotations, spotlights, baseLayers);
            }

            return new CacheSlot(
                sourceToken,
                snapshotBounds,
                mosaicSelectionBounds,
                includeBaseLayerAnnotations,
                excludeAutoRedactedMosaic,
                [.. spotlights],
                [.. baseLayers],
                bitmap,
                brush,
                brushViewport,
                brushScalingMode);
        }

        public bool Matches(
            object sourceToken,
            PixelRect snapshotBounds,
            PixelRect mosaicSelectionBounds,
            bool includeBaseLayerAnnotations,
            bool excludeAutoRedactedMosaic,
            IReadOnlyList<AnnotationItem> committed,
            AnnotationItem? effectiveInProgress)
        {
            if (!ReferenceEquals(_sourceToken, sourceToken) ||
                _snapshotBounds != snapshotBounds ||
                _includeBaseLayerAnnotations != includeBaseLayerAnnotations)
            {
                return false;
            }

            if (includeBaseLayerAnnotations &&
                (_mosaicSelectionBounds != mosaicSelectionBounds || _excludeAutoRedactedMosaic != excludeAutoRedactedMosaic))
            {
                return false;
            }

            int spotIdx = 0;
            int baseIdx = 0;

            for (int i = 0; i < committed.Count; i++)
            {
                if (!MatchItem(committed[i], includeBaseLayerAnnotations, ref spotIdx, ref baseIdx))
                {
                    return false;
                }
            }

            if (effectiveInProgress is not null &&
                !MatchItem(effectiveInProgress, includeBaseLayerAnnotations, ref spotIdx, ref baseIdx))
            {
                return false;
            }

            return spotIdx == _spotlights.Length && baseIdx == _baseLayers.Length;
        }

        private static void CollectItem(
            AnnotationItem item,
            bool includeBaseLayerAnnotations,
            List<SpotlightAnnotation> spotlights,
            List<BaseLayerEntry> baseLayers)
        {
            if (item is SpotlightAnnotation { Bounds.IsEmpty: false } spot)
            {
                spotlights.Add(spot);
                return;
            }

            if (includeBaseLayerAnnotations &&
                item is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
            {
                baseLayers.Add(BaseLayerEntry.From(item));
            }
        }

        private bool MatchItem(
            AnnotationItem item,
            bool includeBaseLayerAnnotations,
            ref int spotIdx,
            ref int baseIdx)
        {
            if (item is SpotlightAnnotation { Bounds.IsEmpty: false } spot)
            {
                if (spotIdx >= _spotlights.Length || !_spotlights[spotIdx].Equals(spot))
                {
                    return false;
                }

                spotIdx++;
                return true;
            }

            if (includeBaseLayerAnnotations &&
                item is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
            {
                if (baseIdx >= _baseLayers.Length || !_baseLayers[baseIdx].Matches(item))
                {
                    return false;
                }

                baseIdx++;
            }

            return true;
        }
    }
}
