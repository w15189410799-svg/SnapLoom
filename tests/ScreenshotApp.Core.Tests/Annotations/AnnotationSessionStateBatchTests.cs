using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AnnotationSessionStateBatchTests
{
    private static readonly PixelRect Selection = new(0, 0, 600, 400);

    [Fact]
    public void AddCommittedBatch_EmptyOrNull_ReturnsZeroAndDoesNotAlterHistoryOrRedo()
    {
        AnnotationSessionState state = new();
        state.SelectTool(AnnotationTool.Rectangle);
        Assert.True(state.BeginStroke(10, 10, Selection));
        Assert.True(state.UpdateStroke(110, 80, Selection));
        Assert.True(state.CommitStroke());
        Assert.True(state.Undo());
        Assert.True(state.CanRedo);

        Assert.Equal(0, state.AddCommittedBatch(null));
        Assert.Equal(0, state.AddCommittedBatch([]));
        Assert.False(state.CanUndo);
        Assert.True(state.CanRedo);
        Assert.Empty(state.CommittedItems);
    }

    [Fact]
    public void AddCommittedBatch_SingleUndoAndRedoAreAtomicAndPreserveActiveToolAndStyles()
    {
        AnnotationSessionState state = new();
        state.SelectTool(AnnotationTool.Rectangle);
        state.SetColor(AnnotationColor.Blue);
        state.SetSizePreset(AnnotationSizePreset.Large);

        MosaicRectAnnotation[] batch =
        [
            new(new PixelRect(20, 20, 120, 24), 12),
            new(new PixelRect(20, 60, 160, 24), 12),
            new(new PixelRect(20, 100, 140, 24), 12)
        ];

        int added = state.AddCommittedBatch(batch);

        Assert.Equal(3, added);
        Assert.Equal(3, state.CommittedItems.Count);
        Assert.Equal(AnnotationTool.Rectangle, state.ActiveTool);
        Assert.Equal(AnnotationColor.Blue, state.Color);
        Assert.Equal(AnnotationSizePreset.Large, state.SizePreset);
        Assert.False(state.HasActiveAnnotation);
        Assert.True(state.CanUndo);
        Assert.False(state.CanRedo);

        Assert.True(state.Undo());
        Assert.Empty(state.CommittedItems);
        Assert.False(state.CanUndo);
        Assert.True(state.CanRedo);

        Assert.True(state.Redo());
        Assert.Equal(3, state.CommittedItems.Count);
        Assert.Equal(batch[0], state.CommittedItems[0]);
        Assert.Equal(batch[1], state.CommittedItems[1]);
        Assert.Equal(batch[2], state.CommittedItems[2]);
        Assert.True(state.CanUndo);
        Assert.False(state.CanRedo);
    }

    [Fact]
    public void AddCommittedBatch_CommitsPendingTextDraftBeforeAppendingBatch()
    {
        AnnotationSessionState state = new();
        state.SelectTool(AnnotationTool.Text);
        Assert.True(state.BeginTextEdit(30, 30, Selection));
        state.UpdateTextDraft("Memo");

        MosaicRectAnnotation mosaic = new(new PixelRect(100, 100, 80, 20), 12);
        Assert.Equal(1, state.AddCommittedBatch([mosaic]));

        Assert.False(state.IsEditingText);
        Assert.Equal(2, state.CommittedItems.Count);
        Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(mosaic, state.CommittedItems[1]);

        Assert.True(state.Undo());
        Assert.Single(state.CommittedItems);
        Assert.IsType<TextAnnotation>(state.CommittedItems[0]);

        Assert.True(state.Undo());
        Assert.Empty(state.CommittedItems);
    }

    [Fact]
    public void AddCommittedBatch_InterleavedWithAddModifyDelete_MaintainsExactUndoRedoConsistency()
    {
        AnnotationSessionState state = new();

        // 1) Add rectangle at index 0
        state.SelectTool(AnnotationTool.Rectangle);
        Assert.True(state.BeginStroke(10, 10, Selection));
        Assert.True(state.UpdateStroke(110, 90, Selection));
        Assert.True(state.CommitStroke());
        AnnotationItem originalRect = state.CommittedItems[0];

        // 2) Add batch of 2 mosaics at indices 1..2
        MosaicRectAnnotation m1 = new(new PixelRect(20, 120, 140, 20), 12);
        MosaicRectAnnotation m2 = new(new PixelRect(20, 160, 140, 20), 12);
        Assert.Equal(2, state.AddCommittedBatch([m1, m2]));

        // 3) Add arrow at index 3
        state.SelectTool(AnnotationTool.Arrow);
        Assert.True(state.BeginStroke(200, 50, Selection));
        Assert.True(state.UpdateStroke(340, 120, Selection));
        Assert.True(state.CommitStroke());
        AnnotationItem arrow = state.CommittedItems[3];

        // 4) Switch to Select tool: mosaics must remain unselectable, rect at index 0 is selectable & editable
        state.SelectTool(AnnotationTool.Select);
        Assert.False(state.TrySelectAnnotationAt(50, 130, Selection));
        Assert.True(state.TrySelectAnnotationAt(10, 50, Selection));
        Assert.Equal(0, state.ActiveAnnotationIndex);
        state.SetColor(AnnotationColor.Green);
        AnnotationItem modifiedRect = state.CommittedItems[0];
        Assert.NotEqual(originalRect, modifiedRect);

        // 5) Select and delete arrow at index 3
        Assert.True(state.TrySelectAnnotationByIndex(3));
        Assert.True(state.DeleteActiveAnnotation());
        Assert.Equal(3, state.CommittedItems.Count);

        // Undo 1: restore deleted arrow -> [modifiedRect, m1, m2, arrow]
        Assert.True(state.Undo());
        Assert.Equal([modifiedRect, m1, m2, arrow], state.CommittedItems);

        // Undo 2: revert rect color modification -> [originalRect, m1, m2, arrow]
        Assert.True(state.Undo());
        Assert.Equal([originalRect, m1, m2, arrow], state.CommittedItems);

        // Undo 3: remove arrow -> [originalRect, m1, m2]
        Assert.True(state.Undo());
        Assert.Equal([originalRect, m1, m2], state.CommittedItems);

        // Undo 4: atomically remove entire mosaic batch -> [originalRect]
        Assert.True(state.Undo());
        Assert.Equal([originalRect], state.CommittedItems);

        // Undo 5: remove original rect -> []
        Assert.True(state.Undo());
        Assert.Empty(state.CommittedItems);
        Assert.False(state.CanUndo);

        // Redo all 5 steps back to exact final state -> [modifiedRect, m1, m2]
        Assert.True(state.Redo());
        Assert.Equal([originalRect], state.CommittedItems);
        Assert.True(state.Redo());
        Assert.Equal([originalRect, m1, m2], state.CommittedItems);
        Assert.True(state.Redo());
        Assert.Equal([originalRect, m1, m2, arrow], state.CommittedItems);
        Assert.True(state.Redo());
        Assert.Equal([modifiedRect, m1, m2, arrow], state.CommittedItems);
        Assert.True(state.Redo());
        Assert.Equal([modifiedRect, m1, m2], state.CommittedItems);
        Assert.False(state.CanRedo);
    }
}
