using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层协调器的零弹窗智能脱敏原地微调微交互扩展（partial class）：
/// - 悬停命中仲裁（仅 ActiveTool == None 且非选区 8 边缩放手柄，或 Select 工具且未命中上层矢量标注）；
/// - 左键短单击（位移 &lt; 4px）原位撤除单块并入 Ctrl+Z 撤销栈，拖拽超阈值平滑转选区平移，严防双击误复制未打码图像；
/// - 按住 Alt 临时透视底层原文（仅影响 WPF 预览层，失焦/松手/退出立即复位，导出烘焙 100% 防泄密）。
/// </summary>
public sealed partial class OverlayCoordinator
{
    private static readonly TimeSpan AutoRedactionDoubleClickGuardWindow = TimeSpan.FromMilliseconds(750);
    private const int AutoRedactionDoubleClickGuardPaddingPixels = 16;
    private const int AutoRedactionDoubleClickPointRadiusPixels = 24;

    private int _hoveredAutoRedactedIndex = -1;
    private int _pendingRemoveAutoRedactedIndex = -1;
    private PixelPoint _pendingRemoveStartPoint;
    private bool _pendingRemoveStartedInNoneMode;
    private bool _isAutoRedactionPeekActive;
    private bool _isPointerSuppressedByOverlayChrome;
    private bool _suppressFollowUpDoubleClick;
    private PixelRect _lastRemovedAutoRedactionBounds = PixelRect.Empty;
    private PixelPoint _lastRemovedAutoRedactionClickPoint;
    private long _lastRemovedAutoRedactionTimestamp;

    internal int HoveredAutoRedactedIndex => _hoveredAutoRedactedIndex;

    internal bool IsHoveringRemovableAutoRedaction => _hoveredAutoRedactedIndex >= 0;

    internal bool IsAutoRedactionPeekActive => _isAutoRedactionPeekActive;

    internal bool HasPendingAutoRedactionRemoval => _pendingRemoveAutoRedactedIndex >= 0;

    internal void SetAutoRedactionPeekActive(bool active)
    {
        bool next = active && CanShowAutoRedactionPeek();
        if (_isAutoRedactionPeekActive == next)
        {
            return;
        }

        _isAutoRedactionPeekActive = next;
        RefreshAllOverlays();
    }

    internal void HandlePointerEnteredOverlayChrome()
    {
        bool hadHover = _hoveredAutoRedactedIndex >= 0;
        _isPointerSuppressedByOverlayChrome = true;
        _hoveredAutoRedactedIndex = -1;

        if (hadHover && _activeSession is not null)
        {
            RefreshAllOverlays();
        }
    }

    internal void HandleOverlayWindowDeactivated()
    {
        bool changed = _isAutoRedactionPeekActive || _pendingRemoveAutoRedactedIndex >= 0;
        _isAutoRedactionPeekActive = false;
        ClearPendingAutoRedactionRemoval();

        if (changed && _activeSession is not null)
        {
            RefreshAllOverlays();
        }
    }

    private bool CanShowAutoRedactionPeek()
    {
        return _activeSession is { Phase: SelectionPhase.Selected } session &&
               !session.Selection.IsEmpty &&
               !_activeAnnotations.IsEditingText &&
               _activeAnnotations.HasAnyAutoRedactedMosaic;
    }

    private void ResetAutoRedactionUxState()
    {
        _hoveredAutoRedactedIndex = -1;
        ClearPendingAutoRedactionRemoval();
        _isAutoRedactionPeekActive = false;
        _isPointerSuppressedByOverlayChrome = false;
        ClearAutoRedactionDoubleClickGuard();
    }

    private void ClearPendingAutoRedactionRemoval()
    {
        _pendingRemoveAutoRedactedIndex = -1;
        _pendingRemoveStartedInNoneMode = false;
    }

    private void ClearAutoRedactionDoubleClickGuard()
    {
        _suppressFollowUpDoubleClick = false;
        _lastRemovedAutoRedactionBounds = PixelRect.Empty;
        _lastRemovedAutoRedactionTimestamp = 0;
    }

    private bool TryHitAutoRedactedMosaicForInteraction(int physicalX, int physicalY, out int hitIndex)
    {
        hitIndex = -1;
        if (_activeSession is not { Phase: SelectionPhase.Selected } session ||
            session.Selection.IsEmpty ||
            _activeAnnotations.IsEditingText ||
            _activeAnnotations.IsDrawing ||
            _activeAnnotations.IsDraggingActiveHandle ||
            _activeAnnotations.IsClickPlacingLine ||
            !ContainsPoint(session.Selection, physicalX, physicalY))
        {
            return false;
        }

        if (_activeAnnotations.ActiveTool == AnnotationTool.None)
        {
            SelectionHandle handle = session.HitTestHandle(physicalX, physicalY);
            if (handle != SelectionHandle.Move)
            {
                return false;
            }
        }
        else if (_activeAnnotations.ActiveTool == AnnotationTool.Select)
        {
            double dpiScale = ResolveDpiScaleAt(physicalX, physicalY);
            if (_activeAnnotations.HitTestForSelectTool(physicalX, physicalY, session.Selection, dpiScale).IsHit)
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        int candidate = _activeAnnotations.HitTestAutoRedactedMosaicIndex(physicalX, physicalY);
        if (candidate < 0)
        {
            return false;
        }

        hitIndex = candidate;
        return true;
    }

    private void SyncAutoRedactionStateBeforeRefresh()
    {
        if (_isAutoRedactionPeekActive && !CanShowAutoRedactionPeek())
        {
            _isAutoRedactionPeekActive = false;
        }

        if (_activeSession is null || _isPointerSuppressedByOverlayChrome || !_activeSession.HasCursorPosition)
        {
            _hoveredAutoRedactedIndex = -1;
            return;
        }

        if (_pendingRemoveAutoRedactedIndex >= 0)
        {
            if (_pendingRemoveAutoRedactedIndex < _activeAnnotations.CommittedItems.Count &&
                _activeAnnotations.CommittedItems[_pendingRemoveAutoRedactedIndex] is MosaicRectAnnotation { IsAutoRedacted: true })
            {
                _hoveredAutoRedactedIndex = _pendingRemoveAutoRedactedIndex;
                return;
            }

            ClearPendingAutoRedactionRemoval();
        }

        _hoveredAutoRedactedIndex = TryHitAutoRedactedMosaicForInteraction(
            _activeSession.CursorX,
            _activeSession.CursorY,
            out int hitIndex)
            ? hitIndex
            : -1;
    }

    private bool TryBeginPendingAutoRedactionRemoval(int physicalX, int physicalY, bool startedInNoneMode)
    {
        if (_activeSession is null || !TryHitAutoRedactedMosaicForInteraction(physicalX, physicalY, out int hitIndex))
        {
            return false;
        }

        _pendingRemoveAutoRedactedIndex = hitIndex;
        _pendingRemoveStartPoint = new PixelPoint(physicalX, physicalY);
        _pendingRemoveStartedInNoneMode = startedInNoneMode;
        _isPointerSuppressedByOverlayChrome = false;
        _activeSession.OnPointerMove(physicalX, physicalY);
        _hoveredAutoRedactedIndex = hitIndex;
        RefreshAllOverlays();
        return true;
    }

    private bool TryHandlePendingAutoRedactionRemovalOnPointerMove(int physicalX, int physicalY)
    {
        if (_pendingRemoveAutoRedactedIndex < 0 || _activeSession is null)
        {
            return false;
        }

        PixelPoint current = new(physicalX, physicalY);
        if (!AnnotationEditMath.ExceedsClickDragThreshold(_pendingRemoveStartPoint, current))
        {
            _activeSession.OnPointerMove(physicalX, physicalY);
            RefreshAllOverlays();
            return true;
        }

        PixelPoint startPoint = _pendingRemoveStartPoint;
        bool startedInNoneMode = _pendingRemoveStartedInNoneMode;
        ClearPendingAutoRedactionRemoval();

        if (startedInNoneMode &&
            _activeAnnotations.ActiveTool == AnnotationTool.None &&
            _activeSession.Phase == SelectionPhase.Selected)
        {
            PixelRect previousSelection = _activeSession.Selection;
            SelectionPhase previousPhase = _activeSession.Phase;
            _activeSession.OnLeftButtonDown(startPoint.X, startPoint.Y);
            _activeSession.OnPointerMove(physicalX, physicalY);
            CancelOcrIfSelectionChanged(previousSelection, previousPhase);
            RefreshAllOverlays();
            return true;
        }

        _activeSession.OnPointerMove(physicalX, physicalY);
        RefreshAllOverlays();
        return true;
    }

    private bool TryHandlePendingAutoRedactionRemovalOnLeftButtonUp(int physicalX, int physicalY)
    {
        if (_pendingRemoveAutoRedactedIndex < 0 || _activeSession is null)
        {
            return false;
        }

        int targetIndex = _pendingRemoveAutoRedactedIndex;
        PixelPoint startPoint = _pendingRemoveStartPoint;
        bool startedInNoneMode = _pendingRemoveStartedInNoneMode;
        ClearPendingAutoRedactionRemoval();

        PixelPoint releasePoint = new(physicalX, physicalY);
        if (AnnotationEditMath.ExceedsClickDragThreshold(startPoint, releasePoint))
        {
            if (startedInNoneMode &&
                _activeAnnotations.ActiveTool == AnnotationTool.None &&
                _activeSession.Phase == SelectionPhase.Selected)
            {
                PixelRect previousSelection = _activeSession.Selection;
                SelectionPhase previousPhase = _activeSession.Phase;
                _activeSession.OnLeftButtonDown(startPoint.X, startPoint.Y);
                _activeSession.OnPointerMove(physicalX, physicalY);
                _activeSession.OnLeftButtonUp(physicalX, physicalY);
                CancelOcrIfSelectionChanged(previousSelection, previousPhase);
            }
            else
            {
                _activeSession.OnPointerMove(physicalX, physicalY);
            }

            RefreshAllOverlays();
            return true;
        }

        _activeSession.OnPointerMove(physicalX, physicalY);
        PixelRect removedBounds = targetIndex >= 0 &&
                                  targetIndex < _activeAnnotations.CommittedItems.Count &&
                                  _activeAnnotations.CommittedItems[targetIndex] is MosaicRectAnnotation { IsAutoRedacted: true } target
            ? target.Bounds
            : PixelRect.Empty;

        if (_activeAnnotations.TryRemoveAutoRedactedMosaicAt(targetIndex))
        {
            if (_isOcrBusy)
            {
                CancelActiveOcrOperation(clearFeedback: false);
            }

            _suppressFollowUpDoubleClick = true;
            _lastRemovedAutoRedactionBounds = removedBounds;
            _lastRemovedAutoRedactionClickPoint = releasePoint;
            _lastRemovedAutoRedactionTimestamp = _timeProvider.GetTimestamp();

            RefreshAllOverlays();
            ShowTransientFeedbackOnToolbarOwner(
                SensitiveRedactionSummaryFormatter.SingleRedactionRemovedMessage,
                OverlayTransientFeedbackKind.Info,
                autoHide: true);
            return true;
        }

        RefreshAllOverlays();
        return true;
    }

    private bool ShouldSuppressLeftDoubleClickConfirm(int physicalX, int physicalY)
    {
        if (TryHitAutoRedactedMosaicForInteraction(physicalX, physicalY, out _))
        {
            return true;
        }

        if (!_suppressFollowUpDoubleClick)
        {
            return false;
        }

        TimeSpan elapsed = _timeProvider.GetElapsedTime(_lastRemovedAutoRedactionTimestamp);
        bool withinWindow = elapsed >= TimeSpan.Zero && elapsed <= AutoRedactionDoubleClickGuardWindow;
        bool nearRemovedBlock = IsPointNearRemovedAutoRedaction(physicalX, physicalY);
        ClearAutoRedactionDoubleClickGuard();
        return withinWindow && nearRemovedBlock;
    }

    private bool IsPointNearRemovedAutoRedaction(int physicalX, int physicalY)
    {
        if (!_lastRemovedAutoRedactionBounds.IsEmpty)
        {
            long left = (long)_lastRemovedAutoRedactionBounds.Left - AutoRedactionDoubleClickGuardPaddingPixels;
            long top = (long)_lastRemovedAutoRedactionBounds.Top - AutoRedactionDoubleClickGuardPaddingPixels;
            long right = (long)_lastRemovedAutoRedactionBounds.Right + AutoRedactionDoubleClickGuardPaddingPixels;
            long bottom = (long)_lastRemovedAutoRedactionBounds.Bottom + AutoRedactionDoubleClickGuardPaddingPixels;
            if (physicalX >= left && physicalX < right && physicalY >= top && physicalY < bottom)
            {
                return true;
            }
        }

        long dx = (long)physicalX - _lastRemovedAutoRedactionClickPoint.X;
        long dy = (long)physicalY - _lastRemovedAutoRedactionClickPoint.Y;
        const long radiusSq = (long)AutoRedactionDoubleClickPointRadiusPixels * AutoRedactionDoubleClickPointRadiusPixels;
        return ((dx * dx) + (dy * dy)) <= radiusSq;
    }
}
