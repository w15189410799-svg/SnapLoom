using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Selection;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层协调器的独立选择工具（AnnotationTool.Select）交互扩展（partial class）：
/// 负责逆序 Z-order 单选、一次动作“选中 + 平移”、双击重编历史文字及空白处安全取消选中。
/// </summary>
public sealed partial class OverlayCoordinator
{
    private bool ShouldCaptureMouseInSelectTool(int physicalX, int physicalY)
    {
        if (_activeSession is null ||
            _activeSession.Phase != SelectionPhase.Selected ||
            _activeSession.Selection.IsEmpty ||
            _activeAnnotations.IsEditingText)
        {
            return false;
        }

        double dpiScale = ResolveDpiScaleAt(physicalX, physicalY);
        if (_activeAnnotations.HitTestForSelectTool(
            physicalX,
            physicalY,
            _activeSession.Selection,
            dpiScale).IsHit)
        {
            return true;
        }

        return TryHitAutoRedactedMosaicForInteraction(physicalX, physicalY, out _);
    }

    private void HandleSelectToolLeftButtonDown(int physicalX, int physicalY)
    {
        if (_activeSession is null)
        {
            return;
        }

        _activeSession.OnPointerMove(physicalX, physicalY);

        if (_activeAnnotations.IsEditingText)
        {
            _ = _activeAnnotations.CommitTextEdit();
            RefreshAllOverlays();
            return;
        }

        double dpiScale = ResolveDpiScaleAt(physicalX, physicalY);
        if (_activeAnnotations.TrySelectAndBeginDragAt(
            physicalX,
            physicalY,
            _activeSession.Selection,
            dpiScale,
            ResolveActiveStyleDpiScale()))
        {
            if (_isOcrBusy)
            {
                CancelActiveOcrOperation(clearFeedback: true);
            }

            RefreshAllOverlays();
            return;
        }

        if (TryBeginPendingAutoRedactionRemoval(physicalX, physicalY, startedInNoneMode: false))
        {
            return;
        }

        RefreshAllOverlays();
    }

    private bool TryHandleSelectToolDoubleClick(int physicalX, int physicalY)
    {
        if (_activeSession is null ||
            _activeSession.Phase != SelectionPhase.Selected ||
            _activeSession.Selection.IsEmpty ||
            _activeAnnotations.IsEditingText)
        {
            return false;
        }

        double dpiScale = ResolveDpiScaleAt(physicalX, physicalY);
        AnnotationSelectionHit hit = _activeAnnotations.HitTestForSelectTool(
            physicalX,
            physicalY,
            _activeSession.Selection,
            dpiScale);

        if (!hit.IsHit ||
            hit.Handle != AnnotationEditHandle.Body ||
            hit.Index < 0 ||
            hit.Index >= _activeAnnotations.CommittedItems.Count ||
            _activeAnnotations.CommittedItems[hit.Index] is not TextAnnotation)
        {
            return false;
        }

        if (!_activeAnnotations.TrySelectAnnotationByIndex(hit.Index))
        {
            return false;
        }

        if (_activeAnnotations.BeginReeditActiveText())
        {
            if (_isOcrBusy)
            {
                CancelActiveOcrOperation(clearFeedback: true);
            }

            RefreshAllOverlays();
            RestoreFocusToActiveTextEditor();
            return true;
        }

        return false;
    }
}
