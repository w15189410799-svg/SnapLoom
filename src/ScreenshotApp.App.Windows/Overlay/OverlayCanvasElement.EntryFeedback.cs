using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Abstractions.Models;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 进入截屏态视觉反馈辅助绘制（从 OverlayCanvasElement.cs 按职责拆分）：
/// - 未命中独立窗口时呈现均匀轻暗幕（不画全屏蓝框）；
/// - 活跃显示器左下角呈现极简轻量快捷键提示浮层，光标靠近时自动避让至左上角，拖框/锁定选区后自动隐藏。
/// </summary>
public sealed partial class OverlayCanvasElement
{
    public const byte EntryIdleDimAlpha = 68;
    public const byte ActiveSelectionDimAlpha = 115;
    internal const string EntryShortcutHintText = "拖拽框选 · 单击窗口/全屏 · C 取色 · 右键 / Esc 退出";

    private static readonly SolidColorBrush EntryIdleDimMaskBrush = CreateFrozenBrush(Color.FromArgb(EntryIdleDimAlpha, 0, 0, 0));
    private static readonly SolidColorBrush EntryHintBackgroundBrush = CreateFrozenBrush(Color.FromArgb(204, 18, 22, 28));
    private static readonly SolidColorBrush EntryHintBorderBrush = CreateFrozenBrush(Color.FromArgb(115, 255, 255, 255));
    private static readonly SolidColorBrush EntryHintAccentDotBrush = CreateFrozenBrush(Color.FromRgb(56, 189, 248));

    private bool _showEntryShortcutHint;

    internal bool ShowEntryShortcutHint => _showEntryShortcutHint;

    internal bool IsEntryIdleDimActive =>
        _session is { Phase: SelectionPhase.HoverDetect } session &&
        session.ActiveHighlightRect.IsEmpty;

    internal bool IsMagnifierVisibleForCurrentState =>
        _monitor is not null &&
        _session is not null &&
        _frame is not null &&
        _annotations is not { IsAnnotationModeActive: true } &&
        _session.HasCursorPosition &&
        _session.Phase != SelectionPhase.MovingSelection &&
        ContainsPoint(_monitor.PhysicalBounds, _session.CursorX, _session.CursorY);

    internal bool IsEntryShortcutHintVisibleForCurrentState =>
        _monitor is not null &&
        _session is { Phase: SelectionPhase.HoverDetect } &&
        _showEntryShortcutHint &&
        _annotations is not { IsAnnotationModeActive: true };

    internal Rect LastMagnifierLogicalBounds { get; private set; } = Rect.Empty;

    internal Rect LastEntryHintLogicalBounds { get; private set; } = Rect.Empty;

    internal void SetEntryShortcutHintVisible(bool showEntryShortcutHint)
    {
        _showEntryShortcutHint = showEntryShortcutHint;
    }

    internal static Rect ComputeEntryShortcutHintRect(
        double canvasWidth,
        double canvasHeight,
        double pillWidth,
        double pillHeight,
        Rect magnifierBounds)
    {
        const double edgeMargin = 16.0;
        double x = Math.Min(edgeMargin, Math.Max(0.0, canvasWidth - pillWidth));
        double bottomY = Math.Max(edgeMargin, canvasHeight - pillHeight - edgeMargin);
        Rect bottomLeft = new(x, bottomY, pillWidth, pillHeight);

        if (magnifierBounds.IsEmpty)
        {
            return bottomLeft;
        }

        // 若放大镜恰好落在左下角附近并与提示浮层重叠，自动避让至左上角，绝不遮挡取色/像素放大镜。
        Rect paddedMagnifier = Rect.Inflate(magnifierBounds, 10.0, 10.0);
        if (!bottomLeft.IntersectsWith(paddedMagnifier))
        {
            return bottomLeft;
        }

        double topY = Math.Min(edgeMargin, Math.Max(0.0, canvasHeight - pillHeight));
        return new Rect(x, topY, pillWidth, pillHeight);
    }

    private void DrawEntryShortcutHint(
        DrawingContext dc,
        double canvasWidth,
        double canvasHeight,
        double scaleX,
        Rect magnifierBounds)
    {
        FormattedText hintText = new(
            EntryShortcutHintText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            11.5,
            TextPrimaryBrush,
            scaleX);

        const double padLeft = 10.0;
        const double padRight = 11.0;
        const double padY = 6.0;
        const double dotDiameter = 6.0;
        const double dotGap = 7.0;

        double pillWidth = padLeft + dotDiameter + dotGap + hintText.Width + padRight;
        double pillHeight = hintText.Height + (padY * 2.0);

        Rect pillRect = ComputeEntryShortcutHintRect(
            canvasWidth,
            canvasHeight,
            pillWidth,
            pillHeight,
            magnifierBounds);
        LastEntryHintLogicalBounds = pillRect;

        Pen borderPen = new(EntryHintBorderBrush, 1.0 / scaleX);
        borderPen.Freeze();

        dc.DrawRoundedRectangle(EntryHintBackgroundBrush, borderPen, pillRect, 6.0, 6.0);

        double dotCenterX = pillRect.X + padLeft + (dotDiameter * 0.5);
        double dotCenterY = pillRect.Y + (pillRect.Height * 0.5);
        dc.DrawEllipse(EntryHintAccentDotBrush, null, new Point(dotCenterX, dotCenterY), dotDiameter * 0.5, dotDiameter * 0.5);

        double textX = pillRect.X + padLeft + dotDiameter + dotGap;
        double textY = pillRect.Y + ((pillRect.Height - hintText.Height) * 0.5);
        dc.DrawText(hintText, new Point(textX, textY));
    }
}
