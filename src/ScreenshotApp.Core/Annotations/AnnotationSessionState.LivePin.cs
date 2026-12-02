namespace ScreenshotApp.Core.Annotations;

/// <summary>
/// 活贴图原地二次编辑的初始矢量栈载入扩展（partial class）：
/// 载入历史标注至已提交栈且不污染本次编辑会话的撤销/重做栈，支持后续 Select 二次编辑、橡皮擦擦除与自动脱敏单块撤除。
/// </summary>
public sealed partial class AnnotationSessionState
{
    public void LoadInitialItems(IReadOnlyList<AnnotationItem>? items)
    {
        ClearAll();

        if (items is null || items.Count == 0)
        {
            return;
        }

        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is { } item)
            {
                _committedItems.Add(item);
            }
        }

        SyncNextStepNumberFromCommittedItems();
    }
}
