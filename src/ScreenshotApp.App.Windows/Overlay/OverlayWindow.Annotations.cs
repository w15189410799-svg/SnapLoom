using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层窗口的 7 大类标注工具条、动态主图标、二级子模式属性栏状态同步与事件处理（按职责拆分为 partial class）。
/// </summary>
public sealed partial class OverlayWindow
{
    internal bool IsShapeSubModeHostVisible => ShapeSubModeHost.Visibility == Visibility.Visible;

    internal bool IsLineSubModeHostVisible => LineSubModeHost.Visibility == Visibility.Visible;

    internal bool IsRegionDrawModeHostVisible => RegionDrawModeHost.Visibility == Visibility.Visible;

    internal IReadOnlyList<Button> ShapeSubModeButtons =>
    [
        ShapeRectButton,
        ShapeRoundedRectButton,
        ShapeEllipseButton,
        ShapeStrokeModeButton,
        ShapeFillModeButton
    ];

    internal IReadOnlyList<Button> LineSubModeButtons =>
    [
        LineArrowButton,
        LineStraightButton
    ];

    internal IReadOnlyList<Button> RegionDrawModeButtons =>
    [
        RegionBrushModeButton,
        RegionRectModeButton
    ];

    internal Button EraserObjectSubModeButton => EraserObjectModeButton;

    internal bool IsStepCounterSubModeHostVisible => StepCounterSubModeHost.Visibility == Visibility.Visible;

    internal bool IsSpotlightSubModeHostVisible => SpotlightSubModeHost.Visibility == Visibility.Visible;

    internal bool IsSpotlightDimHostVisible => SpotlightDimHost.Visibility == Visibility.Visible;

    internal string StepNumberDisplayText => StepNumberValueText.Text;

    internal Button StepDecrementButtonControl => StepDecrementButton;

    internal Button StepIncrementButtonControl => StepIncrementButton;

    internal Button StepResetButtonControl => StepResetButton;

    internal Button SpotlightRectButtonControl => SpotlightRectButton;

    internal Button SpotlightRoundedRectButtonControl => SpotlightRoundedRectButton;

    internal IReadOnlyList<Button> SpotlightDimButtons =>
    [
        SpotlightDimLightButton,
        SpotlightDimMediumButton,
        SpotlightDimDarkButton
    ];

    internal Button LoupeToolButtonControl => LoupeToolButton;

    internal bool IsLoupeZoomHostVisible => LoupeZoomHost.Visibility == Visibility.Visible;

    internal IReadOnlyList<Button> LoupeZoomButtons =>
    [
        LoupeZoom15Button,
        LoupeZoom20Button,
        LoupeZoom30Button
    ];

    private void SyncAnnotationToolbarState(AnnotationSessionState annotations)
    {
        Style normalStyle = (Style)FindResource("ToolbarActionButtonStyle");
        Style activeStyle = (Style)FindResource("ToolbarToolActiveButtonStyle");
        Style strokeIconStyle = (Style)FindResource("VectorStrokeIcon16Style");
        Style fillIconStyle = (Style)FindResource("VectorFillIcon16Style");

        AnnotationToolGroup activeGroup = annotations.ActiveToolGroup;

        SelectToolButton.Style = activeGroup == AnnotationToolGroup.Select ? activeStyle : normalStyle;
        ShapeGroupButton.Style = activeGroup == AnnotationToolGroup.Shape ? activeStyle : normalStyle;
        LineGroupButton.Style = activeGroup == AnnotationToolGroup.Line ? activeStyle : normalStyle;
        PenToolButton.Style = activeGroup == AnnotationToolGroup.Pen ? activeStyle : normalStyle;
        HighlighterToolButton.Style = activeGroup == AnnotationToolGroup.Highlighter ? activeStyle : normalStyle;
        MosaicToolButton.Style = activeGroup == AnnotationToolGroup.Mosaic ? activeStyle : normalStyle;
        TextToolButton.Style = activeGroup == AnnotationToolGroup.Text ? activeStyle : normalStyle;
        EraserToolButton.Style = activeGroup == AnnotationToolGroup.Eraser ? activeStyle : normalStyle;
        StepCounterToolButton.Style = activeGroup == AnnotationToolGroup.StepCounter ? activeStyle : normalStyle;
        SpotlightToolButton.Style = activeGroup == AnnotationToolGroup.Spotlight ? activeStyle : normalStyle;
        LoupeToolButton.Style = activeGroup == AnnotationToolGroup.Loupe ? activeStyle : normalStyle;

        SyncDynamicGroupIconsAndTooltips(annotations, strokeIconStyle, fillIconStyle);

        UndoButton.IsEnabled = annotations.CanUndo;
        RedoButton.IsEnabled = annotations.CanRedo;
        SyncOcrToolbarBusyState();
        SyncCustomActionsToolbarState();

        int queueCount = _coordinator.CurrentStagingQueueCount;
        if (queueCount > 0)
        {
            EnqueueCountText.Text = queueCount.ToString(CultureInfo.InvariantCulture);
            EnqueueCountBadge.Visibility = Visibility.Visible;
            EnqueueButton.ToolTip = string.Create(
                CultureInfo.InvariantCulture,
                $"加入连拍队列并继续截屏 (Space · 当前已存 {queueCount} 张)");
        }
        else
        {
            EnqueueCountText.Text = string.Empty;
            EnqueueCountBadge.Visibility = Visibility.Collapsed;
            EnqueueButton.ToolTip = "加入连拍队列并继续截屏 (Space)";
        }

        if (!annotations.IsAnnotationModeActive)
        {
            CloseTextStylePopups();
            TextStyleHost.Visibility = Visibility.Collapsed;
            AnnotationStyleBar.Visibility = Visibility.Collapsed;
            return;
        }

        AnnotationStyleBar.Visibility = Visibility.Visible;
        if (annotations.ActiveTool == AnnotationTool.Select)
        {
            SyncSelectToolSecondaryBar(annotations, normalStyle, activeStyle);
            return;
        }

        AnnotationHintText.Margin = new Thickness(8, 0, 2, 0);
        bool hasSubModeHost = SyncSecondarySubModeHost(annotations, normalStyle, activeStyle);

        bool showSizePresets = ShouldShowSizePresets(annotations);
        bool showTextStyle = annotations.ActiveTool == AnnotationTool.Text;
        bool showSpotlightDim = annotations.ActiveTool == AnnotationTool.Spotlight;
        bool showLoupeZoom = annotations.ActiveTool == AnnotationTool.Loupe;
        SizePresetHost.Visibility = showSizePresets ? Visibility.Visible : Visibility.Collapsed;
        TextStyleHost.Visibility = showTextStyle ? Visibility.Visible : Visibility.Collapsed;
        SpotlightDimHost.Visibility = showSpotlightDim ? Visibility.Visible : Visibility.Collapsed;
        LoupeZoomHost.Visibility = showLoupeZoom ? Visibility.Visible : Visibility.Collapsed;
        if (!showTextStyle)
        {
            CloseTextStylePopups();
        }

        if (showSizePresets)
        {
            (string smallTip, string mediumTip, string largeTip) = GetSizePresetTooltips(annotations.ActiveTool);
            SyncSizePresetButtons(annotations.SizePreset, smallTip, mediumTip, largeTip, normalStyle, activeStyle);
        }
        else if (showTextStyle)
        {
            SyncTextStyleControls(annotations, _coordinator.ResolveActiveStyleDpiScale());
        }
        else if (showSpotlightDim)
        {
            SyncSpotlightDimButtons(annotations.SizePreset, normalStyle, activeStyle);
        }
        else if (showLoupeZoom)
        {
            SyncLoupeZoomButtons(annotations.LoupeZoomFactor, normalStyle, activeStyle);
        }

        bool showColors = AnnotationToolStyle.SupportsColor(activeGroup);
        ColorPaletteHost.Visibility = showColors ? Visibility.Visible : Visibility.Collapsed;
        ColorPaletteDivider.Visibility = (showSizePresets || showTextStyle || showSpotlightDim || showLoupeZoom) && showColors ? Visibility.Visible : Visibility.Collapsed;
        SubModeDivider.Visibility = hasSubModeHost && (showSizePresets || showTextStyle || showSpotlightDim || showLoupeZoom || showColors) ? Visibility.Visible : Visibility.Collapsed;

        if (showColors)
        {
            SyncColorSwatchSelection(annotations.Color);
        }

        AnnotationHintText.Text = GetAnnotationHintText(annotations);
    }

    private void SyncSelectToolSecondaryBar(
        AnnotationSessionState annotations,
        Style normalStyle,
        Style activeStyle)
    {
        RegionDrawModeHost.Visibility = Visibility.Collapsed;
        StepCounterSubModeHost.Visibility = Visibility.Collapsed;
        SpotlightSubModeHost.Visibility = Visibility.Collapsed;
        SpotlightDimHost.Visibility = Visibility.Collapsed;
        LoupeZoomHost.Visibility = Visibility.Collapsed;

        double styleDpiScale = _coordinator.ResolveActiveStyleDpiScale();

        if (annotations.IsEditingText && annotations.ActiveTextDraft is { } textDraft)
        {
            ShapeSubModeHost.Visibility = Visibility.Collapsed;
            LineSubModeHost.Visibility = Visibility.Collapsed;
            SubModeDivider.Visibility = Visibility.Collapsed;

            SizePresetHost.Visibility = Visibility.Collapsed;
            TextStyleHost.Visibility = Visibility.Visible;
            SyncTextStyleControls(annotations, styleDpiScale);

            ColorPaletteHost.Visibility = Visibility.Visible;
            ColorPaletteDivider.Visibility = Visibility.Visible;
            SyncColorSwatchSelection(textDraft.Color);

            AnnotationHintText.Margin = new Thickness(8, 0, 2, 0);
            AnnotationHintText.Text = "Enter 提交 · Esc 取消";
            return;
        }

        if (annotations.ActiveAnnotation is not TextAnnotation)
        {
            CloseTextStylePopups();
            TextStyleHost.Visibility = Visibility.Collapsed;
        }

        switch (annotations.ActiveAnnotation)
        {
            case ShapeAnnotation shape:
                ShapeSubModeHost.Visibility = Visibility.Visible;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                ShapeRectButton.Style = shape.ShapeKind == AnnotationShapeKind.Rectangle ? activeStyle : normalStyle;
                ShapeRoundedRectButton.Style = shape.ShapeKind == AnnotationShapeKind.RoundedRectangle ? activeStyle : normalStyle;
                ShapeEllipseButton.Style = shape.ShapeKind == AnnotationShapeKind.Ellipse ? activeStyle : normalStyle;
                ShapeStrokeModeButton.Style = shape.FillMode == AnnotationShapeFillMode.Stroke ? activeStyle : normalStyle;
                ShapeFillModeButton.Style = shape.FillMode == AnnotationShapeFillMode.Fill ? activeStyle : normalStyle;

                bool showShapeStrokeSize = shape.FillMode == AnnotationShapeFillMode.Stroke;
                SizePresetHost.Visibility = showShapeStrokeSize ? Visibility.Visible : Visibility.Collapsed;
                if (showShapeStrokeSize)
                {
                    AnnotationSizePreset strokePreset = AnnotationStyleMetrics.InferStrokeSizePreset(shape.StrokeWidth, styleDpiScale);
                    SyncSizePresetButtons(strokePreset, "细线宽", "中线宽", "粗线宽", normalStyle, activeStyle);
                }

                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = showShapeStrokeSize ? Visibility.Visible : Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Visible;
                SyncColorSwatchSelection(shape.Color);

                AnnotationHintText.Margin = new Thickness(8, 0, 2, 0);
                AnnotationHintText.Text = "Delete 删除 · 右键退回";
                return;

            case PolylineAnnotation polyline:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Visible;
                LineArrowButton.Style = polyline.LineKind == AnnotationLineKind.Arrow ? activeStyle : normalStyle;
                LineStraightButton.Style = polyline.LineKind == AnnotationLineKind.Line ? activeStyle : normalStyle;

                SizePresetHost.Visibility = Visibility.Visible;
                AnnotationSizePreset linePreset = AnnotationStyleMetrics.InferStrokeSizePreset(polyline.StrokeWidth, styleDpiScale);
                SyncSizePresetButtons(linePreset, "细线宽", "中线宽", "粗线宽", normalStyle, activeStyle);

                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = Visibility.Visible;
                SubModeDivider.Visibility = Visibility.Visible;
                SyncColorSwatchSelection(polyline.Color);

                AnnotationHintText.Margin = new Thickness(8, 0, 2, 0);
                AnnotationHintText.Text = "拖顶点/线 · Delete 删除";
                return;

            case TextAnnotation text:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Collapsed;

                SizePresetHost.Visibility = Visibility.Collapsed;
                TextStyleHost.Visibility = Visibility.Visible;
                SyncTextStyleControls(annotations, styleDpiScale);

                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = Visibility.Visible;
                SyncColorSwatchSelection(text.Color);

                AnnotationHintText.Margin = new Thickness(8, 0, 2, 0);
                AnnotationHintText.Text = "双击改字 · Delete 删除";
                return;

            case StepAnnotation step:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                StepCounterSubModeHost.Visibility = Visibility.Visible;
                SyncStepNumberStepper(step.Number);

                SizePresetHost.Visibility = Visibility.Visible;
                AnnotationSizePreset stepPreset = AnnotationStyleMetrics.InferStepBadgeSizePreset(step.Radius, styleDpiScale);
                SyncSizePresetButtons(stepPreset, "小号标号", "中号标号", "大号标号", normalStyle, activeStyle);

                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = Visibility.Visible;
                SubModeDivider.Visibility = Visibility.Visible;
                SyncColorSwatchSelection(step.Color);

                AnnotationHintText.Margin = new Thickness(8, 0, 2, 0);
                AnnotationHintText.Text = "拖尖尾/调编号 · Delete 删除";
                return;

            case SpotlightAnnotation spotlight:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                SpotlightSubModeHost.Visibility = Visibility.Visible;
                SpotlightRectButton.Style = spotlight.Shape == AnnotationSpotlightShape.Rectangle ? activeStyle : normalStyle;
                SpotlightRoundedRectButton.Style = spotlight.Shape == AnnotationSpotlightShape.RoundedRectangle ? activeStyle : normalStyle;

                SizePresetHost.Visibility = Visibility.Collapsed;
                SpotlightDimHost.Visibility = Visibility.Visible;
                byte effectiveDimAlpha = AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(annotations.CommittedItems);
                SyncSpotlightDimButtons(
                    AnnotationStyleMetrics.InferSpotlightSizePreset(effectiveDimAlpha > 0 ? effectiveDimAlpha : spotlight.DimAlpha),
                    normalStyle,
                    activeStyle);

                ColorPaletteHost.Visibility = Visibility.Collapsed;
                ColorPaletteDivider.Visibility = Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Visible;

                AnnotationHintText.Margin = new Thickness(8, 0, 2, 0);
                AnnotationHintText.Text = "拖拽缩放亮区 · Delete 删除";
                return;

            case LoupeAnnotation loupe:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Collapsed;
                SizePresetHost.Visibility = Visibility.Collapsed;
                LoupeZoomHost.Visibility = Visibility.Visible;
                SyncLoupeZoomButtons(loupe.ZoomFactor, normalStyle, activeStyle);

                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = Visibility.Visible;
                SyncColorSwatchSelection(loupe.BorderColor);

                AnnotationHintText.Margin = new Thickness(8, 0, 2, 0);
                AnnotationHintText.Text = "拖源点拉引导线 · 拖镜缘缩放 · Delete 删除";
                return;

            default:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Collapsed;
                SizePresetHost.Visibility = Visibility.Collapsed;
                ColorPaletteHost.Visibility = Visibility.Collapsed;
                ColorPaletteDivider.Visibility = Visibility.Collapsed;

                AnnotationHintText.Margin = new Thickness(4, 0, 4, 0);
                AnnotationHintText.Text = "单击选中矢量标注 · 拖拽移动 · 右键退回";
                return;
        }
    }

    private void SyncSizePresetButtons(
        AnnotationSizePreset activePreset,
        string smallTip,
        string mediumTip,
        string largeTip,
        Style normalStyle,
        Style activeStyle)
    {
        SizeSmallButton.ToolTip = smallTip;
        SizeMediumButton.ToolTip = mediumTip;
        SizeLargeButton.ToolTip = largeTip;

        SizeSmallButton.Style = activePreset == AnnotationSizePreset.Small ? activeStyle : normalStyle;
        SizeMediumButton.Style = activePreset == AnnotationSizePreset.Medium ? activeStyle : normalStyle;
        SizeLargeButton.Style = activePreset == AnnotationSizePreset.Large ? activeStyle : normalStyle;
    }

    private void SyncColorSwatchSelection(AnnotationColor activeColor)
    {
        IReadOnlyList<AnnotationColor> palette = AnnotationColor.DefaultPalette;
        for (int i = 0; i < _colorSwatchButtons.Length && i < palette.Count; i++)
        {
            bool selected = palette[i] == activeColor;
            _colorSwatchButtons[i].BorderBrush = selected ? Brushes.White : new SolidColorBrush(Color.FromArgb(85, 255, 255, 255));
            _colorSwatchButtons[i].BorderThickness = selected ? new Thickness(2) : new Thickness(1);
        }
    }

    private void SyncDynamicGroupIconsAndTooltips(
        AnnotationSessionState annotations,
        Style strokeIconStyle,
        Style fillIconStyle)
    {
        bool filledShape = annotations.ShapeFillMode == AnnotationShapeFillMode.Fill;
        string shapeIconKey = (annotations.ShapeKind, filledShape) switch
        {
            (AnnotationShapeKind.RoundedRectangle, false) => "IconRoundedRectGeometry",
            (AnnotationShapeKind.RoundedRectangle, true) => "IconRoundedRectFillGeometry",
            (AnnotationShapeKind.Ellipse, false) => "IconEllipseGeometry",
            (AnnotationShapeKind.Ellipse, true) => "IconEllipseFillGeometry",
            (_, true) => "IconRectFillGeometry",
            _ => "IconRectGeometry"
        };
        ShapeGroupIconPath.Style = filledShape ? fillIconStyle : strokeIconStyle;
        ShapeGroupIconPath.Data = (Geometry)FindResource(shapeIconKey);

        string shapeKindLabel = annotations.ShapeKind switch
        {
            AnnotationShapeKind.RoundedRectangle => "圆角矩形",
            AnnotationShapeKind.Ellipse => "椭圆",
            _ => "矩形"
        };
        string shapeFillLabel = filledShape ? "实心" : "空心";
        ShapeGroupButton.ToolTip = $"图形 · {shapeKindLabel} · {shapeFillLabel} (1 · 按住 Shift 正形)";

        string lineIconKey = annotations.LineKind == AnnotationLineKind.Line
            ? "IconLineGeometry"
            : "IconArrowGeometry";
        LineGroupIconPath.Data = (Geometry)FindResource(lineIconKey);
        string lineLabel = annotations.LineKind == AnnotationLineKind.Line ? "直线" : "箭头";
        LineGroupButton.ToolTip = $"线条 · {lineLabel} (2 · 按住 Shift 锁角)";

        HighlighterToolButton.ToolTip = annotations.HighlighterDrawMode == AnnotationRegionDrawMode.Rectangle
            ? "记号笔 · 拉矩形框 (4)"
            : "记号笔 · 自由涂抹 (4)";

        MosaicToolButton.ToolTip = annotations.MosaicDrawMode == AnnotationRegionDrawMode.Rectangle
            ? "马赛克 · 拉矩形框 (5)"
            : "马赛克 · 自由涂抹 (5)";

        EraserToolButton.ToolTip = annotations.EraserMode switch
        {
            AnnotationEraserMode.Rectangle => "橡皮擦 · 拉矩形框 (7)",
            AnnotationEraserMode.Object => "橡皮擦 · 对象整擦 (7)",
            _ => "橡皮擦 · 自由涂抹 (7)"
        };

        SpotlightToolButton.ToolTip = annotations.SpotlightShape == AnnotationSpotlightShape.Rectangle
            ? "聚光灯 · 矩形高亮 (9)"
            : "聚光灯 · 圆角高亮 (9)";
    }

    private void SyncStepNumberStepper(int displayNumber)
    {
        int clamped = Math.Clamp(displayNumber, StepAnnotation.MinStepNumber, StepAnnotation.MaxStepNumber);
        StepNumberValueText.Text = clamped.ToString(CultureInfo.InvariantCulture);
        StepDecrementButton.IsEnabled = clamped > StepAnnotation.MinStepNumber;
        StepIncrementButton.IsEnabled = clamped < StepAnnotation.MaxStepNumber;
        StepResetButton.IsEnabled = clamped != StepAnnotation.MinStepNumber;
    }

    private void SyncSpotlightDimButtons(AnnotationSizePreset preset, Style normalStyle, Style activeStyle)
    {
        SpotlightDimLightButton.Style = preset == AnnotationSizePreset.Small ? activeStyle : normalStyle;
        SpotlightDimMediumButton.Style = preset == AnnotationSizePreset.Medium ? activeStyle : normalStyle;
        SpotlightDimDarkButton.Style = preset == AnnotationSizePreset.Large ? activeStyle : normalStyle;
    }

    private void SyncLoupeZoomButtons(float zoomFactor, Style normalStyle, Style activeStyle)
    {
        float preset = AnnotationLoupeMath.NormalizeZoomPreset(zoomFactor);
        LoupeZoom15Button.Style = MathF.Abs(preset - 1.5f) < 0.01f ? activeStyle : normalStyle;
        LoupeZoom20Button.Style = MathF.Abs(preset - 2.0f) < 0.01f ? activeStyle : normalStyle;
        LoupeZoom30Button.Style = MathF.Abs(preset - 3.0f) < 0.01f ? activeStyle : normalStyle;
    }

    private bool SyncSecondarySubModeHost(
        AnnotationSessionState annotations,
        Style normalStyle,
        Style activeStyle)
    {
        AnnotationToolGroup group = annotations.ActiveToolGroup;
        bool showShapeSub = group == AnnotationToolGroup.Shape;
        bool showLineSub = group == AnnotationToolGroup.Line;
        bool showRegionSub = AnnotationToolMetadata.SupportsRegionDrawMode(annotations.ActiveTool);
        bool showStepSub = group == AnnotationToolGroup.StepCounter;
        bool showSpotlightSub = group == AnnotationToolGroup.Spotlight;

        ShapeSubModeHost.Visibility = showShapeSub ? Visibility.Visible : Visibility.Collapsed;
        LineSubModeHost.Visibility = showLineSub ? Visibility.Visible : Visibility.Collapsed;
        RegionDrawModeHost.Visibility = showRegionSub ? Visibility.Visible : Visibility.Collapsed;
        StepCounterSubModeHost.Visibility = showStepSub ? Visibility.Visible : Visibility.Collapsed;
        SpotlightSubModeHost.Visibility = showSpotlightSub ? Visibility.Visible : Visibility.Collapsed;

        if (showShapeSub)
        {
            ShapeRectButton.Style = annotations.ShapeKind == AnnotationShapeKind.Rectangle ? activeStyle : normalStyle;
            ShapeRoundedRectButton.Style = annotations.ShapeKind == AnnotationShapeKind.RoundedRectangle ? activeStyle : normalStyle;
            ShapeEllipseButton.Style = annotations.ShapeKind == AnnotationShapeKind.Ellipse ? activeStyle : normalStyle;
            ShapeStrokeModeButton.Style = annotations.ShapeFillMode == AnnotationShapeFillMode.Stroke ? activeStyle : normalStyle;
            ShapeFillModeButton.Style = annotations.ShapeFillMode == AnnotationShapeFillMode.Fill ? activeStyle : normalStyle;
            return true;
        }

        if (showLineSub)
        {
            LineArrowButton.Style = annotations.LineKind == AnnotationLineKind.Arrow ? activeStyle : normalStyle;
            LineStraightButton.Style = annotations.LineKind == AnnotationLineKind.Line ? activeStyle : normalStyle;
            return true;
        }

        if (showRegionSub)
        {
            if (annotations.ActiveTool == AnnotationTool.Eraser)
            {
                EraserObjectModeButton.Visibility = Visibility.Visible;
                RegionBrushModeButton.Style = annotations.EraserMode == AnnotationEraserMode.Brush ? activeStyle : normalStyle;
                RegionRectModeButton.Style = annotations.EraserMode == AnnotationEraserMode.Rectangle ? activeStyle : normalStyle;
                EraserObjectModeButton.Style = annotations.EraserMode == AnnotationEraserMode.Object ? activeStyle : normalStyle;
            }
            else
            {
                EraserObjectModeButton.Visibility = Visibility.Collapsed;
                AnnotationRegionDrawMode mode = annotations.GetRegionDrawMode(annotations.ActiveTool);
                RegionBrushModeButton.Style = mode == AnnotationRegionDrawMode.Brush ? activeStyle : normalStyle;
                RegionRectModeButton.Style = mode == AnnotationRegionDrawMode.Rectangle ? activeStyle : normalStyle;
            }

            return true;
        }

        if (showStepSub)
        {
            SyncStepNumberStepper(annotations.NextStepNumber);
            return true;
        }

        if (showSpotlightSub)
        {
            SpotlightRectButton.Style = annotations.SpotlightShape == AnnotationSpotlightShape.Rectangle ? activeStyle : normalStyle;
            SpotlightRoundedRectButton.Style = annotations.SpotlightShape == AnnotationSpotlightShape.RoundedRectangle ? activeStyle : normalStyle;
            return true;
        }

        return false;
    }

    private static bool ShouldShowSizePresets(AnnotationSessionState annotations)
    {
        return annotations.ActiveTool switch
        {
            AnnotationTool.Rectangle or AnnotationTool.RoundedRectangle or AnnotationTool.Ellipse =>
                annotations.ShapeFillMode == AnnotationShapeFillMode.Stroke,
            AnnotationTool.Highlighter =>
                annotations.HighlighterDrawMode == AnnotationRegionDrawMode.Brush,
            AnnotationTool.Eraser =>
                annotations.EraserMode == AnnotationEraserMode.Brush,
            AnnotationTool.Text =>
                false,
            AnnotationTool.Spotlight =>
                false,
            AnnotationTool.Loupe =>
                false,
            _ => true
        };
    }

    private static (string Small, string Medium, string Large) GetSizePresetTooltips(AnnotationTool tool)
    {
        return tool switch
        {
            AnnotationTool.Text => ("小号字号", "中号字号", "大号字号"),
            AnnotationTool.Mosaic => ("细马赛克", "中马赛克", "粗马赛克"),
            AnnotationTool.Pen => ("细画笔", "中画笔", "粗画笔"),
            AnnotationTool.Highlighter => ("细记号笔", "中记号笔", "粗记号笔"),
            AnnotationTool.Eraser => ("小橡皮", "中橡皮", "大橡皮"),
            AnnotationTool.StepCounter => ("小号标号", "中号标号", "大号标号"),
            _ => ("细线宽", "中线宽", "粗线宽")
        };
    }

    private static string GetAnnotationHintText(AnnotationSessionState annotations)
    {
        if (annotations.IsClickPlacingLine)
        {
            return annotations.ClickPlacingFixedPointCount >= 2
                ? "右键/Enter/双击完成 · Backspace 退点 · Shift 锁角"
                : "单击加拐点 · Shift 锁角 · 右键/Esc 取消";
        }

        return annotations.ActiveTool switch
        {
            AnnotationTool.Text => "Enter 提交 · 双击重编",
            AnnotationTool.Rectangle or AnnotationTool.RoundedRectangle => "Shift 正形 · 右键退回",
            AnnotationTool.Ellipse => "Shift 正圆 · 右键退回",
            AnnotationTool.Arrow or AnnotationTool.Line => "拖拽单段 / 单击连折线 · Shift 锁角",
            AnnotationTool.Mosaic => annotations.MosaicDrawMode == AnnotationRegionDrawMode.Rectangle
                ? "拉框打码 · 右键退回"
                : "涂抹打码 · 右键退回",
            AnnotationTool.Highlighter => annotations.HighlighterDrawMode == AnnotationRegionDrawMode.Rectangle
                ? "拉框高亮 · 右键退回"
                : "涂抹高亮 · 右键退回",
            AnnotationTool.Eraser => annotations.EraserMode switch
            {
                AnnotationEraserMode.Rectangle => "拉框擦除 · 右键退回",
                AnnotationEraserMode.Object => "划过整条擦除 · 右键退回",
                _ => "涂抹擦除 · 右键退回"
            },
            AnnotationTool.StepCounter => "单击打编号 · 拖拽拉尖尾 · 右键退回",
            AnnotationTool.Spotlight => "拖拽框选高亮区 · 可画多处 · 右键退回",
            AnnotationTool.Loupe => "轻点默认 / 拖拽调半径 · 拖圆心拉引导线",
            _ => "右键退回 · Esc 退出"
        };
    }

    private void OnSelectToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Select);
    }

    private void OnShapeGroupButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Shape);
    }

    private void OnLineGroupButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Line);
    }

    private void OnPenToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Pen);
    }

    private void OnHighlighterToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Highlighter);
    }

    private void OnMosaicToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Mosaic);
    }

    private void OnTextToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Text);
    }

    private void OnEraserToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Eraser);
    }

    private void OnShapeRectButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetShapeKind(AnnotationShapeKind.Rectangle);
    }

    private void OnShapeRoundedRectButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetShapeKind(AnnotationShapeKind.RoundedRectangle);
    }

    private void OnShapeEllipseButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetShapeKind(AnnotationShapeKind.Ellipse);
    }

    private void OnShapeStrokeModeButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Stroke);
    }

    private void OnShapeFillModeButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetShapeFillMode(AnnotationShapeFillMode.Fill);
    }

    private void OnLineArrowButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetLineKind(AnnotationLineKind.Arrow);
    }

    private void OnLineStraightButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetLineKind(AnnotationLineKind.Line);
    }

    private void OnRegionBrushModeButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Brush);
    }

    private void OnRegionRectModeButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetActiveRegionDrawMode(AnnotationRegionDrawMode.Rectangle);
    }

    private void OnEraserObjectModeButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetEraserMode(AnnotationEraserMode.Object);
    }

    private void OnStepCounterToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.StepCounter);
    }

    private void OnSpotlightToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Spotlight);
    }

    private void OnStepDecrementButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleStepNumberAdjust(-1);
    }

    private void OnStepIncrementButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleStepNumberAdjust(1);
    }

    private void OnStepResetButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleStepNumberReset();
    }

    private void OnSpotlightRectButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetSpotlightShape(AnnotationSpotlightShape.Rectangle);
    }

    private void OnSpotlightRoundedRectButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetSpotlightShape(AnnotationSpotlightShape.RoundedRectangle);
    }

    private void OnLoupeToolButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSelectAnnotationToolGroup(AnnotationToolGroup.Loupe);
    }

    private void OnLoupeZoom15ButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetLoupeZoomFactor(1.5f);
    }

    private void OnLoupeZoom20ButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetLoupeZoomFactor(2.0f);
    }

    private void OnLoupeZoom30ButtonClick(object sender, RoutedEventArgs e)
    {
        _coordinator.HandleSetLoupeZoomFactor(3.0f);
    }
}
