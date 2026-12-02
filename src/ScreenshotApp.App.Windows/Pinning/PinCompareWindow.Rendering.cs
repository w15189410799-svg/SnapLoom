using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 双贴图对比窗的模式切换、60fps 卷帘/叠透图层同步、差异热力图缓存与原分辨率高清导出（partial class）。
/// </summary>
public sealed partial class PinCompareWindow
{
    private const byte BackdropR = 0x12;
    private const byte BackdropG = 0x16;
    private const byte BackdropB = 0x1C;

    private readonly RectangleGeometry _curtainClipB = new();

    private PinCompareMode _mode = PinCompareMode.SplitCurtain;
    private PinCurtainOrientation _curtainOrientation = PinCurtainOrientation.Vertical;
    private double _splitRatio = 0.5;
    private double _blendAlpha = 0.5;
    private int _diffTolerance;
    private PinImageDiffResult? _cachedDiffResult;
    private bool _isSyncingBlendSlider;

    public void SetMode(PinCompareMode mode)
    {
        if (_isClosed)
        {
            return;
        }

        _mode = mode;
        RefreshModeVisuals();
    }

    public void SetCurtainOrientation(PinCurtainOrientation orientation)
    {
        if (_isClosed)
        {
            return;
        }

        _curtainOrientation = orientation;
        OrientationToggleButton.Content = _curtainOrientation == PinCurtainOrientation.Vertical ? "左右" : "上下";
        UpdateCurtainVisualGeometry();
        UpdateCanvasCursor();
    }

    public void ToggleCurtainOrientation()
    {
        SetCurtainOrientation(_curtainOrientation == PinCurtainOrientation.Vertical
            ? PinCurtainOrientation.Horizontal
            : PinCurtainOrientation.Vertical);
    }

    public void SetSplitRatio(double ratio)
    {
        if (_isClosed)
        {
            return;
        }

        _splitRatio = PinCompareMath.ClampSplitRatio(ratio);
        UpdateCurtainVisualGeometry();
    }

    public void SetBlendAlpha(double alpha)
    {
        if (_isClosed)
        {
            return;
        }

        _blendAlpha = PinCompareMath.ClampBlendAlpha(alpha);
        int pct = (int)Math.Round(_blendAlpha * 100.0, MidpointRounding.AwayFromZero);
        BlendPercentText.Text = string.Format(CultureInfo.InvariantCulture, "{0}%", pct);

        _isSyncingBlendSlider = true;
        try
        {
            if (Math.Abs(BlendSlider.Value - pct) > 0.01)
            {
                BlendSlider.Value = pct;
            }
        }
        finally
        {
            _isSyncingBlendSlider = false;
        }

        if (_mode == PinCompareMode.OnionSkin)
        {
            ImageBLayer.Opacity = _blendAlpha;
        }
    }

    public void SetDiffTolerance(int tolerance)
    {
        if (_isClosed)
        {
            return;
        }

        int clamped = PinCompareMath.ClampDiffTolerance(tolerance);
        if (_diffTolerance == clamped && _cachedDiffResult is not null)
        {
            SyncTolerancePresetStyles();
            return;
        }

        _diffTolerance = clamped;
        _cachedDiffResult = null;
        SyncTolerancePresetStyles();

        if (_mode == PinCompareMode.PixelDiff)
        {
            EnsureDiffRendered();
        }
    }

    public void SwapImages()
    {
        if (_isClosed)
        {
            return;
        }

        (_imageA, _imageB) = (_imageB, _imageA);
        _cachedDiffResult = null;
        InitializeCompareLayers();
        RefreshModeVisuals();
        ShowStatusBadge("已互换 A / B");
    }

    public CapturedImage RenderCurrentHighResImage()
    {
        return _mode switch
        {
            PinCompareMode.SplitCurtain => PinImageDiffEngine.RenderSplitCurtain(
                _imageA,
                _imageB,
                _splitRatio,
                _curtainOrientation,
                drawDividerLine: true),
            PinCompareMode.PixelDiff => EnsureDiffComputed().HeatmapImage,
            PinCompareMode.OnionSkin => PinImageDiffEngine.RenderOnionSkin(_imageA, _imageB, _blendAlpha),
            _ => PinImageDiffEngine.RenderSplitCurtain(_imageA, _imageB, _splitRatio, _curtainOrientation, drawDividerLine: true)
        };
    }

    private void InitializeCompareLayers()
    {
        double dpiX = _dpiScaleX * 96.0;
        double dpiY = _dpiScaleY * 96.0;
        ImageALayer.Source = CreateAlignedBitmap(_imageA, CanvasWidth, CanvasHeight, dpiX, dpiY);
        ImageBLayer.Source = CreateAlignedBitmap(_imageB, CanvasWidth, CanvasHeight, dpiX, dpiY);
    }

    private void RefreshModeVisuals()
    {
        Style? normalTab = TryFindResource("CompareModeButtonStyle") as Style;
        Style? activeTab = TryFindResource("CompareModeActiveButtonStyle") as Style;

        CurtainModeButton.Style = _mode == PinCompareMode.SplitCurtain ? activeTab : normalTab;
        DiffModeButton.Style = _mode == PinCompareMode.PixelDiff ? activeTab : normalTab;
        OnionModeButton.Style = _mode == PinCompareMode.OnionSkin ? activeTab : normalTab;

        CurtainParamsPanel.Visibility = _mode == PinCompareMode.SplitCurtain ? Visibility.Visible : Visibility.Collapsed;
        DiffParamsPanel.Visibility = _mode == PinCompareMode.PixelDiff ? Visibility.Visible : Visibility.Collapsed;
        OnionParamsPanel.Visibility = _mode == PinCompareMode.OnionSkin ? Visibility.Visible : Visibility.Collapsed;

        switch (_mode)
        {
            case PinCompareMode.SplitCurtain:
                DiffImageLayer.Visibility = Visibility.Collapsed;
                ImageALayer.Visibility = Visibility.Visible;
                ImageBLayer.Visibility = Visibility.Visible;
                ImageBLayer.Opacity = 1.0;
                ImageBLayer.Clip = _curtainClipB;
                CurtainOverlay.Visibility = Visibility.Visible;
                OrientationToggleButton.Content = _curtainOrientation == PinCurtainOrientation.Vertical ? "左右" : "上下";
                UpdateCurtainVisualGeometry();
                break;

            case PinCompareMode.PixelDiff:
                ImageALayer.Visibility = Visibility.Collapsed;
                ImageBLayer.Visibility = Visibility.Collapsed;
                CurtainOverlay.Visibility = Visibility.Collapsed;
                DiffImageLayer.Visibility = Visibility.Visible;
                SyncTolerancePresetStyles();
                EnsureDiffRendered();
                break;

            case PinCompareMode.OnionSkin:
                DiffImageLayer.Visibility = Visibility.Collapsed;
                CurtainOverlay.Visibility = Visibility.Collapsed;
                ImageALayer.Visibility = Visibility.Visible;
                ImageBLayer.Visibility = Visibility.Visible;
                ImageBLayer.Clip = null;
                ImageBLayer.Opacity = _blendAlpha;
                SetBlendAlpha(_blendAlpha);
                break;
        }

        UpdateCanvasCursor();
    }

    private PinImageDiffResult EnsureDiffComputed()
    {
        if (_cachedDiffResult is null || _cachedDiffResult.Tolerance != _diffTolerance)
        {
            _cachedDiffResult = PinImageDiffEngine.ComputeDiff(_imageA, _imageB, _diffTolerance);
        }

        return _cachedDiffResult;
    }

    private void EnsureDiffRendered()
    {
        PinImageDiffResult result = EnsureDiffComputed();
        DiffImageLayer.Source = CreateAlignedBitmap(result.HeatmapImage, result.HeatmapImage.Width, result.HeatmapImage.Height, _dpiScaleX * 96.0, _dpiScaleY * 96.0);

        string summary = result.ChangedPixels == 0
            ? "完全一致 0%"
            : string.Format(CultureInfo.InvariantCulture, "差异 {0:0.##}%", result.DiffPercentage);
        if (!result.SameDimensions)
        {
            summary += " · 尺寸不同";
        }

        DiffSummaryText.Text = summary;
    }

    private void SyncTolerancePresetStyles()
    {
        Style? normal = TryFindResource("CompareTolButtonStyle") as Style;
        Style? active = TryFindResource("CompareTolActiveButtonStyle") as Style;
        Tol0Button.Style = _diffTolerance == 0 ? active : normal;
        Tol8Button.Style = _diffTolerance == 8 ? active : normal;
        Tol16Button.Style = _diffTolerance == 16 ? active : normal;
        Tol32Button.Style = _diffTolerance == 32 ? active : normal;
    }

    private void UpdateCanvasCursor()
    {
        CanvasViewport.Cursor = _mode switch
        {
            PinCompareMode.SplitCurtain => _curtainOrientation == PinCurtainOrientation.Vertical ? Cursors.SizeWE : Cursors.SizeNS,
            _ => Cursors.SizeAll
        };
    }
}
