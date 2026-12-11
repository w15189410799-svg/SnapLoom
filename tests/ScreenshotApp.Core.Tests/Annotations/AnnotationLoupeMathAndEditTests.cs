using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AnnotationLoupeMathAndEditTests
{
    [Fact]
    public void LoupeAnnotation_ClampsRadiusZoomAndBorderWidthSafely()
    {
        LoupeAnnotation tooSmall = new(
            new PixelPoint(100, 100),
            new PixelPoint(100, 100),
            Radius: 5f,
            ZoomFactor: 0.5f,
            BorderColor: AnnotationColor.Blue,
            BorderWidth: -2f);
        Assert.Equal(LoupeAnnotation.MinRadius, tooSmall.Radius);
        Assert.Equal(LoupeAnnotation.MinZoomFactor, tooSmall.ZoomFactor);
        Assert.Equal(LoupeAnnotation.DefaultBorderWidth, tooSmall.BorderWidth);

        LoupeAnnotation tooLarge = tooSmall with { Radius = 999f, ZoomFactor = 9f, BorderWidth = 50f };
        Assert.Equal(LoupeAnnotation.MaxRadius, tooLarge.Radius);
        Assert.Equal(LoupeAnnotation.MaxZoomFactor, tooLarge.ZoomFactor);
        Assert.Equal(LoupeAnnotation.MaxBorderWidth, tooLarge.BorderWidth);

        LoupeAnnotation nonFinite = tooSmall with { Radius = float.NaN, ZoomFactor = float.PositiveInfinity, BorderWidth = float.NaN };
        Assert.Equal(LoupeAnnotation.DefaultRadius, nonFinite.Radius);
        Assert.Equal(LoupeAnnotation.DefaultZoomFactor, nonFinite.ZoomFactor);
        Assert.Equal(LoupeAnnotation.DefaultBorderWidth, nonFinite.BorderWidth);
    }

    [Fact]
    public void LoupeMath_CalloutLine_ConnectsOuterEdgesWithoutPenetratingAndHidesWhenOverlapping()
    {
        LoupeAnnotation separated = new(
            LensCenter: new PixelPoint(300, 100),
            SourceCenter: new PixelPoint(100, 100),
            Radius: 60f,
            ZoomFactor: 2.0f,
            BorderColor: AnnotationColor.Blue,
            BorderWidth: 3.0f);

        Assert.True(AnnotationLoupeMath.IsOffsetCallout(separated));
        Assert.Equal(30f, AnnotationLoupeMath.ComputeSourceRadius(separated.Radius, separated.ZoomFactor), precision: 3);

        LoupeCalloutLine line = AnnotationLoupeMath.ComputeCalloutLine(separated);
        Assert.True(line.IsVisible);
        float expectedSrcEdgeX = 100f + 30f + (AnnotationLoupeMath.SourceRingStrokeWidthPixels * 0.5f);
        float expectedLensEdgeX = 300f - 60f - 1.5f;
        Assert.Equal(expectedSrcEdgeX, line.SourceEdge.X, precision: 2);
        Assert.Equal(100f, line.SourceEdge.Y, precision: 2);
        Assert.Equal(expectedLensEdgeX, line.LensEdge.X, precision: 2);
        Assert.Equal(100f, line.LensEdge.Y, precision: 2);

        // 两圆相交或包含时必须省略引导线，绝不穿透内部
        LoupeAnnotation overlapping = separated with { SourceCenter = new PixelPoint(240, 100) };
        Assert.True(AnnotationLoupeMath.IsOffsetCallout(overlapping));
        Assert.False(AnnotationLoupeMath.ComputeCalloutLine(overlapping).IsVisible);

        // 原地模式（距离 <= 4px）视为非错位
        LoupeAnnotation inPlace = separated with { SourceCenter = new PixelPoint(297, 100) };
        Assert.False(AnnotationLoupeMath.IsOffsetCallout(inPlace));
        Assert.False(AnnotationLoupeMath.ComputeCalloutLine(inPlace).IsVisible);
    }

    [Fact]
    public void LoupeMath_BoundsAndSmallSelectionDefaultRadius_BehaveAccurately()
    {
        PixelRect smallSelection = new(0, 0, 80, 70);
        float shrunkRadius = AnnotationLoupeMath.ComputeDefaultClickRadius(smallSelection, dpiScale: 1.0);
        Assert.InRange(shrunkRadius, LoupeAnnotation.MinRadius, 35f);

        PixelRect largeSelection = new(0, 0, 800, 600);
        Assert.Equal(LoupeAnnotation.DefaultRadius, AnnotationLoupeMath.ComputeDefaultClickRadius(largeSelection, dpiScale: 1.0));

        LoupeAnnotation offset = new(
            new PixelPoint(300, 200),
            new PixelPoint(120, 150),
            Radius: 50f,
            ZoomFactor: 2.0f,
            BorderColor: AnnotationColor.Blue,
            BorderWidth: 3.0f);
        PixelRect bounds = AnnotationLoupeMath.ComputeLoupeBounds(offset);
        Assert.True(bounds.Left <= 120 - 25);
        Assert.True(bounds.Right >= 300 + 53);
        Assert.True(bounds.Top <= 150 - 25);
        Assert.True(bounds.Bottom >= 200 + 53);
    }

    [Fact]
    public void Session_CreateLoupe_ClickUsesDefaultRadiusAndDragAdjustsRadius()
    {
        AnnotationSessionState session = new();
        PixelRect selection = new(0, 0, 600, 500);
        session.SelectToolGroup(AnnotationToolGroup.Loupe);

        Assert.Equal(AnnotationTool.Loupe, session.ActiveTool);
        Assert.Equal(AnnotationColor.Blue, session.Color);
        Assert.Equal(2.0f, session.LoupeZoomFactor);

        // 1. 轻点（拖动 < 6px）以默认半径 56px 原地落镜
        Assert.True(session.BeginStroke(200, 200, selection, dpiScale: 1.0));
        _ = session.UpdateStroke(203, 202, selection);
        Assert.True(session.CommitStroke());

        LoupeAnnotation clicked = Assert.IsType<LoupeAnnotation>(session.CommittedItems[0]);
        Assert.Equal(new PixelPoint(200, 200), clicked.LensCenter);
        Assert.Equal(new PixelPoint(200, 200), clicked.SourceCenter);
        Assert.Equal(LoupeAnnotation.DefaultRadius, clicked.Radius);

        // 2. 拖拽调整半径并提交
        Assert.True(session.BeginStroke(350, 250, selection, dpiScale: 1.0));
        Assert.True(session.UpdateStroke(450, 250, selection));
        Assert.True(session.CommitStroke());

        LoupeAnnotation dragged = Assert.IsType<LoupeAnnotation>(session.CommittedItems[1]);
        Assert.Equal(100f, dragged.Radius, precision: 2);
        Assert.Equal(dragged.LensCenter, dragged.SourceCenter);
    }

    [Fact]
    public void Session_SelectDualStateEdit_InPlaceOffsetSnapResizeZoomColorAndUndoRedo()
    {
        AnnotationSessionState session = new();
        PixelRect selection = new(0, 0, 800, 600);
        session.SelectToolGroup(AnnotationToolGroup.Loupe);

        Assert.True(session.BeginStroke(300, 300, selection, dpiScale: 1.0));
        Assert.True(session.CommitStroke());
        session.SelectToolGroup(AnnotationToolGroup.Select);

        // 1. 选中并拖动镜面主体（避开圆心源靶点）-> 原地态整体平移 LensCenter 与 SourceCenter
        Assert.True(session.TrySelectAndBeginDragAt(330, 300, selection, dpiScale: 1.0));
        Assert.Equal(AnnotationEditHandle.Body, session.ActiveEditHandle);
        Assert.True(session.UpdateActiveHandleEdit(380, 320, selection));
        session.EndActiveHandleEdit();

        LoupeAnnotation movedInPlace = Assert.IsType<LoupeAnnotation>(session.ActiveAnnotation);
        Assert.Equal(new PixelPoint(350, 320), movedInPlace.LensCenter);
        Assert.Equal(new PixelPoint(350, 320), movedInPlace.SourceCenter);

        // 2. 拖动圆心 LoupeSource 离开 -> 拉出源取样圆进入错位态
        Assert.True(session.TrySelectAndBeginDragAt(350, 320, selection, dpiScale: 1.0));
        Assert.Equal(AnnotationEditHandle.LoupeSource, session.ActiveEditHandle);
        Assert.True(session.UpdateActiveHandleEdit(200, 220, selection));
        session.EndActiveHandleEdit();

        LoupeAnnotation offsetLoupe = Assert.IsType<LoupeAnnotation>(session.ActiveAnnotation);
        Assert.Equal(new PixelPoint(350, 320), offsetLoupe.LensCenter);
        Assert.Equal(new PixelPoint(200, 220), offsetLoupe.SourceCenter);
        Assert.True(AnnotationLoupeMath.IsOffsetCallout(offsetLoupe));

        // 3. 错位态拖动镜面主体 -> 仅平移 LensCenter，SourceCenter 保持不动
        Assert.True(session.TrySelectAndBeginDragAt(380, 320, selection, dpiScale: 1.0));
        Assert.Equal(AnnotationEditHandle.Body, session.ActiveEditHandle);
        Assert.True(session.UpdateActiveHandleEdit(430, 350, selection));
        session.EndActiveHandleEdit();

        LoupeAnnotation movedLensOnly = Assert.IsType<LoupeAnnotation>(session.ActiveAnnotation);
        Assert.Equal(new PixelPoint(400, 350), movedLensOnly.LensCenter);
        Assert.Equal(new PixelPoint(200, 220), movedLensOnly.SourceCenter);

        // 4. 拖动右侧正交镜缘手柄缩放正圆半径
        int rightHandleX = 400 + (int)MathF.Round(movedLensOnly.Radius);
        Assert.True(session.TrySelectAndBeginDragAt(rightHandleX, 350, selection, dpiScale: 1.0));
        Assert.Equal(AnnotationEditHandle.Right, session.ActiveEditHandle);
        Assert.True(session.UpdateActiveHandleEdit(520, 360, selection));
        session.EndActiveHandleEdit();
        Assert.Equal(120f, Assert.IsType<LoupeAnnotation>(session.ActiveAnnotation).Radius, precision: 1);

        // 5. 拖动源点回到距镜心 <= 12px 自动吸合回原地态
        Assert.True(session.TrySelectAndBeginDragAt(200, 220, selection, dpiScale: 1.0));
        Assert.Equal(AnnotationEditHandle.LoupeSource, session.ActiveEditHandle);
        Assert.True(session.UpdateActiveHandleEdit(392, 344, selection)); // dx=+192, dy=+124 => (392,344), dist to (400,350)=10 <= 12
        session.EndActiveHandleEdit();

        LoupeAnnotation snappedBack = Assert.IsType<LoupeAnnotation>(session.ActiveAnnotation);
        Assert.Equal(snappedBack.LensCenter, snappedBack.SourceCenter);
        Assert.False(AnnotationLoupeMath.IsOffsetCallout(snappedBack));

        // 6. 历史选中态修改倍率与镜环色不污染工具默认记忆，且支持 Ctrl+Z / Ctrl+Y 与 Delete
        Assert.True(session.SetLoupeZoomFactor(3.0f));
        session.SetColor(AnnotationColor.Red);
        Assert.Equal(2.0f, session.LoupeZoomFactor);
        Assert.Equal(AnnotationColor.Blue, session.GetToolColor(AnnotationToolGroup.Loupe));

        LoupeAnnotation styled = Assert.IsType<LoupeAnnotation>(session.ActiveAnnotation);
        Assert.Equal(3.0f, styled.ZoomFactor);
        Assert.Equal(AnnotationColor.Red, styled.BorderColor);

        Assert.True(session.Undo());
        Assert.Equal(AnnotationColor.Blue, Assert.IsType<LoupeAnnotation>(session.ActiveAnnotation).BorderColor);
        Assert.True(session.Redo());
        Assert.Equal(AnnotationColor.Red, Assert.IsType<LoupeAnnotation>(session.ActiveAnnotation).BorderColor);

        Assert.True(session.DeleteActiveAnnotation());
        Assert.Empty(session.CommittedItems);
        Assert.True(session.Undo());
        Assert.Single(session.CommittedItems);
    }

    [Fact]
    public void CoordinateTransform_TranslatesLoupeBetweenNegativeScreenAndPinLocalLosslessly()
    {
        LoupeAnnotation screenLoupe = new(
            LensCenter: new PixelPoint(-1400, 280),
            SourceCenter: new PixelPoint(-1520, 210),
            Radius: 72f,
            ZoomFactor: 3.0f,
            BorderColor: AnnotationColor.Green,
            BorderWidth: 3.5f);

        LoupeAnnotation local = Assert.IsType<LoupeAnnotation>(AnnotationCoordinateTransform.Translate(screenLoupe, 1600, -100));
        Assert.Equal(new PixelPoint(200, 180), local.LensCenter);
        Assert.Equal(new PixelPoint(80, 110), local.SourceCenter);
        Assert.Equal(screenLoupe.Radius, local.Radius);
        Assert.Equal(screenLoupe.ZoomFactor, local.ZoomFactor);
        Assert.Equal(screenLoupe.BorderColor, local.BorderColor);
        Assert.Equal(screenLoupe.BorderWidth, local.BorderWidth);

        LoupeAnnotation roundTrip = Assert.IsType<LoupeAnnotation>(AnnotationCoordinateTransform.Translate(local, -1600, 100));
        Assert.Equal(screenLoupe, roundTrip);
    }
}
