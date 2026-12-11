namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 标注工具大类与子模式状态扩展（图形子类型/填充、线条子类型、区域工具涂抹/拉框模式）。
/// 所有偏好状态在 ClearAll 清理画布图元时保持不变，供跨会话持久化记忆。
/// </summary>
public sealed partial class AnnotationSessionState
{
    public AnnotationToolGroup ActiveToolGroup => AnnotationToolMetadata.GetGroup(ActiveTool);

    public AnnotationShapeKind ShapeKind { get; private set; } = AnnotationShapeKind.Rectangle;

    public AnnotationShapeFillMode ShapeFillMode { get; private set; } = AnnotationShapeFillMode.Stroke;

    public AnnotationLineKind LineKind { get; private set; } = AnnotationLineKind.Arrow;

    public AnnotationRegionDrawMode MosaicDrawMode { get; private set; } = AnnotationRegionDrawMode.Brush;

    public AnnotationRegionDrawMode HighlighterDrawMode { get; private set; } = AnnotationRegionDrawMode.Brush;

    public AnnotationRegionDrawMode EraserDrawMode { get; private set; } = AnnotationRegionDrawMode.Brush;

    public AnnotationEraserMode EraserMode { get; private set; } = AnnotationEraserMode.Brush;

    public AnnotationTool ResolveToolForGroup(AnnotationToolGroup group)
    {
        return group switch
        {
            AnnotationToolGroup.Shape => AnnotationToolMetadata.ToAnnotationTool(ShapeKind),
            AnnotationToolGroup.Line => AnnotationToolMetadata.ToAnnotationTool(LineKind),
            AnnotationToolGroup.Pen => AnnotationTool.Pen,
            AnnotationToolGroup.Highlighter => AnnotationTool.Highlighter,
            AnnotationToolGroup.Mosaic => AnnotationTool.Mosaic,
            AnnotationToolGroup.Text => AnnotationTool.Text,
            AnnotationToolGroup.Eraser => AnnotationTool.Eraser,
            AnnotationToolGroup.Select => AnnotationTool.Select,
            AnnotationToolGroup.StepCounter => AnnotationTool.StepCounter,
            AnnotationToolGroup.Spotlight => AnnotationTool.Spotlight,
            AnnotationToolGroup.Loupe => AnnotationTool.Loupe,
            _ => AnnotationTool.None
        };
    }

    /// <summary>
    /// 切换主工具条 7 大类入口；再次点击当前已激活大类自动退回 AnnotationTool.None（回到选区微调态）。
    /// </summary>
    public void SelectToolGroup(AnnotationToolGroup group)
    {
        if (IsEditingText)
        {
            _ = CommitTextEdit();
        }

        FinalizePendingStrokeBeforeTransition();
        _ = CommitActiveAnnotation();

        if (group == AnnotationToolGroup.None || ActiveToolGroup == group)
        {
            ActiveTool = AnnotationTool.None;
            return;
        }

        ActiveTool = ResolveToolForGroup(group);
    }

    public bool SetShapeKind(AnnotationShapeKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            return false;
        }

        if (IsHistoricalSelectionActive)
        {
            return ApplyShapeKindToActive(kind);
        }

        bool changed = ShapeKind != kind;
        ShapeKind = kind;

        if (ActiveToolGroup == AnnotationToolGroup.Shape)
        {
            CancelStroke();
            ActiveTool = AnnotationToolMetadata.ToAnnotationTool(kind);
        }

        _ = ApplyShapeKindToActive(kind);
        return changed;
    }

    public bool SetShapeFillMode(AnnotationShapeFillMode fillMode)
    {
        if (!Enum.IsDefined(fillMode))
        {
            return false;
        }

        if (IsHistoricalSelectionActive)
        {
            return ApplyShapeFillModeToActive(fillMode);
        }

        bool changed = ShapeFillMode != fillMode;
        ShapeFillMode = fillMode;

        if (InProgressItem is ShapeAnnotation)
        {
            CancelStroke();
        }

        _ = ApplyShapeFillModeToActive(fillMode);
        return changed;
    }

    public bool SetLineKind(AnnotationLineKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            return false;
        }

        if (IsHistoricalSelectionActive)
        {
            return ApplyLineKindToActive(kind);
        }

        bool changed = LineKind != kind;
        LineKind = kind;

        if (ActiveToolGroup == AnnotationToolGroup.Line)
        {
            if (IsClickPlacingLine && InProgressItem is PolylineAnnotation)
            {
                // 与二级属性栏颜色/线宽行为统一：连线中途切换箭头<->直线实时无损转换当前预览并保持连线态。
                ConvertClickPlacingPolylineKind(kind);
            }
            else if (changed)
            {
                CancelStroke();
            }

            ActiveTool = AnnotationToolMetadata.ToAnnotationTool(kind);
        }

        _ = ApplyLineKindToActive(kind);
        return changed;
    }

    public AnnotationRegionDrawMode GetRegionDrawMode(AnnotationTool tool)
    {
        return tool switch
        {
            AnnotationTool.Mosaic => MosaicDrawMode,
            AnnotationTool.Highlighter => HighlighterDrawMode,
            AnnotationTool.Eraser => EraserDrawMode,
            _ => AnnotationRegionDrawMode.Brush
        };
    }

    public bool SetRegionDrawMode(AnnotationTool tool, AnnotationRegionDrawMode drawMode)
    {
        if (!Enum.IsDefined(drawMode) || !AnnotationToolMetadata.SupportsRegionDrawMode(tool))
        {
            return false;
        }

        bool changed = false;
        switch (tool)
        {
            case AnnotationTool.Mosaic:
                changed = MosaicDrawMode != drawMode;
                MosaicDrawMode = drawMode;
                break;

            case AnnotationTool.Highlighter:
                changed = HighlighterDrawMode != drawMode;
                HighlighterDrawMode = drawMode;
                break;

            case AnnotationTool.Eraser:
                AnnotationEraserMode mappedEraserMode = drawMode == AnnotationRegionDrawMode.Rectangle
                    ? AnnotationEraserMode.Rectangle
                    : AnnotationEraserMode.Brush;
                changed = EraserDrawMode != drawMode || EraserMode != mappedEraserMode;
                EraserDrawMode = drawMode;
                EraserMode = mappedEraserMode;
                break;
        }

        if (IsDrawing && ActiveTool == tool)
        {
            CancelStroke();
        }

        return changed;
    }

    public bool SetEraserMode(AnnotationEraserMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            return false;
        }

        bool changed = EraserMode != mode;
        EraserMode = mode;

        if (mode == AnnotationEraserMode.Brush)
        {
            EraserDrawMode = AnnotationRegionDrawMode.Brush;
        }
        else if (mode == AnnotationEraserMode.Rectangle)
        {
            EraserDrawMode = AnnotationRegionDrawMode.Rectangle;
        }

        if (IsDrawing && ActiveTool == AnnotationTool.Eraser)
        {
            CancelStroke();
        }

        return changed;
    }

    private void SyncSubtypeForTool(AnnotationTool tool)
    {
        switch (tool)
        {
            case AnnotationTool.Rectangle:
                ShapeKind = AnnotationShapeKind.Rectangle;
                break;

            case AnnotationTool.RoundedRectangle:
                ShapeKind = AnnotationShapeKind.RoundedRectangle;
                break;

            case AnnotationTool.Ellipse:
                ShapeKind = AnnotationShapeKind.Ellipse;
                break;

            case AnnotationTool.Arrow:
                LineKind = AnnotationLineKind.Arrow;
                break;

            case AnnotationTool.Line:
                LineKind = AnnotationLineKind.Line;
                break;
        }
    }
}
