using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenshotApp.Core.Collage;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Delivery;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class CaptureSettingsView : UserControl
{
    private readonly SettingsWindowBridge _bridge;
    private ToolbarCustomizationSection? _toolbarCustomizationSection;
    private ExportSettingsSection? _exportSection;
    private RecordingSettingsSection? _recordingSection;
    private bool _isBinding;

    public CaptureSettingsView(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();

        _toolbarCustomizationSection = new ToolbarCustomizationSection(_bridge);
        ToolbarCustomizationSectionHost.Content = _toolbarCustomizationSection;

        _exportSection = new ExportSettingsSection(_bridge);
        ExportSectionHost.Content = _exportSection;

        _recordingSection = new RecordingSettingsSection(_bridge);
        RecordingSectionHost.Content = _recordingSection;
    }

    internal ToolbarCustomizationSection? ToolbarCustomizationSection => _toolbarCustomizationSection;

    internal ExportSettingsSection? ExportSection => _exportSection;

    internal RecordingSettingsSection? RecordingSection => _recordingSection;

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        QueuePreferences queue = snapshot.QueuePreferences;
        ScrollingPreferences scrolling = snapshot.ScrollingPreferences;
        int queueCount = Math.Max(0, snapshot.CurrentQueueCount);

        _isBinding = true;
        try
        {
            SmartSubRegionSnapToggle.IsChecked = snapshot.EnableSmartSubRegionSnap;

            LayoutVerticalRadio.IsChecked = queue.CollageLayout == CollageLayout.Vertical;
            LayoutHorizontalRadio.IsChecked = queue.CollageLayout == CollageLayout.Horizontal;
            LayoutGridRadio.IsChecked = queue.CollageLayout == CollageLayout.GridTwoColumn;

            StepBadgesToggle.IsChecked = queue.ShowCollageStepBadges;
            ApplyBeautifyToCollageToggle.IsChecked = queue.ApplyBeautifyToCollage;

            PathNewLineRadio.IsChecked = queue.PathFormatMode == AiPathFormatMode.NewLineList;
            PathAtMentionRadio.IsChecked = queue.PathFormatMode == AiPathFormatMode.AtMention;

            AutoClearQueueToggle.IsChecked = queue.ClearQueueAfterDelivery;

            CurrentQueueCountText.Text = $"当前队列：{queueCount} 张";
            ShowQueueDockButton.IsEnabled = queueCount > 0;
            ClearQueueButton.IsEnabled = queueCount > 0;

            ScrollSlowRadio.IsChecked = scrolling.SpeedPreset == AutoScrollSpeedPreset.Slow;
            ScrollNormalRadio.IsChecked = scrolling.SpeedPreset == AutoScrollSpeedPreset.Normal;
            ScrollFastRadio.IsChecked = scrolling.SpeedPreset == AutoScrollSpeedPreset.Fast;
            UpdateScrollSpeedDescription(scrolling.SpeedPreset);
        }
        finally
        {
            _isBinding = false;
        }

        _toolbarCustomizationSection?.ApplySnapshot(snapshot);
        _exportSection?.ApplySnapshot(snapshot);
        _recordingSection?.ApplySnapshot(snapshot);
    }

    public void CancelHotkeyRecording() => _recordingSection?.CancelAudioHotkeyRecording();

    internal bool HandleWindowPreviewKeyDown(KeyEventArgs e) =>
        _recordingSection is not null && _recordingSection.HandleWindowPreviewKeyDown(e);

    internal bool HandleWindowPreviewKeyUp(KeyEventArgs e) =>
        _recordingSection is not null && _recordingSection.HandleWindowPreviewKeyUp(e);

    internal bool ProcessInterceptedGlobalHotkey(HotkeyBinding binding) =>
        _recordingSection is not null && _recordingSection.ProcessInterceptedGlobalHotkey(binding);

    public void Cleanup()
    {
        _toolbarCustomizationSection?.Cleanup();
        ToolbarCustomizationSectionHost.Content = null;
        _toolbarCustomizationSection = null;

        _exportSection?.Cleanup();
        ExportSectionHost.Content = null;
        _exportSection = null;

        _recordingSection?.Cleanup();
        RecordingSectionHost.Content = null;
        _recordingSection = null;
    }

    private void OnSmartSubRegionSnapChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        _bridge.UpdateSmartSubRegionSnap?.Invoke(SmartSubRegionSnapToggle.IsChecked == true);
    }

    private void OnQueuePreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        CollageLayout layout = LayoutHorizontalRadio.IsChecked == true
            ? CollageLayout.Horizontal
            : LayoutGridRadio.IsChecked == true
                ? CollageLayout.GridTwoColumn
                : CollageLayout.Vertical;

        AiPathFormatMode pathMode = PathAtMentionRadio.IsChecked == true
            ? AiPathFormatMode.AtMention
            : AiPathFormatMode.NewLineList;

        QueuePreferences next = new()
        {
            CollageLayout = layout,
            ShowCollageStepBadges = StepBadgesToggle.IsChecked == true,
            PathFormatMode = pathMode,
            ClearQueueAfterDelivery = AutoClearQueueToggle.IsChecked == true,
            ApplyBeautifyToCollage = ApplyBeautifyToCollageToggle.IsChecked == true
        };

        _bridge.UpdateQueuePreferences(next.Normalize());
    }

    private void OnScrollSpeedChanged(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        AutoScrollSpeedPreset preset = ScrollSlowRadio.IsChecked == true
            ? AutoScrollSpeedPreset.Slow
            : ScrollFastRadio.IsChecked == true
                ? AutoScrollSpeedPreset.Fast
                : AutoScrollSpeedPreset.Normal;

        UpdateScrollSpeedDescription(preset);
        _bridge.UpdateScrollingPreferences(new ScrollingPreferences { SpeedPreset = preset }.Normalize());
    }

    private void UpdateScrollSpeedDescription(AutoScrollSpeedPreset preset)
    {
        (ScrollSpeedSceneTitleText.Text, ScrollSpeedSceneDescText.Text) = preset switch
        {
            AutoScrollSpeedPreset.Slow => (
                "慢速 · 适用场景",
                "适合平滑滚动浏览器、图片懒加载页面与动画较多的富媒体长页，留足重绘等待防残影。"),
            AutoScrollSpeedPreset.Fast => (
                "快速 · 适用场景",
                "适合代码编辑器、终端输出与无平滑动画的纯文本长文档，增大步进缩短总耗时。"),
            _ => (
                "标准 (推荐) · 适用场景",
                "均衡速度与拼接稳定度，适合常规网页、微信/飞书聊天记录与日常文档。")
        };
    }

    private void OnShowQueueDockClick(object sender, RoutedEventArgs e) => _bridge.ShowQueueDock();

    private void OnClearQueueClick(object sender, RoutedEventArgs e) => _bridge.ClearQueue();
}
