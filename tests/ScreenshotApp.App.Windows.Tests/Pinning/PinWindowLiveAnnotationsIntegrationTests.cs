using System.IO;
using System.Windows;
using ScreenshotApp.App.Windows.Overlay;
using ScreenshotApp.App.Windows.Pinning;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using ScreenshotApp.Platform.Windows.Diagnostics;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Pinning.PinWindowLiveAnnotationsTestSupport;

namespace ScreenshotApp.App.Windows.Tests.Pinning;

public sealed class PinWindowLiveAnnotationsIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public PinWindowLiveAnnotationsIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_LivePin_{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void OverlayCoordinator_PinToScreen_PassesLosslessBaseImageAndNormalizedLocalAnnotations()
    {
        RunOnStaThread(dispatcher =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            FakeMonitorService monitors = new(Primary100);
            SolidCaptureService capture = new(r: 25, g: 55, b: 145);
            using OverlayCoordinator coordinator = new(monitors, capture, new EmptyWindowDetector(), new OverlayLifecycleOptions(), dispatcher);

            SelectionCompletedInfo? completed = null;
            coordinator.SelectionCompleted += info => completed = info;

            Assert.True(coordinator.StartCaptureSession());
            // 拖出选区 (100, 80, 120, 90)
            coordinator.HandleLeftButtonDown(100, 80);
            coordinator.HandlePointerMove(219, 169);
            coordinator.HandleLeftButtonUp(219, 169);

            // 画一个实心红矩形 (120, 100) -> (180, 140)
            coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
            coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
            coordinator.HandleSetAnnotationColor(AnnotationColor.Red);
            coordinator.HandleLeftButtonDown(120, 100);
            coordinator.HandlePointerMove(180, 140);
            coordinator.HandleLeftButtonUp(180, 140);

            coordinator.HandlePinSelection();

            Assert.NotNull(completed);
            Assert.Equal(SelectionOutcomeKind.PinToScreen, completed!.Outcome);
            // 裁剪底图必须保持原始底色（未烘焙红框）
            AssertPixelRgb(completed.Image, 40, 30, 25, 55, 145);

            // 初始矢量栈已归一化到贴图本地坐标 (0, 0)
            Assert.NotNull(completed.InitialPinAnnotations);
            RectangleAnnotation localRect = Assert.IsType<RectangleAnnotation>(Assert.Single(completed.InitialPinAnnotations!));
            Assert.Equal(20, localRect.Bounds.Left);
            Assert.Equal(20, localRect.Bounds.Top);
            Assert.Equal(AnnotationShapeFillMode.Fill, localRect.FillMode);
            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
        });
    }

    [Fact]
    public void PinWindowManager_WorkspaceSnapshotRoundTrip_RestoresLosslessBaseCompositeAndEditableVectors()
    {
        RunOnStaThread(_ =>
        {
            FakeMonitorService monitorService = new(Primary100);
            PinWorkspaceSnapshotStore store = new(_tempDir);
            using PinWindowManager manager = new(monitorService);

            CapturedImage baseImg = CreateCheckerImage(new PixelRect(200, 160, 160, 100));
            AnnotationItem[] initialVectors =
            [
                new RectangleAnnotation(new PixelRect(12, 14, 50, 36), AnnotationColor.Red, 3f, AnnotationShapeFillMode.Fill),
                new MosaicRectAnnotation(new PixelRect(80, 20, 60, 24), 10, IsAutoRedacted: true, AutoRedactionLabel: "手机号")
            ];

            PinWindow originalPin = manager.PinAtSelection(baseImg, initialVectors);
            PinWorkspaceSnapshot exported = manager.ExportWorkspaceSnapshot();
            Assert.True(store.Save(exported).Succeeded);

            PinWorkspaceSnapshotLoadResult loaded = store.Load();
            Assert.True(loaded.HasItems);
            Assert.Equal(1, manager.RestoreFromWorkspaceSnapshot(loaded.Snapshot!));

            PinWindow restored = Assert.Single(manager.ActiveWindows);
            Assert.NotSame(originalPin, restored);
            // 恢复后的底图与原底图完全一致（无损）
            Assert.Equal(baseImg.GetPixelBytes().ToArray(), restored.BaseImage.GetPixelBytes().ToArray());
            // 合成输出图已烘焙红框
            AssertPixelRgb(restored.CurrentImage, 30, 30, AnnotationColor.Red.R, AnnotationColor.Red.G, AnnotationColor.Red.B);

            // 重新按 E 进入编辑模式，恢复完整矢量栈且可二次编辑/撤销
            Assert.True(restored.EnterAnnotationEditMode());
            Assert.Equal(2, restored.EditSession!.CommittedItems.Count);
            MosaicRectAnnotation restoredAuto = Assert.IsType<MosaicRectAnnotation>(restored.EditSession.CommittedItems[1]);
            Assert.True(restoredAuto.IsAutoRedacted);
            Assert.Equal("手机号", restoredAuto.AutoRedactionLabel);

            restored.HandleToolbarSelectToolGroup(AnnotationToolGroup.Select);
            Assert.True(restored.EditSession.TrySelectAnnotationAt(30, 30, new PixelRect(0, 0, 160, 100), 1.0));
            restored.HandleToolbarSetColor(AnnotationColor.Blue);
            Assert.Equal(AnnotationColor.Blue, Assert.IsType<RectangleAnnotation>(restored.EditSession.CommittedItems[0]).Color);
            restored.HandleToolbarUndo();
            Assert.Equal(AnnotationColor.Red, Assert.IsType<RectangleAnnotation>(restored.EditSession.CommittedItems[0]).Color);
            restored.ExitAnnotationEditMode(commitPending: true);
        });
    }

    [Fact]
    public void PinWindow_SmartRedaction_SamplesRawBaseImageCreatesAtomicBatchSupportsAltPeekSingleRemoveAndCloseCancel()
    {
        RunOnStaThread(dispatcher =>
        {
            byte[]? capturedOcrBytes = null;
            TaskCompletionSource<OcrRecognitionResult>? blockingTcs = null;
            bool cancelObserved = false;
            int callIndex = 0;

            FakeOcrService fakeOcr = new((input, token) =>
            {
                callIndex++;
                if (callIndex == 1)
                {
                    capturedOcrBytes = input.BgraPixels.ToArray();
                    OcrLine line1 = new(
                        "电话 13812345678",
                        [
                            new OcrWord("电话", new PixelRect(10, 20, 30, 18)),
                            new OcrWord("13812345678", new PixelRect(46, 20, 96, 18))
                        ],
                        new PixelRect(10, 20, 132, 18));
                    OcrLine line2 = new(
                        "邮箱 a@test.com",
                        [
                            new OcrWord("邮箱", new PixelRect(10, 52, 30, 18)),
                            new OcrWord("a@test.com", new PixelRect(46, 52, 92, 18))
                        ],
                        new PixelRect(10, 52, 128, 18));
                    return Task.FromResult(OcrRecognitionResult.Success("zh-CN", [line1, line2]));
                }

                blockingTcs = new TaskCompletionSource<OcrRecognitionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                token.Register(() =>
                {
                    cancelObserved = true;
                    blockingTcs.TrySetCanceled(token);
                });
                return blockingTcs.Task;
            });

            using PinWindowManager manager = new(
                new FakeMonitorService(Primary100),
                ocrService: fakeOcr,
                privacyPreferencesProvider: () => new PrivacyPreferences());

            // 原底图上有渐变纹理；再在上面预先叠一个不透明红色实心矩形遮住文字区
            CapturedImage baseImg = CreateCheckerImage(new PixelRect(100, 100, 220, 100));
            RectangleAnnotation coverRect = new(new PixelRect(0, 0, 200, 90), AnnotationColor.Red, 2f, AnnotationShapeFillMode.Fill);
            PinWindow pin = manager.PinAtSelection(baseImg, [coverRect]);
            pin.CaptureMouseOverrideForTesting = () => true;
            pin.ReleaseMouseCaptureOverrideForTesting = () => { };

            Assert.True(pin.EnterAnnotationEditMode());

            // 1. 触发智能脱敏：校验 OCR 采样的是原始无损底图 _baseImage（绝非红矩形合成图）
            Task firstRun = pin.SmartRedactAsync();
            FlushUntil(dispatcher, () => firstRun.IsCompleted);
            Assert.NotNull(capturedOcrBytes);
            Assert.Equal(baseImg.GetPixelBytes().ToArray(), capturedOcrBytes);

            // 2. 两条敏感信息（手机号 + 邮箱）作为单条原子批处理写入，均带 IsAutoRedacted=true
            Assert.Equal(3, pin.CommittedAnnotations.Count);
            MosaicRectAnnotation firstAuto = Assert.IsType<MosaicRectAnnotation>(pin.CommittedAnnotations[1]);
            MosaicRectAnnotation secondAuto = Assert.IsType<MosaicRectAnnotation>(pin.CommittedAnnotations[2]);
            Assert.True(firstAuto.IsAutoRedacted);
            Assert.True(secondAuto.IsAutoRedacted);

            // 单次 Ctrl+Z 整批撤回 -> Ctrl+Y 恢复
            pin.HandleToolbarUndo();
            Assert.Single(pin.CommittedAnnotations);
            pin.HandleToolbarRedo();
            Assert.Equal(3, pin.CommittedAnnotations.Count);

            // 3. Alt 透视开启时，合成导出图仍必须包含实心马赛克（绝不泄密），且退出透视可立即复位
            pin.SetPinAutoRedactionPeekActive(true);
            Assert.True(pin.IsPinAutoRedactionPeekActive);
            CapturedImage exportedDuringPeek = pin.GetCompositeImageForOutput();
            Assert.NotSame(pin.BaseImage, exportedDuringPeek);
            pin.SetPinAutoRedactionPeekActive(false);
            Assert.False(pin.IsPinAutoRedactionPeekActive);

            // 4. 在 None 工具态下单击第一块自动脱敏区域 -> 原位单块撤除并可撤销恢复（按当前宿主真实 DPI 转换逻辑坐标）
            PixelRect firstBounds = firstAuto.Bounds;
            Point clickPt = ImagePixelToPinLogical(pin, firstBounds.Left + (firstBounds.Width * 0.5), firstBounds.Top + (firstBounds.Height * 0.5));
            RaiseMouse(pin, UIElement.MouseLeftButtonDownEvent, clickPt);
            RaiseMouse(pin, UIElement.MouseLeftButtonUpEvent, clickPt);
            Assert.Equal(2, pin.CommittedAnnotations.Count);
            pin.HandleToolbarUndo();
            Assert.Equal(3, pin.CommittedAnnotations.Count);

            // 5. 第二次异步扫描进行中直接关窗 -> 取消令牌立即触发且通过 Dispatcher 泵安全收口不抛异常
            Task inFlight = pin.SmartRedactAsync();
            Assert.True(pin.IsSmartRedacting);
            pin.Close();
            FlushUntil(dispatcher, () => inFlight.IsCompleted);
            Assert.True(cancelObserved);
            Assert.Null(pin.AnnotationToolbarWindow);
        });
    }
}
