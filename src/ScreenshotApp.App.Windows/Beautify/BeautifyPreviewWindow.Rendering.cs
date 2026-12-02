using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.App.Windows.Beautify;

/// <summary>
/// 美化预览窗的色卡生成、控件双向同步、降采样实时预览渲染与分辨率徽章更新（partial class）。
/// </summary>
public sealed partial class BeautifyPreviewWindow
{
    private void BuildBackgroundSwatches()
    {
        Style? swatchStyle = TryFindResource("BeautifySwatchRadioStyle") as Style;
        IReadOnlyList<BeautifyBackgroundDescriptor> presets = BeautifyBackgroundCatalog.All;

        for (int i = 0; i < presets.Count; i++)
        {
            BeautifyBackgroundDescriptor descriptor = presets[i];
            Border swatchFill = new()
            {
                CornerRadius = new CornerRadius(5),
                Background = CreateSwatchBrush(descriptor),
                BorderBrush = descriptor.IsLightBackground
                    ? CreateFrozenBrush(Color.FromArgb(44, 15, 23, 42))
                    : CreateFrozenBrush(Color.FromArgb(32, 255, 255, 255)),
                BorderThickness = new Thickness(1)
            };

            RadioButton button = new()
            {
                GroupName = "BeautifyBackground",
                Tag = descriptor.Preset,
                ToolTip = descriptor.DisplayName,
                Style = swatchStyle,
                Content = swatchFill
            };
            button.Checked += OnBackgroundSwatchChecked;

            _swatchButtons[descriptor.Preset] = button;
            _ = BackgroundSwatchesGrid.Children.Add(button);
        }
    }

    private void SyncControlsFromOptions()
    {
        _isSyncingControls = true;
        try
        {
            if (_swatchButtons.TryGetValue(_options.Background, out RadioButton? activeSwatch))
            {
                activeSwatch.IsChecked = true;
            }

            PaddingNoneRadio.IsChecked = _options.Padding == BeautifyPaddingPreset.None;
            PaddingCompactRadio.IsChecked = _options.Padding == BeautifyPaddingPreset.Compact;
            PaddingBalancedRadio.IsChecked = _options.Padding == BeautifyPaddingPreset.Balanced;
            PaddingSpaciousRadio.IsChecked = _options.Padding == BeautifyPaddingPreset.Spacious;

            RadiusSharpRadio.IsChecked = _options.CornerRadius == BeautifyCornerRadiusPreset.Sharp;
            RadiusSubtleRadio.IsChecked = _options.CornerRadius == BeautifyCornerRadiusPreset.Subtle;
            RadiusRoundedRadio.IsChecked = _options.CornerRadius == BeautifyCornerRadiusPreset.Rounded;
            RadiusLargeRadio.IsChecked = _options.CornerRadius == BeautifyCornerRadiusPreset.Large;

            ShadowNoneRadio.IsChecked = _options.Shadow == BeautifyShadowPreset.None;
            ShadowSoftRadio.IsChecked = _options.Shadow == BeautifyShadowPreset.Soft;
            ShadowDeepRadio.IsChecked = _options.Shadow == BeautifyShadowPreset.Deep;

            RatioAutoRadio.IsChecked = _options.AspectRatio == BeautifyAspectRatio.Auto;
            Ratio16x9Radio.IsChecked = _options.AspectRatio == BeautifyAspectRatio.Ratio16x9;
            Ratio4x3Radio.IsChecked = _options.AspectRatio == BeautifyAspectRatio.Ratio4x3;
            Ratio1x1Radio.IsChecked = _options.AspectRatio == BeautifyAspectRatio.Ratio1x1;

            MacDotsChromeToggle.IsChecked = _options.WindowChrome == BeautifyWindowChromeStyle.MacDots;
        }
        finally
        {
            _isSyncingControls = false;
        }
    }

    private void RefreshPreview()
    {
        if (_isClosed)
        {
            return;
        }

        _currentFullLayout = BeautifyLayoutMath.ComputeLayout(_sourceImage.Width, _sourceImage.Height, _options);
        CapturedImage preview = ImageBeautifier.RenderPreview(_sourceImage, _options);
        PreviewImage.Source = CreateBitmapFromCapturedImage(preview);
        ResolutionBadgeText.Text = FormatResolutionBadge(_currentFullLayout, _options.AspectRatio);
    }

    private void OnBackgroundSwatchChecked(object sender, RoutedEventArgs e)
    {
        if (_isSyncingControls || _isClosed || sender is not RadioButton { Tag: BeautifyBackgroundPreset preset })
        {
            return;
        }

        ApplyOptions(_options with { Background = preset }, persist: true);
    }

    private void OnPaddingRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_isSyncingControls || _isClosed ||
            sender is not RadioButton { Tag: string raw } ||
            !Enum.TryParse(raw, out BeautifyPaddingPreset preset))
        {
            return;
        }

        ApplyOptions(_options with { Padding = preset }, persist: true);
    }

    private void OnCornerRadiusRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_isSyncingControls || _isClosed ||
            sender is not RadioButton { Tag: string raw } ||
            !Enum.TryParse(raw, out BeautifyCornerRadiusPreset preset))
        {
            return;
        }

        ApplyOptions(_options with { CornerRadius = preset }, persist: true);
    }

    private void OnShadowRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_isSyncingControls || _isClosed ||
            sender is not RadioButton { Tag: string raw } ||
            !Enum.TryParse(raw, out BeautifyShadowPreset preset))
        {
            return;
        }

        ApplyOptions(_options with { Shadow = preset }, persist: true);
    }

    private void OnAspectRatioRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_isSyncingControls || _isClosed ||
            sender is not RadioButton { Tag: string raw } ||
            !Enum.TryParse(raw, out BeautifyAspectRatio ratio))
        {
            return;
        }

        ApplyOptions(_options with { AspectRatio = ratio }, persist: true);
    }

    private void OnMacDotsChromeToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingControls || _isClosed)
        {
            return;
        }

        BeautifyWindowChromeStyle chrome = MacDotsChromeToggle.IsChecked == true
            ? BeautifyWindowChromeStyle.MacDots
            : BeautifyWindowChromeStyle.None;
        ApplyOptions(_options with { WindowChrome = chrome }, persist: true);
    }

    private static string FormatResolutionBadge(BeautifyLayoutResult layout, BeautifyAspectRatio aspectRatio)
    {
        string ratioTag = aspectRatio switch
        {
            BeautifyAspectRatio.Ratio16x9 => "16:9",
            BeautifyAspectRatio.Ratio4x3 => "4:3",
            BeautifyAspectRatio.Ratio1x1 => "1:1",
            _ => "自适应"
        };

        string suffix = layout.ContentScale < 0.999 ? " · 安全缩放" : string.Empty;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} × {1} px · {2}{3}",
            layout.CanvasWidth,
            layout.CanvasHeight,
            ratioTag,
            suffix);
    }

    private static Brush CreateSwatchBrush(BeautifyBackgroundDescriptor descriptor)
    {
        if (descriptor.Stops.Count <= 1)
        {
            BeautifyRgb c = descriptor.Stops.Count == 1 ? descriptor.Stops[0] : new BeautifyRgb(0x11, 0x18, 0x27);
            return CreateFrozenBrush(Color.FromRgb(c.R, c.G, c.B));
        }

        GradientStopCollection stops = [];
        for (int i = 0; i < descriptor.Stops.Count; i++)
        {
            BeautifyRgb c = descriptor.Stops[i];
            double offset = (double)i / (descriptor.Stops.Count - 1);
            stops.Add(new GradientStop(Color.FromRgb(c.R, c.G, c.B), offset));
        }

        LinearGradientBrush brush = new(stops, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static unsafe WriteableBitmap CreateBitmapFromCapturedImage(CapturedImage image)
    {
        WriteableBitmap bitmap = new(image.Width, image.Height, 96.0, 96.0, PixelFormats.Bgra32, null);
        bitmap.Lock();
        try
        {
            ReadOnlySpan<byte> src = image.GetPixelBytes();
            int dstStride = bitmap.BackBufferStride;
            int srcStride = image.Stride;
            byte* dstBase = (byte*)bitmap.BackBuffer;

            fixed (byte* srcBase = src)
            {
                long totalBytes = (long)dstStride * image.Height;
                if (dstStride == srcStride)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, totalBytes, totalBytes);
                }
                else
                {
                    int rowBytes = Math.Min(srcStride, dstStride);
                    for (int row = 0; row < image.Height; row++)
                    {
                        Buffer.MemoryCopy(
                            srcBase + ((long)row * srcStride),
                            dstBase + ((long)row * dstStride),
                            dstStride,
                            rowBytes);
                    }
                }
            }

            bitmap.AddDirtyRect(new Int32Rect(0, 0, image.Width, image.Height));
        }
        finally
        {
            bitmap.Unlock();
        }

        bitmap.Freeze();
        return bitmap;
    }
}
