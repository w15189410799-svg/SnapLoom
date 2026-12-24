using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Geometry;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Pinning;
using ScreenshotApp.Platform.Abstractions.Models;
using ScreenshotApp.Platform.Abstractions.Primitives;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图窗非破坏性活贴图模型与原地矢量编辑生命周期管理（partial class）：
/// - 始终保留无损原始底图 _baseImage 与本地 (0, 0) 矢量栈 _committedAnnotations；
/// - 非编辑态零常驻编辑控件与工具条实例，进入编辑按需懒创建、退出立即彻底销毁；
/// - 导出/复制/保存/入队/OCR 统一通过 GetCompositeImageForOutput 获取最新合成图，严禁带入 Alt 透视态。
/// </summary>
public sealed partial class PinWindow
{
    internal static readonly Color EditModeBorderColor = Color.FromRgb(0x10, 0xB9, 0x81);
    private static readonly SolidColorBrush EditModeBorderBrush = CreateFrozenBrush(EditModeBorderColor);
    private static readonly SolidColorBrush InlineTextBgBrush = CreateFrozenBrush(Color.FromArgb(0x55, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush InlineTextBorderBrush = CreateFrozenBrush(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush InlineTextSelectionBrush = CreateFrozenBrush(Color.FromArgb(0x66, 0x38, 0xBD, 0xF8));

    private AnnotationSessionState? _editSession;
    private PinAnnotationCanvasElement? _annotationCanvas;
    private PinAnnotationToolbarWindow? _annotationToolbar;
    private Canvas? _inlineTextLayer;
    private Border? _inlineTextBorder;
    private TextBox? _inlineTextBox;
    private bool _isAnnotationEditMode;
    private bool _isAnnotationLayoutPending;
    private bool _isInlineTextActive;
    private long _boundTextDraftGeneration = -1;
    private bool _isSyncingInlineText;

    public bool IsAnnotationEditMode => _isAnnotationEditMode;

    public IReadOnlyList<AnnotationItem> CommittedAnnotations =>
        _isAnnotationEditMode && _editSession is not null
            ? _editSession.CommittedItems
            : _committedAnnotations;

    internal AnnotationSessionState? EditSession => _editSession;

    internal PinAnnotationToolbarWindow? AnnotationToolbarWindow => _annotationToolbar;

    internal PinAnnotationCanvasElement? AnnotationCanvasControl => _annotationCanvas;

    internal TextBox? InlineTextBoxControl => _inlineTextBox;

    internal Border? InlineTextBorderControl => _inlineTextBorder;

    internal MenuItem AnnotateMenuItemControl => AnnotateMenuItem;

    public CapturedImage GetCompositeImageForOutput(bool commitPendingIfEditing = true)
    {
        if (_isAnnotationEditMode && _editSession is not null)
        {
            IReadOnlyList<AnnotationItem> items = commitPendingIfEditing
                ? CommitPendingEditsDuringActiveSession()
                : _editSession.CommittedItems;
            return BuildRenderedImage(_baseImage, items);
        }

        return _renderedImage;
    }

    public bool EnterAnnotationEditMode()
    {
        if (_isClosed || _isBatchHidden)
        {
            return false;
        }

        if (_isAnnotationEditMode)
        {
            SyncAnnotationToolbarPlacement();
            return true;
        }

        CloseMarkerEditor(commit: true);
        ExitRulerMode();
        DismissComparePrompt();

        if (IsDocked)
        {
            _callbacks?.RequestUndock?.Invoke(this, null);
            if (IsDocked)
            {
                return false;
            }
        }

        if (_isThumbnailCollapsed)
        {
            ExpandFromThumbnail();
        }

        if (_isClickThrough)
        {
            SetClickThrough(false, showBadge: false);
        }

        _callbacks?.EditModeEntering?.Invoke(this);
        CancelPendingLeftDrag();
        CancelInFlightOcrForImageChange();

        AnnotationSessionState session = new();
        if (_callbacks?.GetAnnotationPreferences?.Invoke() is { } savedPrefs)
        {
            AnnotationPreferences normalizedPrefs = savedPrefs.Normalize();
            session.ApplyToolStyles(
                normalizedPrefs.GetEffectiveToolStyles().ToToolStyleSet(),
                fallbackColor: normalizedPrefs.GetColor(),
                fallbackSizePreset: normalizedPrefs.SizePreset);
            session.ApplyTextStylePreferences(
                normalizedPrefs.GetEffectiveTextFontSize(),
                normalizedPrefs.GetEffectiveTextFontFamily());
        }

        session.LoadInitialItems(_committedAnnotations);
        _editSession = session;
        ResetPinAnnotationInteractionState();

        WriteableBitmap baseBitmap = CreateBitmap(_baseImage, _dpiScaleX * 96.0, _dpiScaleY * 96.0);
        PinImage.Source = baseBitmap;

        (double contentW, double contentH) = GetAnnotationContentLogicalSize();
        PinAnnotationCanvasElement canvas = new()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        canvas.BindState(_baseImage, baseBitmap, session, contentW, contentH, _dpiScaleX, ImageScalingMode);
        _annotationCanvas = canvas;

        CreateLazyInlineTextEditor();

        AnnotationEditHost.Children.Clear();
        AnnotationEditHost.Children.Add(canvas);
        if (_inlineTextLayer is not null)
        {
            AnnotationEditHost.Children.Add(_inlineTextLayer);
        }

        AnnotationEditHost.Visibility = Visibility.Visible;
        AnnotationEditHost.SizeChanged += OnAnnotationEditHostSizeChanged;
        _isAnnotationLayoutPending = AnnotationEditHost.ActualWidth <= 0 || AnnotationEditHost.ActualHeight <= 0;
        _isAnnotationEditMode = true;

        if (IsVisible)
        {
            Activate();
            _ = Focus();
        }

        PinAnnotationToolbarWindow toolbar = new(this);
        if (IsVisible)
        {
            toolbar.Owner = this;
        }

        _annotationToolbar = toolbar;

        UpdateHoverControlsVisibility(isPointerInside: false);
        UpdateBorderVisual();
        UpdateMarkerBadgeVisual();
        RefreshAnnotationEditUi(repositionToolbar: true);

        return true;
    }

    public void ExitAnnotationEditMode(bool commitPending = true)
    {
        if (!_isAnnotationEditMode)
        {
            DestroyAnnotationToolbarQuietly();
            return;
        }

        CancelSmartRedaction(hideBadge: _isSmartRedacting);
        ReleaseAnnotationMouseCaptureSilently();
        HandleToolbarCommitTextFontSizePreview();

        if (_editSession is not null)
        {
            _committedAnnotations = commitPending
                ? _editSession.CommitPendingAndGetSnapshot()
                : (_editSession.CommittedItems.Count == 0 ? [] : _editSession.CommittedItems.ToArray());
        }

        _isAnnotationEditMode = false;
        _isAnnotationLayoutPending = false;
        AnnotationEditHost.SizeChanged -= OnAnnotationEditHostSizeChanged;
        DestroyAnnotationToolbarQuietly();
        DestroyLazyInlineTextEditor();

        _annotationCanvas?.ClearState();
        _annotationCanvas = null;
        AnnotationEditHost.Children.Clear();
        AnnotationEditHost.Visibility = Visibility.Collapsed;

        _editSession = null;
        ResetPinAnnotationInteractionState();

        _renderedImage = BuildRenderedImage(_baseImage, _committedAnnotations);
        if (!_isClosed)
        {
            RefreshPinImageBitmap();
            Cursor = IsDocked ? Cursors.Hand : Cursors.SizeAll;
            UpdateBorderVisual();
            UpdateMarkerBadgeVisual();
            UpdateHoverControlsVisibility(IsMouseOver);
        }
    }

    public void ToggleAnnotationEditMode()
    {
        if (_isAnnotationEditMode)
        {
            ExitAnnotationEditMode(commitPending: true);
        }
        else
        {
            _ = EnterAnnotationEditMode();
        }
    }

    private IReadOnlyList<AnnotationItem> GetAnnotationsForSnapshot()
    {
        if (_isAnnotationEditMode && _editSession is not null)
        {
            return CommitPendingEditsDuringActiveSession();
        }

        return _committedAnnotations;
    }

    private IReadOnlyList<AnnotationItem> CommitPendingEditsDuringActiveSession()
    {
        if (_editSession is null)
        {
            return [];
        }

        IReadOnlyList<AnnotationItem> snapshot = _editSession.CommitPendingAndGetSnapshot();
        RefreshAnnotationEditUi(repositionToolbar: false);
        return snapshot;
    }

    private void ApplyRestoredAnnotations(IReadOnlyList<AnnotationItem> annotations)
    {
        _committedAnnotations = NormalizeInitialAnnotations(annotations);
        _renderedImage = BuildRenderedImage(_baseImage, _committedAnnotations);
        RefreshPinImageBitmap();
    }

    private bool BakeAnnotationsIntoBaseImageIfPresent()
    {
        if (_committedAnnotations.Count == 0)
        {
            return false;
        }

        _baseImage = _renderedImage;
        _committedAnnotations = [];
        return true;
    }

    private void SyncAnnotationMenuState()
    {
        AnnotateMenuItem.Header = _isAnnotationEditMode ? "完成标注" : "标注 / 脱敏";
    }

    private void CleanupAnnotationEditOnClose()
    {
        CancelSmartRedaction(hideBadge: false);
        if (_isAnnotationEditMode)
        {
            ExitAnnotationEditMode(commitPending: true);
        }
        else
        {
            DestroyAnnotationToolbarQuietly();
        }
    }

    private void DestroyAnnotationToolbarQuietly()
    {
        PinAnnotationToolbarWindow? toolbar = _annotationToolbar;
        _annotationToolbar = null;
        if (toolbar is null)
        {
            return;
        }

        try
        {
            toolbar.CloseForDisposal();
        }
        catch
        {
            // 忽略已销毁工具条窗关闭异常。
        }
    }

    private void OnAnnotateMenuItemClick(object sender, RoutedEventArgs e)
    {
        ToggleAnnotationEditMode();
    }
}
