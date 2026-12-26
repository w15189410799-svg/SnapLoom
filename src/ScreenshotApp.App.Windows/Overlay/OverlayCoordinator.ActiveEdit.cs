using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Selection;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层协调器的线条单点定位（#10）与活跃矢量标注二次编辑（#5）交互扩展（partial class）。
/// </summary>
public sealed partial class OverlayCoordinator
{
    internal bool ShouldCaptureMouseOnLeftButtonDown(int physicalX, int physicalY)
    {
        if (_activeSession is null)
        {
            return false;
        }

        if (_activeSession.Phase != SelectionPhase.Selected ||
            _activeSession.Selection.IsEmpty ||
            !_activeAnnotations.IsAnnotationModeActive)
        {
            return true;
        }

        if (_activeAnnotations.IsClickPlacingLine || _activeAnnotations.IsEditingText)
        {
            return false;
        }

        if (_activeAnnotations.ActiveTool == AnnotationTool.Select)
        {
            return ShouldCaptureMouseInSelectTool(physicalX, physicalY);
        }

        if (_activeAnnotations.HasActiveAnnotation)
        {
            double dpiScale = ResolveDpiScaleAt(physicalX, physicalY);
            if (_activeAnnotations.HitTestActiveAnnotation(physicalX, physicalY, dpiScale) != AnnotationEditHandle.None)
            {
                return true;
            }
        }

        return _activeAnnotations.ActiveTool != AnnotationTool.Text;
    }

    internal bool TryHandleAnnotationDoubleClick(int physicalX, int physicalY, bool isShiftPressed = false)
    {
        if (_activeSession is null ||
            _activeSession.Phase != SelectionPhase.Selected ||
            _activeSession.Selection.IsEmpty ||
            !_activeAnnotations.IsAnnotationModeActive ||
            _activeAnnotations.IsEditingText)
        {
            return false;
        }

        if (_activeAnnotations.IsClickPlacingLine)
        {
            if (ContainsPoint(_activeSession.Selection, physicalX, physicalY))
            {
                if (_isOcrBusy)
                {
                    CancelActiveOcrOperation(clearFeedback: true);
                }

                double clickDpiScale = ResolveDpiScaleAt(physicalX, physicalY);
                _activeSession.OnPointerMove(physicalX, physicalY);
                _ = _activeAnnotations.FinishClickPlacingPolylineAtPoint(
                    physicalX,
                    physicalY,
                    _activeSession.Selection,
                    isShiftPressed,
                    clickDpiScale);
                RefreshAllOverlays();
            }

            return true;
        }

        if (_activeAnnotations.ActiveTool == AnnotationTool.Select)
        {
            return TryHandleSelectToolDoubleClick(physicalX, physicalY);
        }

        if (_activeAnnotations.ActiveAnnotation is not TextAnnotation)
        {
            return false;
        }

        double dpiScale = ResolveDpiScaleAt(physicalX, physicalY);
        if (_activeAnnotations.HitTestActiveAnnotation(physicalX, physicalY, dpiScale) != AnnotationEditHandle.Body)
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

    internal void HandleBackspaceAnnotation(bool isShiftPressed = false)
    {
        if (_activeSession is null ||
            _activeSession.Phase != SelectionPhase.Selected ||
            _activeAnnotations.IsEditingText)
        {
            return;
        }

        if (_activeAnnotations.IsClickPlacingLine)
        {
            if (_activeAnnotations.StepBackClickPlacingVertex(_activeSession.Selection, isShiftPressed))
            {
                RefreshAllOverlays();
            }

            return;
        }

        HandleDeleteActiveAnnotation();
    }

    internal void HandleDeleteActiveAnnotation()
    {
        if (_activeSession is null ||
            _activeSession.Phase != SelectionPhase.Selected ||
            _activeAnnotations.IsEditingText)
        {
            return;
        }

        if (_activeAnnotations.DeleteActiveAnnotation())
        {
            RefreshAllOverlays();
        }
    }

    private void HandleAnnotationModeLeftButtonDown(int physicalX, int physicalY, bool isShiftPressed)
    {
        if (_activeSession is null)
        {
            return;
        }

        if (_activeAnnotations.ActiveTool == AnnotationTool.Select)
        {
            HandleSelectToolLeftButtonDown(physicalX, physicalY);
            return;
        }

        _activeSession.OnPointerMove(physicalX, physicalY);
        bool insideSelection = ContainsPoint(_activeSession.Selection, physicalX, physicalY);
        double dpiScale = ResolveDpiScaleAt(physicalX, physicalY);

        // 1. 连续多点折线定位态：选区内每次左键单击追加新拐点（>= MinPolylineSegmentLengthPixels），继续保持连线预览
        if (_activeAnnotations.IsClickPlacingLine)
        {
            if (insideSelection)
            {
                if (_isOcrBusy)
                {
                    CancelActiveOcrOperation(clearFeedback: true);
                }

                _ = _activeAnnotations.TryAddClickPlacingVertex(
                    physicalX,
                    physicalY,
                    _activeSession.Selection,
                    isShiftPressed);
                RefreshAllOverlays();
            }

            return;
        }

        // 2. 内联文字输入态：点选编辑框外先提交草稿（非空文字转为活跃可编辑态；空草稿若点在选区内则立即在点击处开新框）
        if (_activeAnnotations.IsEditingText)
        {
            bool committedText = _activeAnnotations.CommitTextEdit();
            if (!committedText && insideSelection && _activeAnnotations.ActiveTool == AnnotationTool.Text)
            {
                if (_isOcrBusy)
                {
                    CancelActiveOcrOperation(clearFeedback: true);
                }

                _ = _activeAnnotations.BeginTextEdit(physicalX, physicalY, _activeSession.Selection, dpiScale);
            }

            RefreshAllOverlays();
            return;
        }

        // 3. 命中活跃矢量标注的锚点或主体/边框：直接进入拖拽微调（优先于 insideSelection，确保紧贴选区边缘的锚点也可抓起）
        if (_activeAnnotations.HasActiveAnnotation &&
            _activeAnnotations.TryBeginActiveHandleEdit(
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

        // 4. 点击选区空白处：先固化当前活跃标注，并立即以当前点开始绘制新标注（零多余点击）；点击选区外仅固化当前活跃标注
        _ = _activeAnnotations.CommitActiveAnnotation();

        if (insideSelection)
        {
            if (_isOcrBusy)
            {
                CancelActiveOcrOperation(clearFeedback: true);
            }

            if (_activeAnnotations.ActiveTool == AnnotationTool.Text)
            {
                _ = _activeAnnotations.BeginTextEdit(physicalX, physicalY, _activeSession.Selection, dpiScale);
            }
            else
            {
                _ = _activeAnnotations.BeginStroke(physicalX, physicalY, _activeSession.Selection, dpiScale, isShiftPressed);
            }
        }

        RefreshAllOverlays();
    }

    internal double ResolveActiveStyleDpiScale()
    {
        if (_activeAnnotations.ActiveTextDraft is { } draft)
        {
            return ResolveDpiScaleAt(draft.Anchor.X, draft.Anchor.Y);
        }

        if (_activeAnnotations.IsClickPlacingLine && _activeAnnotations.InProgressItem is PolylineAnnotation previewPolyline)
        {
            return ResolveDpiScaleAt(previewPolyline.Start.X, previewPolyline.Start.Y);
        }

        if (_activeAnnotations.ActiveAnnotation is { } active)
        {
            return active switch
            {
                ShapeAnnotation shape => ResolveDpiScaleAt(
                    shape.Bounds.Left + (shape.Bounds.Width / 2),
                    shape.Bounds.Top + (shape.Bounds.Height / 2)),
                PolylineAnnotation polyline => ResolveDpiScaleAt(polyline.Start.X, polyline.Start.Y),
                TextAnnotation text => ResolveDpiScaleAt(text.Anchor.X, text.Anchor.Y),
                StepAnnotation step => ResolveDpiScaleAt(step.Center.X, step.Center.Y),
                SpotlightAnnotation spotlight => ResolveDpiScaleAt(
                    spotlight.Bounds.Left + (spotlight.Bounds.Width / 2),
                    spotlight.Bounds.Top + (spotlight.Bounds.Height / 2)),
                LoupeAnnotation loupe => ResolveDpiScaleAt(loupe.LensCenter.X, loupe.LensCenter.Y),
                _ => _activeSession is not null
                    ? ResolveDpiScaleAt(_activeSession.CursorX, _activeSession.CursorY)
                    : 1.0
            };
        }

        return _activeSession is not null
            ? ResolveDpiScaleAt(_activeSession.CursorX, _activeSession.CursorY)
            : 1.0;
    }
}
