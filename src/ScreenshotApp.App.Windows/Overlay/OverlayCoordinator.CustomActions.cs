using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.History;
using ScreenshotApp.Core.Selection;
using ScreenshotApp.Platform.Windows.Windows;

namespace ScreenshotApp.App.Windows.Overlay;

/// <summary>
/// 覆盖层协调器的来源前景窗口标题采集与自定义本地 CLI 动作触发扩展（partial class）。
/// </summary>
public sealed partial class OverlayCoordinator
{
    private string _capturedSourceWindowTitle = string.Empty;
    private string _capturedSourceProcessName = string.Empty;
    private string _pendingScrollingSourceWindowTitle = string.Empty;
    private string _pendingScrollingSourceProcessName = string.Empty;

    /// <summary>
    /// 当前已启用且支持 Single/Both 作用域的自定义动作提供者；为空或返回空集合时工具条入口完全隐藏。
    /// </summary>
    public Func<IReadOnlyList<CustomActionConfig>>? SingleCustomActionsProvider { get; set; }

    internal Func<nint, string?>? WindowTitleResolverForTesting { get; set; }

    internal Func<nint, string?>? WindowProcessNameResolverForTesting { get; set; }

    internal string CapturedSourceWindowTitle => _capturedSourceWindowTitle;

    internal string CapturedSourceProcessName => _capturedSourceProcessName;

    internal (string WindowTitle, string ProcessName) ConsumePendingScrollingSourceContext()
    {
        (string WindowTitle, string ProcessName) snapshot = (
            _pendingScrollingSourceWindowTitle,
            _pendingScrollingSourceProcessName);
        _pendingScrollingSourceWindowTitle = string.Empty;
        _pendingScrollingSourceProcessName = string.Empty;
        return snapshot;
    }

    internal IReadOnlyList<CustomActionConfig> GetAvailableSingleCustomActions()
    {
        IReadOnlyList<CustomActionConfig>? actions = SingleCustomActionsProvider?.Invoke();
        if (actions is null || actions.Count == 0)
        {
            return [];
        }

        List<CustomActionConfig>? matched = null;
        for (int i = 0; i < actions.Count; i++)
        {
            CustomActionConfig? action = actions[i];
            if (action is not null && action.Enabled && action.SupportsSingle)
            {
                matched ??= [];
                matched.Add(action);
            }
        }

        return matched is null ? [] : matched;
    }

    internal void HandleRunCustomAction(CustomActionConfig action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (_activeSession is null ||
            _activeSession.Phase != SelectionPhase.Selected ||
            _activeSession.Selection.IsEmpty)
        {
            return;
        }

        // 触发自定义动作后立即烘焙标注、退出遮罩（释放全部 DIB 保证 LiveDIBs=0）并归还前景焦点。
        EndSessionInternal(
            confirmedSelection: _activeSession.Selection,
            outcome: SelectionOutcomeKind.RunCustomAction,
            pickedColor: null,
            notifyCancelled: false,
            restorePreviousForeground: true,
            customAction: action);
    }

    private void CaptureSourceWindowTitleOnce(nint foregroundHwnd)
    {
        string? rawTitle;
        if (WindowTitleResolverForTesting is not null)
        {
            rawTitle = WindowTitleResolverForTesting(foregroundHwnd);
        }
        else
        {
            rawTitle = Win32WindowHelper.TryGetWindowTitle(foregroundHwnd, out string title)
                ? title
                : string.Empty;
        }

        string? rawProcessName = WindowProcessNameResolverForTesting is not null
            ? WindowProcessNameResolverForTesting(foregroundHwnd)
            : Win32WindowHelper.TryGetWindowProcessName(foregroundHwnd);

        _capturedSourceWindowTitle = HistoryPrivacyFilter.SanitizeWindowTitle(rawTitle);
        _capturedSourceProcessName = HistoryPreferences.NormalizeProcessFileName(rawProcessName);
    }
}
