using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图伴生浮动工具条的按钮高亮、动态图标与二级属性栏状态同步（partial class）。
/// </summary>
public sealed partial class PinAnnotationToolbarWindow
{
    internal void SyncState(
        AnnotationSessionState session,
        double styleDpiScale,
        bool canSmartRedact,
        bool isSmartRedacting)
    {
        Style normalStyle = (Style)FindResource("PinToolButtonStyle");
        Style activeStyle = (Style)FindResource("PinToolActiveButtonStyle");
        Style strokeIconStyle = (Style)FindResource("VectorStrokeIcon16Style");
        Style fillIconStyle = (Style)FindResource("VectorFillIcon16Style");

        AnnotationToolGroup activeGroup = session.ActiveToolGroup;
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

        SyncDynamicIcons(session, strokeIconStyle, fillIconStyle);

        UndoButton.IsEnabled = session.CanUndo;
        RedoButton.IsEnabled = session.CanRedo;
        SmartRedactButton.IsEnabled = canSmartRedact && !isSmartRedacting;
        SmartRedactButton.ToolTip = isSmartRedacting
            ? "正在本地扫描敏感信息..."
            : (canSmartRedact ? "一键智能脱敏 (M · 采样原始底图)" : "当前未启用本地离线 OCR 服务");

        if (!session.IsAnnotationModeActive)
        {
            CloseTextStylePopups();
            TextStyleHost.Visibility = Visibility.Collapsed;
            AnnotationStyleBar.Visibility = Visibility.Collapsed;
            return;
        }

        AnnotationStyleBar.Visibility = Visibility.Visible;
        if (session.ActiveTool == AnnotationTool.Select)
        {
            SyncSelectSecondaryBar(session, styleDpiScale, normalStyle, activeStyle);
            return;
        }

        bool hasSubMode = SyncDrawingSubModeHost(session, normalStyle, activeStyle);
        bool showSize = ShouldShowSizePresets(session);
        bool showTextStyle = session.ActiveTool == AnnotationTool.Text;
        bool showSpotlightDim = session.ActiveTool == AnnotationTool.Spotlight;
        bool showLoupeZoom = session.ActiveTool == AnnotationTool.Loupe;
        SizePresetHost.Visibility = showSize ? Visibility.Visible : Visibility.Collapsed;
        TextStyleHost.Visibility = showTextStyle ? Visibility.Visible : Visibility.Collapsed;
        SpotlightDimHost.Visibility = showSpotlightDim ? Visibility.Visible : Visibility.Collapsed;
        LoupeZoomHost.Visibility = showLoupeZoom ? Visibility.Visible : Visibility.Collapsed;
        if (!showTextStyle)
        {
            CloseTextStylePopups();
        }

        if (showSize)
        {
            SyncSizeButtons(session.SizePreset, session.ActiveTool, normalStyle, activeStyle);
        }
        else if (showTextStyle)
        {
            SyncTextStyleControls(session, styleDpiScale);
        }
        else if (showSpotlightDim)
        {
            SyncSpotlightDimButtons(session.SizePreset, normalStyle, activeStyle);
        }
        else if (showLoupeZoom)
        {
            SyncLoupeZoomButtons(session.LoupeZoomFactor, normalStyle, activeStyle);
        }

        bool showColors = AnnotationToolStyle.SupportsColor(activeGroup);
        ColorPaletteHost.Visibility = showColors ? Visibility.Visible : Visibility.Collapsed;
        ColorPaletteDivider.Visibility = (showSize || showTextStyle || showSpotlightDim || showLoupeZoom) && showColors ? Visibility.Visible : Visibility.Collapsed;
        SubModeDivider.Visibility = hasSubMode && (showSize || showTextStyle || showSpotlightDim || showLoupeZoom || showColors) ? Visibility.Visible : Visibility.Collapsed;
        if (showColors)
        {
            SyncColorSwatches(session.Color);
        }

        AnnotationHintText.Text = GetHintText(session);
    }

    private void SyncSelectSecondaryBar(
        AnnotationSessionState session,
        double styleDpiScale,
        Style normalStyle,
        Style activeStyle)
    {
        RegionDrawModeHost.Visibility = Visibility.Collapsed;
        StepCounterSubModeHost.Visibility = Visibility.Collapsed;
        SpotlightSubModeHost.Visibility = Visibility.Collapsed;
        SpotlightDimHost.Visibility = Visibility.Collapsed;
        LoupeZoomHost.Visibility = Visibility.Collapsed;

        if (session.IsEditingText && session.ActiveTextDraft is { } draft)
        {
            ShapeSubModeHost.Visibility = Visibility.Collapsed;
            LineSubModeHost.Visibility = Visibility.Collapsed;
            SubModeDivider.Visibility = Visibility.Collapsed;
            SizePresetHost.Visibility = Visibility.Collapsed;
            TextStyleHost.Visibility = Visibility.Visible;
            SyncTextStyleControls(session, styleDpiScale);
            ColorPaletteHost.Visibility = Visibility.Visible;
            ColorPaletteDivider.Visibility = Visibility.Visible;
            SyncColorSwatches(draft.Color);
            AnnotationHintText.Text = "Enter 提交 · Esc 取消";
            return;
        }

        if (session.ActiveAnnotation is not TextAnnotation)
        {
            CloseTextStylePopups();
            TextStyleHost.Visibility = Visibility.Collapsed;
        }

        switch (session.ActiveAnnotation)
        {
            case ShapeAnnotation shape:
                ShapeSubModeHost.Visibility = Visibility.Visible;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                SyncShapeSubButtons(shape.ShapeKind, shape.FillMode, normalStyle, activeStyle);
                bool showStrokeSize = shape.FillMode == AnnotationShapeFillMode.Stroke;
                SizePresetHost.Visibility = showStrokeSize ? Visibility.Visible : Visibility.Collapsed;
                if (showStrokeSize)
                {
                    SyncSizeButtons(AnnotationStyleMetrics.InferStrokeSizePreset(shape.StrokeWidth, styleDpiScale), AnnotationTool.Rectangle, normalStyle, activeStyle);
                }

                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = showStrokeSize ? Visibility.Visible : Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Visible;
                SyncColorSwatches(shape.Color);
                AnnotationHintText.Text = "Delete 删除 · Esc 取消选中";
                return;

            case PolylineAnnotation polyline:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Visible;
                LineArrowButton.Style = polyline.LineKind == AnnotationLineKind.Arrow ? activeStyle : normalStyle;
                LineStraightButton.Style = polyline.LineKind == AnnotationLineKind.Line ? activeStyle : normalStyle;
                SizePresetHost.Visibility = Visibility.Visible;
                SyncSizeButtons(AnnotationStyleMetrics.InferStrokeSizePreset(polyline.StrokeWidth, styleDpiScale), AnnotationTool.Line, normalStyle, activeStyle);
                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = Visibility.Visible;
                SubModeDivider.Visibility = Visibility.Visible;
                SyncColorSwatches(polyline.Color);
                AnnotationHintText.Text = "拖顶点/线 · Delete 删除";
                return;

            case TextAnnotation text:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Collapsed;
                SizePresetHost.Visibility = Visibility.Collapsed;
                TextStyleHost.Visibility = Visibility.Visible;
                SyncTextStyleControls(session, styleDpiScale);
                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = Visibility.Visible;
                SyncColorSwatches(text.Color);
                AnnotationHintText.Text = "双击改字 · Delete 删除";
                return;

            case StepAnnotation step:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                StepCounterSubModeHost.Visibility = Visibility.Visible;
                SyncStepNumberStepper(step.Number);
                SizePresetHost.Visibility = Visibility.Visible;
                SyncSizeButtons(AnnotationStyleMetrics.InferStepBadgeSizePreset(step.Radius, styleDpiScale), AnnotationTool.StepCounter, normalStyle, activeStyle);
                ColorPaletteHost.Visibility = Visibility.Visible;
                ColorPaletteDivider.Visibility = Visibility.Visible;
                SubModeDivider.Visibility = Visibility.Visible;
                SyncColorSwatches(step.Color);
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
                byte effectiveDimAlpha = AnnotationExplainerMath.ResolveEffectiveSpotlightDimAlpha(session.CommittedItems);
                SyncSpotlightDimButtons(
                    AnnotationStyleMetrics.InferSpotlightSizePreset(effectiveDimAlpha > 0 ? effectiveDimAlpha : spotlight.DimAlpha),
                    normalStyle,
                    activeStyle);
                ColorPaletteHost.Visibility = Visibility.Collapsed;
                ColorPaletteDivider.Visibility = Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Visible;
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
                SyncColorSwatches(loupe.BorderColor);
                AnnotationHintText.Text = "拖源点拉引导线 · 拖镜缘缩放 · Delete 删除";
                return;

            default:
                ShapeSubModeHost.Visibility = Visibility.Collapsed;
                LineSubModeHost.Visibility = Visibility.Collapsed;
                SubModeDivider.Visibility = Visibility.Collapsed;
                SizePresetHost.Visibility = Visibility.Collapsed;
                ColorPaletteHost.Visibility = Visibility.Collapsed;
                ColorPaletteDivider.Visibility = Visibility.Collapsed;
                AnnotationHintText.Text = "单击选中标注 · 拖拽移动";
                return;
        }
    }

    private bool SyncDrawingSubModeHost(AnnotationSessionState session, Style normalStyle, Style activeStyle)
    {
        bool showShape = session.ActiveToolGroup == AnnotationToolGroup.Shape;
        bool showLine = session.ActiveToolGroup == AnnotationToolGroup.Line;
        bool showRegion = AnnotationToolMetadata.SupportsRegionDrawMode(session.ActiveTool);
        bool showStep = session.ActiveToolGroup == AnnotationToolGroup.StepCounter;
        bool showSpotlight = session.ActiveToolGroup == AnnotationToolGroup.Spotlight;

        ShapeSubModeHost.Visibility = showShape ? Visibility.Visible : Visibility.Collapsed;
        LineSubModeHost.Visibility = showLine ? Visibility.Visible : Visibility.Collapsed;
        RegionDrawModeHost.Visibility = showRegion ? Visibility.Visible : Visibility.Collapsed;
        StepCounterSubModeHost.Visibility = showStep ? Visibility.Visible : Visibility.Collapsed;
        SpotlightSubModeHost.Visibility = showSpotlight ? Visibility.Visible : Visibility.Collapsed;

        if (showShape)
        {
            SyncShapeSubButtons(session.ShapeKind, session.ShapeFillMode, normalStyle, activeStyle);
            return true;
        }

        if (showLine)
        {
            LineArrowButton.Style = session.LineKind == AnnotationLineKind.Arrow ? activeStyle : normalStyle;
            LineStraightButton.Style = session.LineKind == AnnotationLineKind.Line ? activeStyle : normalStyle;
            return true;
        }

        if (showRegion)
        {
            if (session.ActiveTool == AnnotationTool.Eraser)
            {
                EraserObjectModeButton.Visibility = Visibility.Visible;
                RegionBrushModeButton.Style = session.EraserMode == AnnotationEraserMode.Brush ? activeStyle : normalStyle;
                RegionRectModeButton.Style = session.EraserMode == AnnotationEraserMode.Rectangle ? activeStyle : normalStyle;
                EraserObjectModeButton.Style = session.EraserMode == AnnotationEraserMode.Object ? activeStyle : normalStyle;
            }
            else
            {
                EraserObjectModeButton.Visibility = Visibility.Collapsed;
                AnnotationRegionDrawMode mode = session.GetRegionDrawMode(session.ActiveTool);
                RegionBrushModeButton.Style = mode == AnnotationRegionDrawMode.Brush ? activeStyle : normalStyle;
                RegionRectModeButton.Style = mode == AnnotationRegionDrawMode.Rectangle ? activeStyle : normalStyle;
            }

            return true;
        }

        if (showStep)
        {
            SyncStepNumberStepper(session.NextStepNumber);
            return true;
        }

        if (showSpotlight)
        {
            SpotlightRectButton.Style = session.SpotlightShape == AnnotationSpotlightShape.Rectangle ? activeStyle : normalStyle;
            SpotlightRoundedRectButton.Style = session.SpotlightShape == AnnotationSpotlightShape.RoundedRectangle ? activeStyle : normalStyle;
            return true;
        }

        return false;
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

    private void SyncShapeSubButtons(
        AnnotationShapeKind kind,
        AnnotationShapeFillMode fillMode,
        Style normalStyle,
        Style activeStyle)
    {
        ShapeRectButton.Style = kind == AnnotationShapeKind.Rectangle ? activeStyle : normalStyle;
        ShapeRoundedRectButton.Style = kind == AnnotationShapeKind.RoundedRectangle ? activeStyle : normalStyle;
        ShapeEllipseButton.Style = kind == AnnotationShapeKind.Ellipse ? activeStyle : normalStyle;
        ShapeStrokeModeButton.Style = fillMode == AnnotationShapeFillMode.Stroke ? activeStyle : normalStyle;
        ShapeFillModeButton.Style = fillMode == AnnotationShapeFillMode.Fill ? activeStyle : normalStyle;
    }

    private void SyncDynamicIcons(AnnotationSessionState session, Style strokeStyle, Style fillStyle)
    {
        bool filled = session.ShapeFillMode == AnnotationShapeFillMode.Fill;
        string shapeKey = (session.ShapeKind, filled) switch
        {
            (AnnotationShapeKind.RoundedRectangle, false) => "IconRoundedRectGeometry",
            (AnnotationShapeKind.RoundedRectangle, true) => "IconRoundedRectFillGeometry",
            (AnnotationShapeKind.Ellipse, false) => "IconEllipseGeometry",
            (AnnotationShapeKind.Ellipse, true) => "IconEllipseFillGeometry",
            (_, true) => "IconRectFillGeometry",
            _ => "IconRectGeometry"
        };
        ShapeGroupIconPath.Style = filled ? fillStyle : strokeStyle;
        ShapeGroupIconPath.Data = (Geometry)FindResource(shapeKey);

        LineGroupIconPath.Data = (Geometry)FindResource(
            session.LineKind == AnnotationLineKind.Line ? "IconLineGeometry" : "IconArrowGeometry");

        EraserToolButton.ToolTip = session.EraserMode switch
        {
            AnnotationEraserMode.Rectangle => "橡皮擦 · 拉矩形框 (7)",
            AnnotationEraserMode.Object => "橡皮擦 · 对象整擦 (7)",
            _ => "橡皮擦 · 自由涂抹 (7)"
        };

        SpotlightToolButton.ToolTip = session.SpotlightShape == AnnotationSpotlightShape.Rectangle
            ? "聚光灯 · 矩形高亮 (9)"
            : "聚光灯 · 圆角高亮 (9)";
    }

    private void SyncSizeButtons(AnnotationSizePreset preset, AnnotationTool tool, Style normalStyle, Style activeStyle)
    {
        (string smallTip, string mediumTip, string largeTip) = tool switch
        {
            AnnotationTool.Text => ("小号字号", "中号字号", "大号字号"),
            AnnotationTool.Mosaic => ("细马赛克", "中马赛克", "粗马赛克"),
            AnnotationTool.Pen => ("细画笔", "中画笔", "粗画笔"),
            AnnotationTool.Highlighter => ("细记号笔", "中记号笔", "粗记号笔"),
            AnnotationTool.Eraser => ("小橡皮", "中橡皮", "大橡皮"),
            AnnotationTool.StepCounter => ("小号标号", "中号标号", "大号标号"),
            _ => ("细线宽", "中线宽", "粗线宽")
        };

        SizeSmallButton.ToolTip = smallTip;
        SizeMediumButton.ToolTip = mediumTip;
        SizeLargeButton.ToolTip = largeTip;
        SizeSmallButton.Style = preset == AnnotationSizePreset.Small ? activeStyle : normalStyle;
        SizeMediumButton.Style = preset == AnnotationSizePreset.Medium ? activeStyle : normalStyle;
        SizeLargeButton.Style = preset == AnnotationSizePreset.Large ? activeStyle : normalStyle;
    }

    private void SyncColorSwatches(AnnotationColor activeColor)
    {
        IReadOnlyList<AnnotationColor> palette = AnnotationColor.DefaultPalette;
        for (int i = 0; i < _colorSwatchButtons.Length && i < palette.Count; i++)
        {
            bool selected = palette[i] == activeColor;
            _colorSwatchButtons[i].BorderBrush = selected ? Brushes.White : SwatchNormalBorderBrush;
            _colorSwatchButtons[i].BorderThickness = selected ? new Thickness(2) : new Thickness(1);
        }
    }

    private static bool ShouldShowSizePresets(AnnotationSessionState session) => session.ActiveTool switch
    {
        AnnotationTool.Rectangle or AnnotationTool.RoundedRectangle or AnnotationTool.Ellipse => session.ShapeFillMode == AnnotationShapeFillMode.Stroke,
        AnnotationTool.Highlighter => session.HighlighterDrawMode == AnnotationRegionDrawMode.Brush,
        AnnotationTool.Eraser => session.EraserMode == AnnotationEraserMode.Brush,
        AnnotationTool.Text => false,
        AnnotationTool.Spotlight => false,
        AnnotationTool.Loupe => false,
        _ => true
    };

    private static string GetHintText(AnnotationSessionState session)
    {
        if (session.IsClickPlacingLine)
        {
            return session.ClickPlacingFixedPointCount >= 2 ? "右键/双击完成 · Backspace 退点" : "单击加拐点 · Shift 锁角";
        }

        return session.ActiveTool switch
        {
            AnnotationTool.Text => "Enter 提交 · Shift+Enter 换行",
            AnnotationTool.Rectangle or AnnotationTool.RoundedRectangle or AnnotationTool.Ellipse => "按住 Shift 正形",
            AnnotationTool.Arrow or AnnotationTool.Line => "拖拽单段 / 单击连折线",
            AnnotationTool.Eraser => session.EraserMode switch
            {
                AnnotationEraserMode.Rectangle => "拉框擦除 · E/Esc 完成",
                AnnotationEraserMode.Object => "划过整条擦除 · Ctrl+Z 撤销",
                _ => "涂抹擦除 · E/Esc 完成"
            },
            AnnotationTool.StepCounter => "单击打编号 · 拖拽拉尖尾 · E/Esc 完成",
            AnnotationTool.Spotlight => "拖拽框选高亮区 · 可画多处 · E/Esc 完成",
            AnnotationTool.Loupe => "轻点默认 / 拖拽调半径 · 拖圆心拉引导线",
            _ => "滚轮缩放 · E/Esc 完成"
        };
    }
}
