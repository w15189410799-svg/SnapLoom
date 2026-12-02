using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.App.Windows.Tests.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Beautify;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;

namespace ScreenshotApp.App.Windows.Tests.Beautify;

public sealed class BeautifyPreviewWindowTests
{
    [Fact]
    public void PinWindow_ShortcutBAndContextMenu_OpenBeautifyWithAnnotatedCompositeAndPreservePin()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(_ =>
        {
            List<CapturedImage> copiedImages = [];
            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(
                monitorService,
                copyImageAction: img =>
                {
                    copiedImages.Add(img);
                    return true;
                });

            // 底图为纯红，叠一块全覆盖纯蓝标注模拟标注/脱敏层，验证美化出片严禁泄露未合成原底图。
            CapturedImage redBase = PinWindowLiveAnnotationsTestSupport.CreateSolidImage(
                new PixelRect(200, 160, 140, 100), r: 230, g: 20, b: 20);
            AnnotationItem blueMask = new RectangleAnnotation(
                new PixelRect(0, 0, 140, 100),
                new AnnotationColor(20, 110, 230, 255),
                StrokeWidth: 2f,
                FillMode: AnnotationShapeFillMode.Fill);

            PinWindow pin = manager.PinAtSelection(redBase, [blueMask]);
            pin.SyncContextMenuState();
            Assert.True(pin.BeautifyMenuItemControl.IsEnabled);

            // 1. 快捷键 B 打开美化预览窗（编辑态自动安全退出提交）。
            Assert.True(pin.EnterAnnotationEditMode());
            Assert.True(pin.IsAnnotationEditMode);
            PinWindowLiveAnnotationsTestSupport.RaiseKeyDown(pin, Key.B);

            Assert.False(pin.IsAnnotationEditMode);
            Assert.Equal(1, manager.ActiveBeautifyCount);
            Assert.Equal(1, manager.ActiveCount);
            Assert.False(pin.IsClosed);

            BeautifyPreviewWindow preview = manager.ActiveBeautifyWindows[0];
            Assert.False(preview.AllowsTransparency);
            Assert.True(preview.ShowInTaskbar);
            Assert.True(preview.Topmost);
            Assert.Null(preview.Owner);
            Assert.NotNull(preview.CurrentPreviewSource);

            // 切为纯白无阴影方便精确验证导出中心像素来自合成图（蓝）而非原底图（红）。
            preview.ApplyOptions(new BeautifyOptions
            {
                Background = BeautifyBackgroundPreset.PureWhite,
                Padding = BeautifyPaddingPreset.Compact,
                CornerRadius = BeautifyCornerRadiusPreset.Sharp,
                Shadow = BeautifyShadowPreset.None,
                AspectRatio = BeautifyAspectRatio.Auto,
                WindowChrome = BeautifyWindowChromeStyle.None
            });

            RaiseWindowKeyDown(preview, Key.C, ModifierKeys.Control);
            Assert.Single(copiedImages);
            CapturedImage exported = copiedImages[0];
            BeautifyLayoutResult layout = preview.CurrentFullLayout;
            PinWindowLiveAnnotationsTestSupport.AssertPixelRgb(
                exported,
                layout.ImageRect.Left + (layout.ImageRect.Width / 2),
                layout.ImageRect.Top + (layout.ImageRect.Height / 2),
                expectedR: 20,
                expectedG: 110,
                expectedB: 230);

            // 2. 右键菜单点击「美化出片...」再开第二个预览窗，并验证 Esc 单关与 CloseAll 同步清理。
            pin.BeautifyMenuItemControl.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(2, manager.ActiveBeautifyCount);

            RaiseWindowKeyDown(preview, Key.Escape);
            Assert.True(preview.IsClosed);
            Assert.Null(preview.CurrentPreviewSource);
            Assert.Equal(1, manager.ActiveBeautifyCount);

            manager.CloseAll();
            Assert.Equal(0, manager.ActiveCount);
            Assert.Equal(0, manager.ActiveBeautifyCount);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void BeautifyPreviewWindow_ControlsPersistPreferencesAndDeliverFullResolutionOutputs()
    {
        PinWindowLiveAnnotationsTestSupport.RunOnStaThread(_ =>
        {
            BeautifyOptions storedPreferences = BeautifyOptions.Default with
            {
                Background = BeautifyBackgroundPreset.AuroraMint
            };
            List<BeautifyOptions> persistedHistory = [];
            List<CapturedImage> copied = [];
            List<CapturedImage> queued = [];
            List<CapturedImage> saved = [];

            PinWindowLiveAnnotationsTestSupport.FakeMonitorService monitorService = new(PinWindowLiveAnnotationsTestSupport.Primary100);
            using PinWindowManager manager = new(
                monitorService,
                copyImageAction: img =>
                {
                    copied.Add(img);
                    return true;
                },
                saveImageAction: (img, _) => saved.Add(img),
                pushToQueueAction: img =>
                {
                    queued.Add(img);
                    return true;
                },
                beautifyPreferencesProvider: () => storedPreferences,
                beautifyPreferencesChangedHandler: opts =>
                {
                    storedPreferences = opts;
                    persistedHistory.Add(opts);
                });

            // 源图 1600×900 超过 DefaultMaxPreviewEdge(1200)，确保预览降采样但三大交付均输出全分辨率。
            CapturedImage hdSource = PinWindowLiveAnnotationsTestSupport.CreateSolidImage(
                new PixelRect(0, 0, 1600, 900), r: 32, g: 48, b: 72);
            PinWindow pin = manager.PinAtSelection(hdSource);
            BeautifyPreviewWindow window = manager.OpenBeautifyWindow(pin);

            Assert.Equal(8, window.SwatchButtons.Count);
            Assert.Equal(BeautifyBackgroundPreset.AuroraMint, window.CurrentOptions.Background);
            Assert.Empty(persistedHistory);

            // 依次通过真实 UI 控件变更全部 6 类参数，验证预览徽章实时刷新与偏好持久化。
            window.SwatchButtons[BeautifyBackgroundPreset.SunsetCoral].IsChecked = true;
            window.PaddingSpaciousRadio.IsChecked = true;
            window.RadiusLargeRadio.IsChecked = true;
            window.ShadowDeepRadio.IsChecked = true;
            window.Ratio16x9Radio.IsChecked = true;
            window.MacDotsChromeToggle.IsChecked = true;

            Assert.Equal(BeautifyBackgroundPreset.SunsetCoral, storedPreferences.Background);
            Assert.Equal(BeautifyPaddingPreset.Spacious, storedPreferences.Padding);
            Assert.Equal(BeautifyCornerRadiusPreset.Large, storedPreferences.CornerRadius);
            Assert.Equal(BeautifyShadowPreset.Deep, storedPreferences.Shadow);
            Assert.Equal(BeautifyAspectRatio.Ratio16x9, storedPreferences.AspectRatio);
            Assert.Equal(BeautifyWindowChromeStyle.MacDots, storedPreferences.WindowChrome);
            Assert.Equal(6, persistedHistory.Count);
            Assert.Contains("16:9", window.ResolutionBadgeLabelText, StringComparison.Ordinal);

            BeautifyLayoutResult expectedLayout = BeautifyLayoutMath.ComputeLayout(1600, 900, storedPreferences);
            Assert.Contains($"{expectedLayout.CanvasWidth} × {expectedLayout.CanvasHeight} px", window.ResolutionBadgeLabelText, StringComparison.Ordinal);

            // 快捷键 Ctrl+C / Space / Ctrl+S 均应产出全分辨率（宽 > 1600）美化图。
            RaiseWindowKeyDown(window, Key.C, ModifierKeys.Control);
            Assert.Single(copied);
            Assert.Equal(expectedLayout.CanvasWidth, copied[0].Width);
            Assert.Equal(expectedLayout.CanvasHeight, copied[0].Height);
            Assert.True(copied[0].Width > 1600);
            Assert.Equal("已复制美化图", window.StatusBadgeLabelText);

            RaiseWindowKeyDown(window, Key.Space);
            Assert.Single(queued);
            Assert.Equal(expectedLayout.CanvasWidth, queued[0].Width);
            Assert.Equal(expectedLayout.CanvasHeight, queued[0].Height);
            Assert.Equal("已加入队列", window.StatusBadgeLabelText);

            RaiseWindowKeyDown(window, Key.S, ModifierKeys.Control);
            Assert.Single(saved);
            Assert.Equal(expectedLayout.CanvasWidth, saved[0].Width);
            Assert.Equal(expectedLayout.CanvasHeight, saved[0].Height);

            // 恢复默认按钮重置回 BeautifyOptions.Default 并同步持久化。
            window.ResetToDefaults();
            Assert.Equal(BeautifyOptions.Default, window.CurrentOptions);
            Assert.Equal(BeautifyOptions.Default, storedPreferences);

            manager.CloseAll();
            Assert.True(window.IsClosed);
            Assert.Null(window.CurrentPreviewSource);
            Assert.Equal(0, manager.ActiveBeautifyCount);
            Assert.Equal(0, GdiResourceTracker.LiveDIBs);
        });
    }

    private static void RaiseWindowKeyDown(BeautifyPreviewWindow window, Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        window.ModifiersResolverForTesting = () => modifiers;
        PresentationSource source = PresentationSource.FromVisual(window)!;
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent
        });
    }
}
