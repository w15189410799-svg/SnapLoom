using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class PerToolStyleMemoryTests
{
    private static readonly PixelRect Selection = new(0, 0, 400, 300);

    [Fact]
    public void Defaults_MatchSpecificationForAllSevenDrawingToolGroups()
    {
        AnnotationSessionState state = new();

        Assert.Equal(AnnotationColor.Red, state.GetToolColor(AnnotationToolGroup.Shape));
        Assert.Equal(AnnotationSizePreset.Medium, state.GetToolSizePreset(AnnotationToolGroup.Shape));

        Assert.Equal(AnnotationColor.Red, state.GetToolColor(AnnotationToolGroup.Line));
        Assert.Equal(AnnotationSizePreset.Medium, state.GetToolSizePreset(AnnotationToolGroup.Line));

        Assert.Equal(AnnotationColor.Red, state.GetToolColor(AnnotationToolGroup.Pen));
        Assert.Equal(AnnotationSizePreset.Medium, state.GetToolSizePreset(AnnotationToolGroup.Pen));

        // 记号笔开箱默认琥珀黄 + 粗号
        Assert.Equal(AnnotationColor.Amber, state.GetToolColor(AnnotationToolGroup.Highlighter));
        Assert.Equal(AnnotationSizePreset.Large, state.GetToolSizePreset(AnnotationToolGroup.Highlighter));

        Assert.Equal(AnnotationSizePreset.Medium, state.GetToolSizePreset(AnnotationToolGroup.Mosaic));

        Assert.Equal(AnnotationColor.Red, state.GetToolColor(AnnotationToolGroup.Text));
        Assert.Equal(AnnotationSizePreset.Medium, state.GetToolSizePreset(AnnotationToolGroup.Text));

        Assert.Equal(AnnotationSizePreset.Medium, state.GetToolSizePreset(AnnotationToolGroup.Eraser));

        state.SelectToolGroup(AnnotationToolGroup.Highlighter);
        Assert.Equal(AnnotationColor.Amber, state.Color);
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);
    }

    [Fact]
    public void SwitchingTools_RestoresIndependentStyles_SharesSubtypes_AndNeverPollutesPeers()
    {
        AnnotationSessionState state = new();

        // 为 7 大绘制工具分别设定互不相同的颜色与粗细
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetColor(AnnotationColor.Blue);
        state.SetSizePreset(AnnotationSizePreset.Large);

        state.SelectToolGroup(AnnotationToolGroup.Line);
        state.SetColor(AnnotationColor.Green);
        state.SetSizePreset(AnnotationSizePreset.Small);

        state.SelectToolGroup(AnnotationToolGroup.Pen);
        state.SetColor(AnnotationColor.White);
        state.SetSizePreset(AnnotationSizePreset.Large);

        state.SelectToolGroup(AnnotationToolGroup.Highlighter);
        state.SetColor(AnnotationColor.Green);
        state.SetSizePreset(AnnotationSizePreset.Small);

        state.SelectToolGroup(AnnotationToolGroup.Mosaic);
        state.SetSizePreset(AnnotationSizePreset.Large);

        state.SelectToolGroup(AnnotationToolGroup.Text);
        state.SetColor(AnnotationColor.Black);
        state.SetSizePreset(AnnotationSizePreset.Small);

        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetSizePreset(AnnotationSizePreset.Small);

        // 同大类子类型共享：Shape 矩形 <-> 圆角矩形 <-> 椭圆
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.Equal(AnnotationColor.Blue, state.Color);
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);
        Assert.True(state.SetShapeKind(AnnotationShapeKind.RoundedRectangle));
        Assert.Equal(AnnotationColor.Blue, state.Color);
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);
        Assert.True(state.SetShapeKind(AnnotationShapeKind.Ellipse));
        Assert.Equal(AnnotationColor.Blue, state.Color);
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);

        // 同大类子类型共享：Line 箭头 <-> 直线
        state.SelectToolGroup(AnnotationToolGroup.Line);
        Assert.Equal(AnnotationColor.Green, state.Color);
        Assert.Equal(AnnotationSizePreset.Small, state.SizePreset);
        Assert.True(state.SetLineKind(AnnotationLineKind.Line));
        Assert.Equal(AnnotationColor.Green, state.Color);
        Assert.Equal(AnnotationSizePreset.Small, state.SizePreset);

        // 校验绘制出的实际图元严格使用各工具自己的独立样式
        Assert.True(state.BeginStroke(20, 20, Selection, dpiScale: 1.0));
        Assert.True(state.UpdateStroke(120, 20, Selection));
        Assert.True(state.CommitStroke());
        LineAnnotation line = Assert.IsType<LineAnnotation>(state.CommittedItems[^1]);
        Assert.Equal(AnnotationColor.Green, line.Color);
        Assert.Equal(AnnotationStyleMetrics.GetStrokeWidth(AnnotationSizePreset.Small, 1.0), line.StrokeWidth);

        state.SelectToolGroup(AnnotationToolGroup.Pen);
        Assert.Equal(AnnotationColor.White, state.Color);
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);

        state.SelectToolGroup(AnnotationToolGroup.Highlighter);
        Assert.Equal(AnnotationColor.Green, state.Color);
        Assert.Equal(AnnotationSizePreset.Small, state.SizePreset);

        state.SelectToolGroup(AnnotationToolGroup.Mosaic);
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);

        state.SelectToolGroup(AnnotationToolGroup.Text);
        Assert.Equal(AnnotationColor.Black, state.Color);
        Assert.Equal(AnnotationSizePreset.Small, state.SizePreset);

        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        Assert.Equal(AnnotationSizePreset.Small, state.SizePreset);
    }

    [Fact]
    public void ColorlessTools_FillAndRectModes_ClearAll_AndNoneFallback_PreserveIsolation()
    {
        AnnotationSessionState state = new();

        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetColor(AnnotationColor.Blue);
        state.SetSizePreset(AnnotationSizePreset.Large);

        // Shape 切 Fill 再切回 Stroke 不得丢失 SizePreset
        Assert.True(state.SetShapeFillMode(AnnotationShapeFillMode.Fill));
        Assert.Equal(AnnotationSizePreset.Large, state.GetToolSizePreset(AnnotationToolGroup.Shape));
        Assert.True(state.SetShapeFillMode(AnnotationShapeFillMode.Stroke));
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);

        // Highlighter / Eraser 切 Rectangle 再切回 Brush 不得丢失 SizePreset
        state.SelectToolGroup(AnnotationToolGroup.Highlighter);
        state.SetSizePreset(AnnotationSizePreset.Small);
        Assert.True(state.SetRegionDrawMode(AnnotationTool.Highlighter, AnnotationRegionDrawMode.Rectangle));
        Assert.Equal(AnnotationSizePreset.Small, state.GetToolSizePreset(AnnotationToolGroup.Highlighter));
        Assert.True(state.SetRegionDrawMode(AnnotationTool.Highlighter, AnnotationRegionDrawMode.Brush));
        Assert.Equal(AnnotationSizePreset.Small, state.SizePreset);

        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetSizePreset(AnnotationSizePreset.Large);
        Assert.True(state.SetRegionDrawMode(AnnotationTool.Eraser, AnnotationRegionDrawMode.Rectangle));
        Assert.Equal(AnnotationSizePreset.Large, state.GetToolSizePreset(AnnotationToolGroup.Eraser));
        Assert.True(state.SetRegionDrawMode(AnnotationTool.Eraser, AnnotationRegionDrawMode.Brush));
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);

        // 无色工具调用 SetColor 安全忽略，绝不污染任何工具或回退色
        AnnotationColor fallbackBefore = state.FallbackColor;
        state.SelectToolGroup(AnnotationToolGroup.Mosaic);
        state.SetColor(AnnotationColor.White);
        state.SelectToolGroup(AnnotationToolGroup.Eraser);
        state.SetColor(AnnotationColor.Black);
        Assert.Equal(fallbackBefore, state.FallbackColor);
        Assert.Equal(AnnotationColor.Blue, state.GetToolColor(AnnotationToolGroup.Shape));
        Assert.Equal(AnnotationColor.Amber, state.GetToolColor(AnnotationToolGroup.Highlighter));
        Assert.False(state.SetToolColor(AnnotationToolGroup.Mosaic, AnnotationColor.Green));
        Assert.False(state.SetToolColor(AnnotationToolGroup.Eraser, AnnotationColor.Green));

        // ClearAll() 清理画布图元后，7 大工具独立记忆必须完整保留
        state.SelectToolGroup(AnnotationToolGroup.Shape);
        Assert.True(state.BeginStroke(10, 10, Selection));
        Assert.True(state.UpdateStroke(80, 60, Selection));
        Assert.True(state.CommitStroke());
        state.ClearAll();
        Assert.Empty(state.CommittedItems);
        Assert.Equal(AnnotationTool.None, state.ActiveTool);
        Assert.Equal(AnnotationColor.Blue, state.GetToolColor(AnnotationToolGroup.Shape));
        Assert.Equal(AnnotationSizePreset.Large, state.GetToolSizePreset(AnnotationToolGroup.Shape));
        Assert.Equal(AnnotationSizePreset.Small, state.GetToolSizePreset(AnnotationToolGroup.Highlighter));
        Assert.Equal(AnnotationSizePreset.Large, state.GetToolSizePreset(AnnotationToolGroup.Eraser));

        // ActiveTool == None 时调用 SetColor/SetSizePreset 无异常更新回退槽位且不污染 7 大工具
        state.SetColor(AnnotationColor.Green);
        state.SetSizePreset(AnnotationSizePreset.Small);
        Assert.Equal(AnnotationColor.Green, state.Color);
        Assert.Equal(AnnotationSizePreset.Small, state.SizePreset);
        Assert.Equal(AnnotationColor.Blue, state.GetToolColor(AnnotationToolGroup.Shape));
        Assert.Equal(AnnotationSizePreset.Large, state.GetToolSizePreset(AnnotationToolGroup.Shape));

        // 非法枚举值安全忽略
        state.SelectToolGroup(AnnotationToolGroup.Pen);
        state.SetSizePreset((AnnotationSizePreset)999);
        Assert.Equal(AnnotationSizePreset.Medium, state.SizePreset);
    }

    [Fact]
    public void SelectTool_HistoricalEditAndHistoricalTextReedit_NeverPolluteToolStyles()
    {
        AnnotationSessionState state = new();

        state.SelectToolGroup(AnnotationToolGroup.Shape);
        state.SetColor(AnnotationColor.Blue);
        state.SetSizePreset(AnnotationSizePreset.Small);
        Assert.True(state.BeginStroke(20, 20, Selection));
        Assert.True(state.UpdateStroke(120, 90, Selection));
        Assert.True(state.CommitStroke());

        state.SelectToolGroup(AnnotationToolGroup.Text);
        state.SetColor(AnnotationColor.Green);
        state.SetSizePreset(AnnotationSizePreset.Small);
        Assert.True(state.BeginTextEdit(160, 40, Selection, dpiScale: 1.0));
        state.UpdateTextDraft("Hello");
        Assert.True(state.CommitTextEdit());

        AnnotationToolStyleSet snapshotBeforeSelect = state.GetToolStylesSnapshot();

        // Select 工具未选中任何标注时调用 SetColor/SetSizePreset 不得污染
        state.SelectToolGroup(AnnotationToolGroup.Select);
        state.SetColor(AnnotationColor.White);
        state.SetSizePreset(AnnotationSizePreset.Large);
        Assert.Equal(snapshotBeforeSelect, state.GetToolStylesSnapshot());

        // 单选历史图形并修改其颜色/线宽 -> 不得污染 Shape 记忆
        Assert.True(state.TrySelectAnnotationAt(70, 20, Selection));
        Assert.True(state.IsHistoricalSelectionActive);
        state.SetColor(AnnotationColor.White);
        state.SetSizePreset(AnnotationSizePreset.Large, activeDpiScale: 1.0, Selection);
        RectangleAnnotation editedRect = Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);
        Assert.Equal(AnnotationColor.White, editedRect.Color);
        Assert.Equal(snapshotBeforeSelect, state.GetToolStylesSnapshot());

        // 单选历史文字并双击重编改色/改字号 -> 不得污染 Text 记忆
        Assert.True(state.TrySelectAnnotationByIndex(1));
        Assert.True(state.BeginReeditActiveText());
        Assert.True(state.IsReeditingHistoricalText);
        state.SetColor(AnnotationColor.Amber);
        state.SetSizePreset(AnnotationSizePreset.Large, activeDpiScale: 1.0, Selection);
        state.UpdateTextDraft("Updated");
        Assert.True(state.CommitTextEdit());
        TextAnnotation editedText = Assert.IsType<TextAnnotation>(state.CommittedItems[1]);
        Assert.Equal(AnnotationColor.Amber, editedText.Color);
        Assert.Equal(AnnotationStyleMetrics.GetFontSize(AnnotationSizePreset.Large, 1.0), editedText.FontSize);
        Assert.Equal(snapshotBeforeSelect, state.GetToolStylesSnapshot());
    }
}
