using System.Windows;
using System.Windows.Input;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图原地编辑态的工具落点分派、双击重编、自动脱敏命中判定、光标解析与鼠标捕获辅助（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    private void HandleSelectToolLeftDown(PixelPoint imgPt, Point localPos)
    {
        if (_editSession is null)
        {
            return;
        }

        if (_editSession.IsEditingText)
        {
            _ = _editSession.CommitTextEdit();
            RefreshAnnotationEditUi(repositionToolbar: true);
            return;
        }

        if (_editSession.TrySelectAndBeginDragAt(imgPt.X, imgPt.Y, ImageLocalBounds, SelectHitDpiScale, _dpiScaleX))
        {
            _isCapturedForAnnotation = TryCaptureAnnotationMouse();
            RefreshAnnotationEditUi(repositionToolbar: true);
            return;
        }

        if (TryHitPinAutoRedactedMosaic(imgPt, out int hitIdx))
        {
            _pinPendingRemoveAutoRedactedIndex = hitIdx;
            _pinPendingRemoveStartLogical = localPos;
            _pinPendingRemoveStartedInNoneMode = false;
            _isCapturedForAnnotation = TryCaptureAnnotationMouse();
            RefreshAnnotationEditUi(repositionToolbar: false);
            return;
        }

        RefreshAnnotationEditUi(repositionToolbar: true);
    }

    private void HandleDrawingToolLeftDown(PixelPoint imgPt)
    {
        if (_editSession is null)
        {
            return;
        }

        if (_editSession.IsClickPlacingLine)
        {
            _ = _editSession.TryAddClickPlacingVertex(imgPt.X, imgPt.Y, ImageLocalBounds, IsShiftModifierActive);
            RefreshAnnotationEditUi(repositionToolbar: true);
            return;
        }

        if (_editSession.IsEditingText)
        {
            bool committed = _editSession.CommitTextEdit();
            if (!committed && _editSession.ActiveTool == AnnotationTool.Text)
            {
                _ = _editSession.BeginTextEdit(imgPt.X, imgPt.Y, ImageLocalBounds, _dpiScaleX);
            }

            RefreshAnnotationEditUi(repositionToolbar: true);
            return;
        }

        if (_editSession.HasActiveAnnotation &&
            _editSession.TryBeginActiveHandleEdit(imgPt.X, imgPt.Y, ImageLocalBounds, SelectHitDpiScale, _dpiScaleX))
        {
            _isCapturedForAnnotation = TryCaptureAnnotationMouse();
            RefreshAnnotationEditUi(repositionToolbar: false);
            return;
        }

        _ = _editSession.CommitActiveAnnotation();
        if (_editSession.ActiveTool == AnnotationTool.Text)
        {
            _ = _editSession.BeginTextEdit(imgPt.X, imgPt.Y, ImageLocalBounds, _dpiScaleX);
        }
        else if (_editSession.BeginStroke(
                     imgPt.X,
                     imgPt.Y,
                     ImageLocalBounds,
                     _editSession is { ActiveTool: AnnotationTool.Eraser, EraserMode: AnnotationEraserMode.Object }
                         ? SelectHitDpiScale
                         : _dpiScaleX,
                     IsShiftModifierActive))
        {
            _isCapturedForAnnotation = TryCaptureAnnotationMouse();
        }

        RefreshAnnotationEditUi(repositionToolbar: true);
    }

    private bool TryHandleAnnotationDoubleClick(PixelPoint imgPt)
    {
        if (_editSession is null || _editSession.IsEditingText)
        {
            return false;
        }

        if (_editSession.IsClickPlacingLine)
        {
            _ = _editSession.FinishClickPlacingPolylineAtPoint(imgPt.X, imgPt.Y, ImageLocalBounds, IsShiftModifierActive, SelectHitDpiScale);
            RefreshAnnotationEditUi(repositionToolbar: true);
            return true;
        }

        if (_editSession.ActiveTool == AnnotationTool.Select)
        {
            AnnotationSelectionHit hit = _editSession.HitTestForSelectTool(imgPt.X, imgPt.Y, ImageLocalBounds, SelectHitDpiScale);
            if (hit.IsHit &&
                hit.Handle == AnnotationEditHandle.Body &&
                hit.Index >= 0 &&
                hit.Index < _editSession.CommittedItems.Count &&
                _editSession.CommittedItems[hit.Index] is TextAnnotation &&
                _editSession.TrySelectAnnotationByIndex(hit.Index) &&
                _editSession.BeginReeditActiveText())
            {
                RefreshAnnotationEditUi(repositionToolbar: true);
                return true;
            }

            return false;
        }

        if (_editSession.ActiveAnnotation is TextAnnotation &&
            _editSession.HitTestActiveAnnotation(imgPt.X, imgPt.Y, SelectHitDpiScale) == AnnotationEditHandle.Body &&
            _editSession.BeginReeditActiveText())
        {
            RefreshAnnotationEditUi(repositionToolbar: true);
            return true;
        }

        return false;
    }

    private bool TryHitPinAutoRedactedMosaic(PixelPoint imgPt, out int hitIndex)
    {
        hitIndex = -1;
        if (_editSession is null ||
            _editSession.IsEditingText ||
            _editSession.IsDrawing ||
            _editSession.IsDraggingActiveHandle ||
            _editSession.IsClickPlacingLine)
        {
            return false;
        }

        if (_editSession.ActiveTool == AnnotationTool.Select)
        {
            if (_editSession.HitTestForSelectTool(imgPt.X, imgPt.Y, ImageLocalBounds, SelectHitDpiScale).IsHit)
            {
                return false;
            }
        }
        else if (_editSession.ActiveTool != AnnotationTool.None)
        {
            return false;
        }

        int candidate = _editSession.HitTestAutoRedactedMosaicIndex(imgPt.X, imgPt.Y);
        if (candidate < 0)
        {
            return false;
        }

        hitIndex = candidate;
        return true;
    }

    private void SyncAutoRedactionUxStateBeforeRender()
    {
        if (_editSession is null)
        {
            _isPinAutoRedactionPeekActive = false;
            _pinHoveredAutoRedactedIndex = -1;
            return;
        }

        if (_isPinAutoRedactionPeekActive && (_editSession.IsEditingText || !_editSession.HasAnyAutoRedactedMosaic))
        {
            _isPinAutoRedactionPeekActive = false;
        }

        if (_pinPendingRemoveAutoRedactedIndex >= 0)
        {
            if (_pinPendingRemoveAutoRedactedIndex < _editSession.CommittedItems.Count &&
                _editSession.CommittedItems[_pinPendingRemoveAutoRedactedIndex] is MosaicRectAnnotation { IsAutoRedacted: true })
            {
                _pinHoveredAutoRedactedIndex = _pinPendingRemoveAutoRedactedIndex;
                return;
            }

            ClearPendingPinAutoRedactionRemoval();
        }

        _pinHoveredAutoRedactedIndex = _pinAnnotationCursorImagePoint is { } pt && TryHitPinAutoRedactedMosaic(pt, out int idx)
            ? idx
            : -1;
    }

    private void UpdateAnnotationCursor()
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        if (_pinHoveredAutoRedactedIndex >= 0)
        {
            Cursor = Cursors.Hand;
            return;
        }

        if (_editSession.IsDraggingActiveHandle)
        {
            Cursor = MapEditHandleCursor(_editSession.ActiveEditHandle);
            return;
        }

        if (_editSession.ActiveTool != AnnotationTool.Select &&
            !_editSession.IsDrawing &&
            !_editSession.IsEditingText &&
            _editSession.HasActiveAnnotation &&
            _pinAnnotationCursorImagePoint is { } activePt)
        {
            AnnotationEditHandle activeHit = _editSession.HitTestActiveAnnotation(activePt.X, activePt.Y, SelectHitDpiScale);
            if (activeHit != AnnotationEditHandle.None)
            {
                Cursor = MapEditHandleCursor(activeHit);
                return;
            }
        }

        Cursor = _editSession.ActiveTool switch
        {
            AnnotationTool.None => Cursors.SizeAll,
            AnnotationTool.Select => ResolveSelectOrActiveHandleCursor(),
            AnnotationTool.Text => Cursors.IBeam,
            AnnotationTool.Eraser when _editSession.EraserMode == AnnotationEraserMode.Object => ResolveObjectEraserCursor(),
            _ => Cursors.Cross
        };
    }

    private Cursor ResolveObjectEraserCursor()
    {
        if (_editSession is null)
        {
            return Cursors.Cross;
        }

        if (_editSession.IsObjectErasing)
        {
            return Cursors.Hand;
        }

        return _pinAnnotationCursorImagePoint is { } pt &&
               _editSession.HitTestObjectEraserCandidate(pt.X, pt.Y, SelectHitDpiScale) >= 0
            ? Cursors.Hand
            : Cursors.Cross;
    }

    private Cursor ResolveSelectOrActiveHandleCursor()
    {
        if (_editSession is null || _pinAnnotationCursorImagePoint is not { } pt)
        {
            return Cursors.Arrow;
        }

        AnnotationSelectionHit hit = _editSession.HitTestForSelectTool(pt.X, pt.Y, ImageLocalBounds, SelectHitDpiScale);
        return hit.Handle == AnnotationEditHandle.None
            ? Cursors.Arrow
            : MapEditHandleCursor(hit.Handle);
    }

    private static Cursor MapEditHandleCursor(AnnotationEditHandle handle)
    {
        return handle switch
        {
            AnnotationEditHandle.TopLeft or AnnotationEditHandle.BottomRight => Cursors.SizeNWSE,
            AnnotationEditHandle.TopRight or AnnotationEditHandle.BottomLeft => Cursors.SizeNESW,
            AnnotationEditHandle.Top or AnnotationEditHandle.Bottom => Cursors.SizeNS,
            AnnotationEditHandle.Left or AnnotationEditHandle.Right => Cursors.SizeWE,
            AnnotationEditHandle.Body => Cursors.SizeAll,
            AnnotationEditHandle.LoupeSource => Cursors.Hand,
            AnnotationEditHandle.LineStart or AnnotationEditHandle.LineEnd or AnnotationEditHandle.PolylineVertex => Cursors.Cross,
            _ => Cursors.Cross
        };
    }

    private Point ReadAnnotationLogicalPosition(MouseEventArgs e)
    {
        return LocalMousePositionResolverForTesting is not null
            ? LocalMousePositionResolverForTesting(e)
            : e.GetPosition(AnnotationEditHost);
    }

    private PixelPoint ToImagePixel(Point logicalPos)
    {
        (double contentW, double contentH) = GetAnnotationContentLogicalSize();
        return PinAnnotationMath.LogicalToImagePixel(logicalPos.X, logicalPos.Y, contentW, contentH, _baseImage.Width, _baseImage.Height);
    }

    private bool TryCaptureAnnotationMouse()
    {
        return CaptureMouseOverrideForTesting is not null
            ? CaptureMouseOverrideForTesting()
            : CaptureMouse();
    }

    private void ReleaseAnnotationMouseCaptureSilently()
    {
        if (!_isCapturedForAnnotation)
        {
            return;
        }

        _isCapturedForAnnotation = false;
        if (ReleaseMouseCaptureOverrideForTesting is null && !IsMouseCaptured)
        {
            return;
        }

        _suppressLostMouseCapture = true;
        try
        {
            if (ReleaseMouseCaptureOverrideForTesting is not null)
            {
                ReleaseMouseCaptureOverrideForTesting();
            }
            else
            {
                ReleaseMouseCapture();
            }
        }
        finally
        {
            _suppressLostMouseCapture = false;
        }
    }
}
