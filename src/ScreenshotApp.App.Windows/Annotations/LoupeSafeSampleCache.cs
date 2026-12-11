using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Annotations;

/// <summary>
/// 放大镜实时预览所需的纯托管安全采样 BitmapSource 懒缓存（0 GDI 句柄，严格保持 LiveDIBs=0）：
/// - 仅在画布同时存在放大镜与可见马赛克时按需构建，无马赛克时直接清缓存返回 null（零额外像素分配）；
/// - 采样快照严格复刻纯 Core AnnotationRenderer.RenderLoupeSafeSampleSnapshot，包含底层马赛克/底图擦除、不含暗幕与前景；
/// - 缓存 Key 区分 excludeAutoRedactedMosaic，无缝兼容按住 Alt 透视智能脱敏；拖动/缩放放大镜期间零重建。
/// </summary>
internal sealed class LoupeSafeSampleCache
{
    private CacheSlot? _slot;

    public int BuildCount { get; private set; }

    public bool HasCachedSnapshot => _slot is not null;

    public BitmapSource? GetOrCreateSnapshot(
        object sourceToken,
        PixelRect snapshotBounds,
        PixelRect mosaicSelectionBounds,
        IReadOnlyList<AnnotationItem> committed,
        AnnotationItem? inProgress,
        bool excludeAutoRedactedMosaic,
        double dpiX,
        double dpiY,
        Func<CapturedImage?> sourceImageFactory,
        Func<PixelRect, AnnotationColor>? mosaicColorSampler)
    {
        if (snapshotBounds.IsEmpty ||
            !AnnotationRenderer.HasAnyVisibleMosaic(committed, inProgress, excludeAutoRedactedMosaic))
        {
            _slot = null;
            return null;
        }

        AnnotationItem? effectiveInProgress = inProgress is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation
            ? inProgress
            : null;

        if (_slot is not null &&
            _slot.Matches(
                sourceToken,
                snapshotBounds,
                mosaicSelectionBounds,
                excludeAutoRedactedMosaic,
                committed,
                effectiveInProgress))
        {
            return _slot.Bitmap;
        }

        CapturedImage? sourceImage = sourceImageFactory();
        if (sourceImage is null)
        {
            return null;
        }

        CapturedImage safeSnapshot = AnnotationRenderer.RenderLoupeSafeSampleSnapshot(
            sourceImage,
            committed,
            effectiveInProgress,
            originBounds: snapshotBounds,
            excludeAutoRedactedMosaic: excludeAutoRedactedMosaic,
            mosaicSelectionBounds: mosaicSelectionBounds,
            mosaicColorSampler: mosaicColorSampler);

        BitmapSource bitmap = CreateFrozenManagedBitmap(safeSnapshot, dpiX, dpiY);
        _slot = CacheSlot.Create(
            sourceToken,
            snapshotBounds,
            mosaicSelectionBounds,
            excludeAutoRedactedMosaic,
            committed,
            effectiveInProgress,
            bitmap);
        BuildCount++;
        return bitmap;
    }

    public void Clear()
    {
        _slot = null;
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
        private readonly bool _excludeAutoRedactedMosaic;
        private readonly BaseLayerEntry[] _baseLayers;

        private CacheSlot(
            object sourceToken,
            PixelRect snapshotBounds,
            PixelRect mosaicSelectionBounds,
            bool excludeAutoRedactedMosaic,
            BaseLayerEntry[] baseLayers,
            BitmapSource bitmap)
        {
            _sourceToken = sourceToken;
            _snapshotBounds = snapshotBounds;
            _mosaicSelectionBounds = mosaicSelectionBounds;
            _excludeAutoRedactedMosaic = excludeAutoRedactedMosaic;
            _baseLayers = baseLayers;
            Bitmap = bitmap;
        }

        public BitmapSource Bitmap { get; }

        public static CacheSlot Create(
            object sourceToken,
            PixelRect snapshotBounds,
            PixelRect mosaicSelectionBounds,
            bool excludeAutoRedactedMosaic,
            IReadOnlyList<AnnotationItem> committed,
            AnnotationItem? effectiveInProgress,
            BitmapSource bitmap)
        {
            List<BaseLayerEntry> baseLayers = [];
            for (int i = 0; i < committed.Count; i++)
            {
                CollectItem(committed[i], baseLayers);
            }

            if (effectiveInProgress is not null)
            {
                CollectItem(effectiveInProgress, baseLayers);
            }

            return new CacheSlot(
                sourceToken,
                snapshotBounds,
                mosaicSelectionBounds,
                excludeAutoRedactedMosaic,
                [.. baseLayers],
                bitmap);
        }

        public bool Matches(
            object sourceToken,
            PixelRect snapshotBounds,
            PixelRect mosaicSelectionBounds,
            bool excludeAutoRedactedMosaic,
            IReadOnlyList<AnnotationItem> committed,
            AnnotationItem? effectiveInProgress)
        {
            if (!ReferenceEquals(_sourceToken, sourceToken) ||
                _snapshotBounds != snapshotBounds ||
                _mosaicSelectionBounds != mosaicSelectionBounds ||
                _excludeAutoRedactedMosaic != excludeAutoRedactedMosaic)
            {
                return false;
            }

            int baseIdx = 0;
            for (int i = 0; i < committed.Count; i++)
            {
                if (!MatchItem(committed[i], ref baseIdx))
                {
                    return false;
                }
            }

            if (effectiveInProgress is not null && !MatchItem(effectiveInProgress, ref baseIdx))
            {
                return false;
            }

            return baseIdx == _baseLayers.Length;
        }

        private static void CollectItem(AnnotationItem item, List<BaseLayerEntry> baseLayers)
        {
            if (item is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
            {
                baseLayers.Add(BaseLayerEntry.From(item));
            }
        }

        private bool MatchItem(AnnotationItem item, ref int baseIdx)
        {
            if (item is MosaicAnnotation or MosaicRectAnnotation or EraserAnnotation or EraserRectAnnotation)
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
