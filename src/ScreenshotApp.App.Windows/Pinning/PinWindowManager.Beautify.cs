using ScreenshotApp.App.Windows.Beautify;
using ScreenshotApp.App.Windows.History;
using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.App.Windows.Pinning;

/// <summary>
/// 贴图管理器的一键美化出片预览窗按需懒创建、追踪与随 CloseAll/Dispose 同步销毁（partial class）。
/// 始终以 PinWindow.GetCompositeImageForOutput 最新合成图作为输入，原贴图无损保留且绝不泄露未脱敏原文。
/// </summary>
public sealed partial class PinWindowManager
{
    private readonly List<BeautifyPreviewWindow> _activeBeautifyWindows = [];

    public int ActiveBeautifyCount => _activeBeautifyWindows.Count;

    internal IReadOnlyList<BeautifyPreviewWindow> ActiveBeautifyWindows => _activeBeautifyWindows;

    public BeautifyPreviewWindow OpenBeautifyWindow(PinWindow sourcePin)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(sourcePin);

        if (sourcePin.IsClosed)
        {
            throw new InvalidOperationException("Cannot open beautify preview for a closed pin window.");
        }

        CapturedImage composite = sourcePin.GetCompositeImageForOutput(commitPendingIfEditing: true);
        return OpenBeautifyWindowForImage(
            composite,
            sourcePin.SourceWindowTitle,
            sourcePin.SourceProcessName,
            sourcePin.HistoryBinding,
            sourceRedactionCount: sourcePin.CountCurrentRedactions());
    }

    /// <summary>
    /// 直接从已解码图像（如选区直达美化、连拍智能拼图美化或历史画廊复现）懒创建美化出片预览窗并纳入统一生命周期管理，不额外创建中间贴图。
    /// </summary>
    public BeautifyPreviewWindow OpenBeautifyWindowForImage(
        CapturedImage sourceImage,
        string? sourceWindowTitle = null,
        string? sourceProcessName = null,
        HistoryPinBinding? sourceHistoryBinding = null,
        int sourceRedactionCount = 0,
        bool allowPushToQueue = true,
        Action? onDelivered = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(sourceImage);

        BeautifyPreviewWindow window = new(
            sourceImage,
            _windowCallbacks,
            sourceWindowTitle,
            sourceProcessName,
            sourceHistoryBinding,
            sourceRedactionCount,
            allowPushToQueue,
            onDelivered);
        window.Closed += OnBeautifyWindowClosed;
        _activeBeautifyWindows.Add(window);
        window.Show();
        _ = window.Activate();
        _ = window.Focus();
        return window;
    }

    private void HandleBeautifyPinRequested(PinWindow source)
    {
        if (Volatile.Read(ref _disposed) != 0 || source.IsClosed || !_activeWindows.Contains(source))
        {
            return;
        }

        _ = OpenBeautifyWindow(source);
    }

    private void CloseAllBeautifyWindows()
    {
        BeautifyPreviewWindow[] snapshot = _activeBeautifyWindows.ToArray();
        _activeBeautifyWindows.Clear();

        for (int i = 0; i < snapshot.Length; i++)
        {
            BeautifyPreviewWindow window = snapshot[i];
            window.Closed -= OnBeautifyWindowClosed;
            try
            {
                window.Close();
            }
            catch
            {
                // 忽略已关闭美化窗异常，继续清理其余窗口。
            }
        }
    }

    private void OnBeautifyWindowClosed(object? sender, EventArgs e)
    {
        if (sender is BeautifyPreviewWindow window)
        {
            window.Closed -= OnBeautifyWindowClosed;
            _ = _activeBeautifyWindows.Remove(window);
        }
    }
}
