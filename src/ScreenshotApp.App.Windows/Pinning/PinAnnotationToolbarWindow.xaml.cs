using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图原地编辑态按需懒创建的伴生浮动工具条窗：
/// - 严格保持 AllowsTransparency="False"、WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE 与 WM_MOUSEACTIVATE => MA_NOACTIVATE；
/// - 点击任意工具/色板/字号/撤销/重做/智能脱敏/完成按钮均绝不抢占 PinWindow 或内联文字框焦点；
/// - 退出编辑或贴图关闭时立即彻底销毁，非编辑态零常驻实例。
/// </summary>
public sealed partial class PinAnnotationToolbarWindow : Window
{
    private static readonly SolidColorBrush SwatchNormalBorderBrush = CreateFrozenBrush(Color.FromArgb(85, 255, 255, 255));

    private readonly PinWindow _ownerPin;
    private readonly Button[] _colorSwatchButtons;

    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _noActivateStyleApplied;
    private bool _allowClose;
    private bool _isClosing;
    private bool _isClosed;

    internal PinAnnotationToolbarWindow(PinWindow ownerPin)
    {
        ArgumentNullException.ThrowIfNull(ownerPin);
        _ownerPin = ownerPin;

        InitializeComponent();

        _colorSwatchButtons =
        [
            SwatchRedButton,
            SwatchAmberButton,
            SwatchGreenButton,
            SwatchBlueButton,
            SwatchWhiteButton,
            SwatchBlackButton
        ];

        SourceInitialized += OnSourceInitialized;
        SizeChanged += OnToolbarSizeChanged;
    }

    internal nint WindowHandle => _hwnd;

    internal bool IsStyleBarVisible => AnnotationStyleBar.Visibility == Visibility.Visible;

    internal Button DoneButtonControl => DoneButton;

    internal Button SmartRedactButtonControl => SmartRedactButton;

    internal Button UndoButtonControl => UndoButton;

    internal Button RedoButtonControl => RedoButton;

    internal Button SelectToolButtonControl => SelectToolButton;

    internal Button ShapeGroupButtonControl => ShapeGroupButton;

    internal Button StepCounterToolButtonControl => StepCounterToolButton;

    internal Button SpotlightToolButtonControl => SpotlightToolButton;

    internal Button LoupeToolButtonControl => LoupeToolButton;

    internal bool IsStepCounterSubModeHostVisible => StepCounterSubModeHost.Visibility == Visibility.Visible;

    internal bool IsSpotlightSubModeHostVisible => SpotlightSubModeHost.Visibility == Visibility.Visible;

    internal bool IsSpotlightDimHostVisible => SpotlightDimHost.Visibility == Visibility.Visible;

    internal bool IsLoupeZoomHostVisible => LoupeZoomHost.Visibility == Visibility.Visible;

    internal IReadOnlyList<Button> LoupeZoomButtons =>
    [
        LoupeZoom15Button,
        LoupeZoom20Button,
        LoupeZoom30Button
    ];

    internal string StepNumberDisplayText => StepNumberValueText.Text;

    internal Button StepDecrementButtonControl => StepDecrementButton;

    internal Button StepIncrementButtonControl => StepIncrementButton;

    internal Button StepResetButtonControl => StepResetButton;

    internal Button SpotlightRectButtonControl => SpotlightRectButton;

    internal Button SpotlightRoundedRectButtonControl => SpotlightRoundedRectButton;

    internal IReadOnlyList<Button> SpotlightDimButtons =>
    [
        SpotlightDimLightButton,
        SpotlightDimMediumButton,
        SpotlightDimDarkButton
    ];

    internal (int Width, int Height) MeasureDesiredPhysicalSize(double dpiScaleX, double dpiScaleY)
    {
        double safeScaleX = double.IsFinite(dpiScaleX) && dpiScaleX > 0d ? dpiScaleX : 1.0;
        double safeScaleY = double.IsFinite(dpiScaleY) && dpiScaleY > 0d ? dpiScaleY : 1.0;

        ToolbarRootBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double logicalW = ToolbarRootBorder.DesiredSize.Width > 0 ? ToolbarRootBorder.DesiredSize.Width : 376.0;
        double logicalH = ToolbarRootBorder.DesiredSize.Height > 0 ? ToolbarRootBorder.DesiredSize.Height : 38.0;

        int physicalW = Math.Max(32, (int)Math.Ceiling(logicalW * safeScaleX));
        int physicalH = Math.Max(28, (int)Math.Ceiling(logicalH * safeScaleY));
        return (physicalW, physicalH);
    }

    internal void PresentNoActivate(PixelRect physicalBounds)
    {
        EnsureNoActivateHandle();

        if (!IsVisible)
        {
            _ = Win32WindowHelper.PositionWindowHidden(_hwnd, physicalBounds);
            Show();
        }

        _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, physicalBounds.X, physicalBounds.Y, showWindow: true);
    }

    internal bool IsClosingOrClosed => _isClosing || _isClosed;

    internal void BringToFrontNoActivate()
    {
        if (_isClosing || _isClosed || !IsVisible || _hwnd == nint.Zero)
        {
            return;
        }

        if (Win32WindowHelper.TryGetWindowPhysicalRect(_hwnd, out PixelRect currentRect))
        {
            _ = Win32WindowHelper.MoveTopmostWindowNoActivate(_hwnd, currentRect.X, currentRect.Y, showWindow: false);
        }
    }

    internal void CloseForDisposal()
    {
        CloseTextStylePopups();
        _allowClose = true;
        if (_isClosing || _isClosed)
        {
            return;
        }

        if (Owner is not null)
        {
            try
            {
                Owner = null;
            }
            catch (InvalidOperationException)
            {
            }
        }

        if (IsLoaded || _hwnd != nint.Zero)
        {
            Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        CloseTextStylePopups();
        _isClosing = true;
        if (!_allowClose)
        {
            _allowClose = true;
            base.OnClosing(e);
            _ownerPin.ExitAnnotationEditMode(commitPending: true);
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CloseTextStylePopups();
        _isClosed = true;
        _isClosing = false;
        SourceInitialized -= OnSourceInitialized;
        SizeChanged -= OnToolbarSizeChanged;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        _hwnd = nint.Zero;
        base.OnClosed(e);
    }

    private void EnsureNoActivateHandle()
    {
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
        }

        if (!_noActivateStyleApplied && _hwnd != nint.Zero)
        {
            Win32WindowHelper.ApplyNoActivateToolWindowStyle(_hwnd);
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
            _noActivateStyleApplied = true;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        EnsureNoActivateHandle();
    }

    private void OnToolbarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible && _hwnd != nint.Zero && _ownerPin.IsAnnotationEditMode)
        {
            _ownerPin.SyncAnnotationToolbarPlacement();
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (Win32WindowHelper.TryHandleNoActivateMessage(msg, out nint result))
        {
            handled = true;
            return result;
        }

        return nint.Zero;
    }

    private void OnSelectToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Select);

    private void OnShapeGroupButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Shape);

    private void OnLineGroupButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Line);

    private void OnPenToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Pen);

    private void OnHighlighterToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Highlighter);

    private void OnMosaicToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Mosaic);

    private void OnTextToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Text);

    private void OnEraserToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Eraser);

    private void OnStepCounterToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.StepCounter);

    private void OnSpotlightToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Spotlight);

    private void OnLoupeToolButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSelectToolGroup(AnnotationToolGroup.Loupe);

    private void OnLoupeZoom15ButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetLoupeZoomFactor(1.5f);

    private void OnLoupeZoom20ButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetLoupeZoomFactor(2.0f);

    private void OnLoupeZoom30ButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetLoupeZoomFactor(3.0f);

    private void OnStepDecrementButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarStepNumberAdjust(-1);

    private void OnStepIncrementButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarStepNumberAdjust(1);

    private void OnStepResetButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarStepNumberReset();

    private void OnSpotlightRectButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetSpotlightShape(AnnotationSpotlightShape.Rectangle);

    private void OnSpotlightRoundedRectButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetSpotlightShape(AnnotationSpotlightShape.RoundedRectangle);

    private void OnSmartRedactButtonClick(object sender, RoutedEventArgs e) => _ownerPin.StartSmartRedaction();

    private void OnUndoButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarUndo();

    private void OnRedoButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarRedo();

    private void OnDoneButtonClick(object sender, RoutedEventArgs e) => _ownerPin.ExitAnnotationEditMode(commitPending: true);

    private void OnShapeRectButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetShapeKind(AnnotationShapeKind.Rectangle);

    private void OnShapeRoundedRectButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetShapeKind(AnnotationShapeKind.RoundedRectangle);

    private void OnShapeEllipseButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetShapeKind(AnnotationShapeKind.Ellipse);

    private void OnShapeStrokeModeButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetShapeFillMode(AnnotationShapeFillMode.Stroke);

    private void OnShapeFillModeButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetShapeFillMode(AnnotationShapeFillMode.Fill);

    private void OnLineArrowButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetLineKind(AnnotationLineKind.Arrow);

    private void OnLineStraightButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetLineKind(AnnotationLineKind.Line);

    private void OnRegionBrushModeButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetRegionDrawMode(AnnotationRegionDrawMode.Brush);

    private void OnRegionRectModeButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetRegionDrawMode(AnnotationRegionDrawMode.Rectangle);

    private void OnEraserObjectModeButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetEraserMode(AnnotationEraserMode.Object);

    private void OnSizeSmallButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetSizePreset(AnnotationSizePreset.Small);

    private void OnSizeMediumButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetSizePreset(AnnotationSizePreset.Medium);

    private void OnSizeLargeButtonClick(object sender, RoutedEventArgs e) => _ownerPin.HandleToolbarSetSizePreset(AnnotationSizePreset.Large);

    private void OnColorSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tagText } &&
            int.TryParse(tagText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) &&
            index >= 0 &&
            index < AnnotationColor.DefaultPalette.Count)
        {
            _ownerPin.HandleToolbarSetColor(AnnotationColor.DefaultPalette[index]);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
