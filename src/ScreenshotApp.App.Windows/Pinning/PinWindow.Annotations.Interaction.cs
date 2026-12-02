using System.Windows;
using System.Windows.Input;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图原地编辑态的鼠标路由、画笔/图形/折线/选择拖拽、自动脱敏单击撤除与光标同步（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    private const double PinAutoRedactionClickThresholdDip = 4.0;

    private bool _isCapturedForAnnotation;
    private PixelPoint? _pinAnnotationCursorImagePoint;
    private int _pinHoveredAutoRedactedIndex = -1;
    private int _pinPendingRemoveAutoRedactedIndex = -1;
    private Point _pinPendingRemoveStartLogical;
    private bool _pinPendingRemoveStartedInNoneMode;
    private bool _isPinAutoRedactionPeekActive;

    internal bool IsPinAutoRedactionPeekActive => _isPinAutoRedactionPeekActive;

    internal int PinHoveredAutoRedactedIndex => _pinHoveredAutoRedactedIndex;

    private PixelRect ImageLocalBounds => new(0, 0, _baseImage.Width, _baseImage.Height);

    private double SelectHitDpiScale => PinAnnotationMath.ComputeSelectHitDpiScale(_dpiScaleX, _currentScale);

    private bool IsShiftModifierActive => (CurrentModifiers & ModifierKeys.Shift) != 0;

    private bool TryHandleAnnotationLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return false;
        }

        if (_inlineTextBorder is { Visibility: Visibility.Visible } &&
            IsDescendantOf(e.OriginalSource as DependencyObject, _inlineTextBorder))
        {
            return false;
        }

        Activate();
        if (!_editSession.IsEditingText)
        {
            _ = Focus();
        }

        Point localPos = ReadAnnotationLogicalPosition(e);
        PixelPoint imgPt = ToImagePixel(localPos);
        _pinAnnotationCursorImagePoint = imgPt;

        if (_editSession.ActiveTool == AnnotationTool.None)
        {
            if (TryHitPinAutoRedactedMosaic(imgPt, out int hitIdx))
            {
                _pinPendingRemoveAutoRedactedIndex = hitIdx;
                _pinPendingRemoveStartLogical = localPos;
                _pinPendingRemoveStartedInNoneMode = true;
                _isCapturedForAnnotation = TryCaptureAnnotationMouse();
                RefreshAnnotationEditUi(repositionToolbar: false);
                e.Handled = true;
                return true;
            }

            return false;
        }

        if (e.ClickCount >= 2 && TryHandleAnnotationDoubleClick(imgPt))
        {
            e.Handled = true;
            return true;
        }

        if (_editSession.ActiveTool == AnnotationTool.Select)
        {
            HandleSelectToolLeftDown(imgPt, localPos);
            e.Handled = true;
            return true;
        }

        HandleDrawingToolLeftDown(imgPt);
        e.Handled = true;
        return true;
    }

    private bool TryHandleAnnotationMouseMove(MouseEventArgs e)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return false;
        }

        Point localPos = ReadAnnotationLogicalPosition(e);
        PixelPoint imgPt = ToImagePixel(localPos);
        _pinAnnotationCursorImagePoint = imgPt;

        if (_pinPendingRemoveAutoRedactedIndex >= 0)
        {
            double dx = localPos.X - _pinPendingRemoveStartLogical.X;
            double dy = localPos.Y - _pinPendingRemoveStartLogical.Y;
            if (((dx * dx) + (dy * dy)) >= (PinAutoRedactionClickThresholdDip * PinAutoRedactionClickThresholdDip))
            {
                bool shouldDragWindow = _pinPendingRemoveStartedInNoneMode && _editSession.ActiveTool == AnnotationTool.None;
                ClearPendingPinAutoRedactionRemoval();
                ReleaseAnnotationMouseCaptureSilently();

                if (shouldDragWindow)
                {
                    ExecuteWindowDragMove();
                }
                else
                {
                    RefreshAnnotationEditUi(repositionToolbar: false);
                }

                return true;
            }

            RefreshAnnotationEditUi(repositionToolbar: false);
            return true;
        }

        if (_editSession.IsDraggingActiveHandle)
        {
            _ = _editSession.UpdateActiveHandleEdit(imgPt.X, imgPt.Y, ImageLocalBounds, IsShiftModifierActive);
            RefreshAnnotationEditUi(repositionToolbar: false);
            return true;
        }

        if (_editSession.IsDrawing)
        {
            _ = _editSession.UpdateStroke(imgPt.X, imgPt.Y, ImageLocalBounds, IsShiftModifierActive);
            RefreshAnnotationEditUi(repositionToolbar: false);
            return true;
        }

        if (_editSession.ActiveTool != AnnotationTool.None || !_leftDragPending)
        {
            RefreshAnnotationEditUi(repositionToolbar: false);
            return _editSession.ActiveTool != AnnotationTool.None;
        }

        return false;
    }

    private bool TryHandleAnnotationLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return false;
        }

        Point localPos = ReadAnnotationLogicalPosition(e);
        PixelPoint imgPt = ToImagePixel(localPos);
        _pinAnnotationCursorImagePoint = imgPt;

        if (_pinPendingRemoveAutoRedactedIndex >= 0)
        {
            int targetIndex = _pinPendingRemoveAutoRedactedIndex;
            ClearPendingPinAutoRedactionRemoval();
            ReleaseAnnotationMouseCaptureSilently();

            double dx = localPos.X - _pinPendingRemoveStartLogical.X;
            double dy = localPos.Y - _pinPendingRemoveStartLogical.Y;
            if (((dx * dx) + (dy * dy)) < (PinAutoRedactionClickThresholdDip * PinAutoRedactionClickThresholdDip) &&
                _editSession.TryRemoveAutoRedactedMosaicAt(targetIndex))
            {
                ShowStatusBadge(SensitiveRedactionSummaryFormatter.SingleRedactionRemovedMessage, TimeSpan.FromMilliseconds(1800));
            }

            RefreshAnnotationEditUi(repositionToolbar: true);
            e.Handled = true;
            return true;
        }

        if (_editSession.IsDraggingActiveHandle)
        {
            ReleaseAnnotationMouseCaptureSilently();
            _editSession.EndActiveHandleEdit();
            RefreshAnnotationEditUi(repositionToolbar: true);
            e.Handled = true;
            return true;
        }

        if (_editSession.IsDrawing)
        {
            ReleaseAnnotationMouseCaptureSilently();
            if (!_editSession.IsClickPlacingLine)
            {
                _ = _editSession.CompleteOrEnterClickPlacement(imgPt.X, imgPt.Y, ImageLocalBounds, IsShiftModifierActive);
            }

            RefreshAnnotationEditUi(repositionToolbar: true);
            e.Handled = true;
            return true;
        }

        if (_isCapturedForAnnotation)
        {
            ReleaseAnnotationMouseCaptureSilently();
            e.Handled = true;
            return true;
        }

        return false;
    }

    private void HandleAnnotationLostMouseCapture()
    {
        if (!_isAnnotationEditMode)
        {
            _isCapturedForAnnotation = false;
            return;
        }

        _isCapturedForAnnotation = false;
        ClearPendingPinAutoRedactionRemoval();

        if (_editSession is null)
        {
            return;
        }

        if (_editSession.IsDraggingActiveHandle)
        {
            _editSession.EndActiveHandleEdit();
        }
        else if (_editSession.IsDrawing && !_editSession.IsClickPlacingLine)
        {
            _ = _editSession.CommitStroke();
        }

        RefreshAnnotationEditUi(repositionToolbar: true);
    }

    private bool HandleAnnotationRightClickBeforeContextMenu()
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return false;
        }

        if (_editSession.IsClickPlacingLine)
        {
            _ = _editSession.FinishOrCancelClickPlacingPolyline();
            RefreshAnnotationEditUi(repositionToolbar: true);
            return true;
        }

        return false;
    }
}
