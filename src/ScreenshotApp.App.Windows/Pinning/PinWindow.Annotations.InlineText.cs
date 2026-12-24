using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Text;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图原地编辑态按需懒创建的内联文字编辑器（partial class）：
/// 按真实显示比例同步字号/行高/最大宽度，支持 Enter 提交、Shift+Enter 换行、Esc 取消，退出编辑立即卸载。
/// </summary>
public sealed partial class PinWindow
{
    private void CreateLazyInlineTextEditor()
    {
        TextBox textBox = new()
        {
            AcceptsReturn = true,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinWidth = 36,
            Foreground = CreateFrozenBrush(Color.FromRgb(239, 68, 68)),
            CaretBrush = Brushes.White,
            SelectionBrush = InlineTextSelectionBrush,
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden
        };
        InputMethod.SetIsInputMethodEnabled(textBox, true);
        textBox.TextChanged += OnInlineTextBoxTextChanged;
        textBox.PreviewKeyDown += OnInlineTextBoxPreviewKeyDown;

        Border border = new()
        {
            Visibility = Visibility.Collapsed,
            Background = InlineTextBgBrush,
            BorderBrush = InlineTextBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(2, 0, 2, 0),
            Cursor = Cursors.IBeam,
            Child = textBox
        };
        border.MouseLeftButtonDown += OnInlineTextBorderMouseEvent;
        border.MouseLeftButtonUp += OnInlineTextBorderMouseEvent;
        border.MouseRightButtonUp += OnInlineTextBorderMouseEvent;

        Canvas layer = new() { Background = null };
        layer.Children.Add(border);

        _inlineTextBox = textBox;
        _inlineTextBorder = border;
        _inlineTextLayer = layer;
        _isInlineTextActive = false;
        _boundTextDraftGeneration = -1;
    }

    private void DestroyLazyInlineTextEditor()
    {
        if (_inlineTextBox is not null)
        {
            _inlineTextBox.TextChanged -= OnInlineTextBoxTextChanged;
            _inlineTextBox.PreviewKeyDown -= OnInlineTextBoxPreviewKeyDown;
        }

        if (_inlineTextBorder is not null)
        {
            _inlineTextBorder.MouseLeftButtonDown -= OnInlineTextBorderMouseEvent;
            _inlineTextBorder.MouseLeftButtonUp -= OnInlineTextBorderMouseEvent;
            _inlineTextBorder.MouseRightButtonUp -= OnInlineTextBorderMouseEvent;
        }

        _inlineTextBox = null;
        _inlineTextBorder = null;
        _inlineTextLayer = null;
        _isInlineTextActive = false;
        _boundTextDraftGeneration = -1;
    }

    private void SyncInlineTextEditor()
    {
        if (_inlineTextBox is null || _inlineTextBorder is null || _editSession is null)
        {
            return;
        }

        if (_editSession.ActiveTextDraft is { } draft)
        {
            (double contentW, double contentH) = GetAnnotationContentLogicalSize();
            (double scaleX, double scaleY) = PinAnnotationMath.ComputeDisplayScale(contentW, contentH, _baseImage.Width, _baseImage.Height);
            double localX = draft.Anchor.X * scaleX;
            double localY = draft.Anchor.Y * scaleY;
            double maxLogicalWidth = Math.Max(36.0, contentW - localX - 4.0);

            _inlineTextBox.FontFamily = SystemFontCatalog.ResolveWpfFontFamily(draft.FontFamily);
            _inlineTextBox.FontSize = Math.Max(6.0, Math.Max(10.0, draft.FontSize) * scaleY);
            TextBlock.SetLineHeight(_inlineTextBox, Math.Max(8.0, AnnotationStyleMetrics.GetLineHeight(draft.FontSize) * scaleY));
            _inlineTextBox.Foreground = CreateFrozenBrush(Color.FromArgb(draft.Color.A, draft.Color.R, draft.Color.G, draft.Color.B));
            _inlineTextBox.MaxWidth = maxLogicalWidth;

            Canvas.SetLeft(_inlineTextBorder, Math.Max(0, localX - 2.0));
            Canvas.SetTop(_inlineTextBorder, Math.Max(0, localY - 1.0));

            bool isNewDraft = !_isInlineTextActive || _boundTextDraftGeneration != _editSession.TextDraftGeneration;
            if (isNewDraft)
            {
                _isInlineTextActive = true;
                _boundTextDraftGeneration = _editSession.TextDraftGeneration;
                _isSyncingInlineText = true;
                _inlineTextBox.Text = draft.Text;
                _isSyncingInlineText = false;
                _inlineTextBorder.Visibility = Visibility.Visible;

                if (IsVisible)
                {
                    _ = _inlineTextBox.Focus();
                    _inlineTextBox.CaretIndex = _inlineTextBox.Text.Length;
                }
            }
            else
            {
                _inlineTextBorder.Visibility = Visibility.Visible;
            }

            return;
        }

        if (_isInlineTextActive)
        {
            bool hadFocus = _inlineTextBox.IsKeyboardFocusWithin;
            _isInlineTextActive = false;
            _boundTextDraftGeneration = -1;
            _isSyncingInlineText = true;
            _inlineTextBox.Text = string.Empty;
            _isSyncingInlineText = false;
            _inlineTextBorder.Visibility = Visibility.Collapsed;

            if (hadFocus && IsVisible)
            {
                _ = Focus();
            }
        }
        else
        {
            _inlineTextBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void OnInlineTextBorderMouseEvent(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void OnInlineTextBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingInlineText || _editSession is null || _inlineTextBox is null)
        {
            return;
        }

        _editSession.UpdateTextDraft(_inlineTextBox.Text);
    }

    private void OnInlineTextBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed || _editSession is null)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_annotationToolbar?.TryCloseOpenTextStylePopups() == true)
            {
                return;
            }

            _ = _editSession.CancelTextEdit();
            RefreshAnnotationEditUi(repositionToolbar: true);
            _ = Focus();
            return;
        }

        if (e.Key == Key.Enter && (CurrentModifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _ = _editSession.CommitTextEdit();
            RefreshAnnotationEditUi(repositionToolbar: true);
            _ = Focus();
        }
    }

    private static AnnotationItem[] NormalizeInitialAnnotations(IReadOnlyList<AnnotationItem>? items)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        List<AnnotationItem> valid = new(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is { } item)
            {
                valid.Add(item);
            }
        }

        return valid.Count == 0 ? [] : valid.ToArray();
    }

    private static CapturedImage BuildRenderedImage(CapturedImage baseImage, IReadOnlyList<AnnotationItem> annotations)
    {
        return annotations.Count == 0
            ? baseImage
            : AnnotationRenderer.RenderLocal(baseImage, annotations);
    }
}
