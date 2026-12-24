using System.Windows;
using System.Windows.Input;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图原地编辑态的键盘快捷键（含 Esc 分级安全逃逸、Alt 原文透视、Shift 锁角正形）、双击重编与鼠标捕获辅助（partial class）。
/// </summary>
public sealed partial class PinWindow
{
    private bool TryHandleAnnotationKeyDown(KeyEventArgs e)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return false;
        }

        if (_editSession.IsEditingText)
        {
            Key editKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (editKey == Key.Escape)
            {
                if (_annotationToolbar?.TryCloseOpenTextStylePopups() == true)
                {
                    e.Handled = true;
                    return true;
                }

                _ = _editSession.CancelTextEdit();
                RefreshAnnotationEditUi(repositionToolbar: true);
                e.Handled = true;
                return true;
            }

            // 文字编辑态交由内联 TextBox 处理全部输入与编辑快捷键，严禁抢占字符或误触贴图热键。
            return true;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = CurrentModifiers;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;

        if (key is Key.LeftAlt or Key.RightAlt)
        {
            SetPinAutoRedactionPeekActive(true);
            e.Handled = true;
            return true;
        }

        if (key is Key.LeftShift or Key.RightShift)
        {
            UpdateShiftConstraintLive(isShiftPressed: true);
            return true;
        }

        switch (key)
        {
            case Key.Escape:
                HandleEditModeEscapeKey();
                e.Handled = true;
                return true;

            case Key.E when !ctrl && !alt && !shift:
                ExitAnnotationEditMode(commitPending: true);
                e.Handled = true;
                return true;

            case Key.Z when ctrl && !alt && !shift:
                HandleToolbarUndo();
                e.Handled = true;
                return true;

            case Key.Y when ctrl && !alt:
            case Key.Z when ctrl && !alt && shift:
                HandleToolbarRedo();
                e.Handled = true;
                return true;

            case Key.Delete when !ctrl && !alt:
                if (_editSession.DeleteActiveAnnotation())
                {
                    RefreshAnnotationEditUi(repositionToolbar: true);
                }

                e.Handled = true;
                return true;

            case Key.Back when !ctrl && !alt:
                if (_editSession.IsClickPlacingLine)
                {
                    if (_editSession.StepBackClickPlacingVertex(ImageLocalBounds, shift))
                    {
                        RefreshAnnotationEditUi(repositionToolbar: true);
                    }
                }
                else if (_editSession.DeleteActiveAnnotation())
                {
                    RefreshAnnotationEditUi(repositionToolbar: true);
                }

                e.Handled = true;
                return true;

            case Key.Enter when !ctrl && !alt:
                if (_editSession.IsClickPlacingLine)
                {
                    _ = _editSession.FinishOrCancelClickPlacingPolyline();
                    RefreshAnnotationEditUi(repositionToolbar: true);
                    e.Handled = true;
                    return true;
                }

                if (_editSession.HasActiveAnnotation && _editSession.CommitActiveAnnotation())
                {
                    RefreshAnnotationEditUi(repositionToolbar: true);
                    e.Handled = true;
                    return true;
                }

                return true;

            case Key.V when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Select);
                e.Handled = true;
                return true;

            case Key.D1 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Shape);
                e.Handled = true;
                return true;

            case Key.D2 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Line);
                e.Handled = true;
                return true;

            case Key.D3 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Pen);
                e.Handled = true;
                return true;

            case Key.D4 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Highlighter);
                e.Handled = true;
                return true;

            case Key.D5 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Mosaic);
                e.Handled = true;
                return true;

            case Key.D6 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Text);
                e.Handled = true;
                return true;

            case Key.D7 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Eraser);
                e.Handled = true;
                return true;

            case Key.D8 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.StepCounter);
                e.Handled = true;
                return true;

            case Key.D9 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Spotlight);
                e.Handled = true;
                return true;

            case Key.D0 when !ctrl && !alt && !shift:
                HandleToolbarSelectToolGroup(AnnotationToolGroup.Loupe);
                e.Handled = true;
                return true;

            case Key.M when !ctrl && !alt && !shift:
                StartSmartRedaction();
                e.Handled = true;
                return true;

            // 编辑模式期间禁用鼠标穿透(T)、旋转(R)、翻转(H)。
            case Key.T when !ctrl && !alt && !shift:
            case Key.R when !ctrl && !alt && !shift:
            case Key.H when !ctrl && !alt && !shift:
                e.Handled = true;
                return true;

            default:
                // 其余通用操作（Ctrl+C / Ctrl+S / Space / O / Ctrl+0）放行由 PinWindow 主键盘处理器执行。
                return false;
        }
    }

    private void OnPinPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!_isAnnotationEditMode || _editSession is null)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftAlt or Key.RightAlt)
        {
            SetPinAutoRedactionPeekActive(false);
            e.Handled = true;
            return;
        }

        if (key is Key.LeftShift or Key.RightShift)
        {
            UpdateShiftConstraintLive(isShiftPressed: false);
        }
    }

    private void HandleEditModeEscapeKey()
    {
        if (_annotationToolbar?.TryCloseOpenTextStylePopups() == true)
        {
            return;
        }

        if (_editSession is null)
        {
            ExitAnnotationEditMode(commitPending: true);
            return;
        }

        if (_editSession.IsEditingText)
        {
            _ = _editSession.CancelTextEdit();
            RefreshAnnotationEditUi(repositionToolbar: true);
            return;
        }

        if (_editSession.IsDraggingActiveHandle)
        {
            ReleaseAnnotationMouseCaptureSilently();
            _editSession.CancelActiveHandleEdit();
            RefreshAnnotationEditUi(repositionToolbar: true);
            return;
        }

        if (_editSession.IsDrawing || _editSession.IsClickPlacingLine)
        {
            ReleaseAnnotationMouseCaptureSilently();
            _editSession.CancelStroke();
            RefreshAnnotationEditUi(repositionToolbar: true);
            return;
        }

        if (_editSession.HasActiveAnnotation)
        {
            _ = _editSession.CommitActiveAnnotation();
            RefreshAnnotationEditUi(repositionToolbar: true);
            return;
        }

        ExitAnnotationEditMode(commitPending: true);
    }

    private void UpdateShiftConstraintLive(bool isShiftPressed)
    {
        if (_editSession is null)
        {
            return;
        }

        bool changed = false;
        if (_editSession.IsDraggingActiveHandle)
        {
            changed = _editSession.UpdateActiveHandleConstraint(ImageLocalBounds, isShiftPressed);
        }
        else if (_editSession.IsDrawing)
        {
            changed = _editSession.UpdateActiveStrokeConstraint(ImageLocalBounds, isShiftPressed);
        }

        if (changed)
        {
            RefreshAnnotationEditUi(repositionToolbar: false);
        }
    }
}
