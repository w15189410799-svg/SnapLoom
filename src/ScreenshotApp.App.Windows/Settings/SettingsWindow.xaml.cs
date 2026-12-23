using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotApp.App.Windows.Chrome;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Lifecycle;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings;

public partial class SettingsWindow : Window
{
    internal const double FullHeightSidebarCaptionHeight = 40.0;

    private static readonly Geometry MaximizeGeometry = CreateFrozenGeometry("M 0.8,0.8 H 9.2 V 9.2 H 0.8 Z");
    private static readonly Geometry RestoreGeometry = CreateFrozenGeometry("M 0.8,2.8 H 7.2 V 9.2 H 0.8 Z M 2.8,2.8 V 0.8 H 9.2 V 7.2 H 7.2");

    private readonly SettingsWindowBridge _bridge;
    private SettingsNavigationSection _activeSection;
    private AppSettingsSnapshot _currentSnapshot;
    private bool _isSynchronizingNav;
    private bool _isClosed;

    private GeneralSettingsView? _generalView;
    private CaptureSettingsView? _captureView;
    private PinboardSettingsView? _pinboardView;
    private PrivacySettingsView? _privacyView;
    private OcrSettingsView? _ocrView;
    private PipelineSettingsView? _pipelineView;
    private AboutSettingsView? _aboutView;

    public SettingsWindow(
        SettingsWindowBridge bridge,
        SettingsNavigationSection initialSection = SettingsNavigationSection.General)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;

        InitializeComponent();
        DarkWindowChromeHelper.Apply(this, WindowChromeRoot, FullHeightSidebarCaptionHeight);
        SidebarBrandLogoImage.Source = DarkWindowChromeHelper.BrandLogoImage;
        UpdateMaximizeGlyph(WindowState);

        _currentSnapshot = _bridge.GetSnapshot();
        UpdateHeaderVersion(_currentSnapshot);

        _bridge.StateChanged += OnBridgeStateChanged;
        _bridge.RecordedGlobalHotkeyIntercepted += OnBridgeRecordedGlobalHotkeyIntercepted;
        NavigateTo(initialSection);
    }

    public SettingsNavigationSection ActiveSection => _activeSection;

    internal GeneralSettingsView? CurrentGeneralView => _generalView;

    internal CaptureSettingsView? CurrentCaptureView => _captureView;

    internal PinboardSettingsView? CurrentPinboardView => _pinboardView;

    internal PrivacySettingsView? CurrentPrivacyView => _privacyView;

    internal OcrSettingsView? CurrentOcrView => _ocrView;

    internal PipelineSettingsView? CurrentPipelineView => _pipelineView;

    internal AboutSettingsView? CurrentAboutView => _aboutView;

    public void NavigateTo(SettingsNavigationSection section)
    {
        if (_isClosed)
        {
            return;
        }

        _generalView?.CancelHotkeyRecording();
        _privacyView?.CancelHotkeyRecording();
        _activeSection = section;

        _isSynchronizingNav = true;
        try
        {
            NavGeneralButton.IsChecked = section == SettingsNavigationSection.General;
            NavCaptureButton.IsChecked = section == SettingsNavigationSection.Capture;
            NavPinboardButton.IsChecked = section == SettingsNavigationSection.Pinboard;
            NavPrivacyButton.IsChecked = section == SettingsNavigationSection.Privacy;
            NavOcrButton.IsChecked = section == SettingsNavigationSection.Ocr;
            NavPipelineButton.IsChecked = section == SettingsNavigationSection.Pipeline;
            NavAboutButton.IsChecked = section == SettingsNavigationSection.About;
        }
        finally
        {
            _isSynchronizingNav = false;
        }

        switch (section)
        {
            case SettingsNavigationSection.Capture:
                PageTitleText.Text = "采拍与导出";
                PageSubtitleText.Text = "管理多图连拍拼图、滚动长截图速度、多格式导出与快速保存，以及区域录屏 MP4/GIF。";
                _captureView ??= new CaptureSettingsView(_bridge);
                _captureView.ApplySnapshot(_currentSnapshot);
                PageContentHost.Content = _captureView;
                break;

            case SettingsNavigationSection.Pinboard:
                PageTitleText.Text = "活贴图工作台";
                PageSubtitleText.Text = "查看桌面贴图状态、批量贴边控制与工作台本地快照管理。";
                _pinboardView ??= new PinboardSettingsView(_bridge);
                _pinboardView.ApplySnapshot(_currentSnapshot);
                PageContentHost.Content = _pinboardView;
                break;

            case SettingsNavigationSection.Privacy:
                PageTitleText.Text = "隐私与历史";
                PageSubtitleText.Text = "配置本机离线智能脱敏规则、轻量截屏历史库、敏感排除进程与可选历史热键。";
                _privacyView ??= new PrivacySettingsView(_bridge);
                _privacyView.ApplySnapshot(_currentSnapshot);
                PageContentHost.Content = _privacyView;
                break;

            case SettingsNavigationSection.Ocr:
                PageTitleText.Text = "离线 OCR 引擎";
                PageSubtitleText.Text = "切换双轨离线 OCR 模式、管理官方及社区多语模型包与本地导入目录。";
                _ocrView ??= new OcrSettingsView(_bridge);
                _ocrView.ApplySnapshot(_currentSnapshot);
                PageContentHost.Content = _ocrView;
                break;

            case SettingsNavigationSection.Pipeline:
                PageTitleText.Text = "管道与 MCP";
                PageSubtitleText.Text = "配置自定义本地 CLI 后处理管道与轻量本地 MCP 桥接，默认零入口噪音与零后台增量。";
                _pipelineView ??= new PipelineSettingsView(_bridge);
                _pipelineView.ApplySnapshot(_currentSnapshot);
                PageContentHost.Content = _pipelineView;
                break;

            case SettingsNavigationSection.About:
                PageTitleText.Text = "关于与开源";
                PageSubtitleText.Text = "查看 SnapLoom 版本信息、隐私轻量承诺、开源许可与第三方致谢。";
                _aboutView ??= new AboutSettingsView(_bridge);
                _aboutView.ApplySnapshot(_currentSnapshot);
                PageContentHost.Content = _aboutView;
                break;

            default:
                PageTitleText.Text = "常规与热键";
                PageSubtitleText.Text = "配置全局截屏热键、开机自启权限与低内存覆盖层回收策略。";
                _generalView ??= new GeneralSettingsView(_bridge);
                _generalView.ApplySnapshot(_currentSnapshot);
                PageContentHost.Content = _generalView;
                break;
        }

        PageScrollViewer.ScrollToTop();
    }

    public void RefreshFromBridge()
    {
        if (_isClosed)
        {
            return;
        }

        _currentSnapshot = _bridge.GetSnapshot();
        UpdateHeaderVersion(_currentSnapshot);

        _generalView?.ApplySnapshot(_currentSnapshot);
        _captureView?.ApplySnapshot(_currentSnapshot);
        _pinboardView?.ApplySnapshot(_currentSnapshot);
        _privacyView?.ApplySnapshot(_currentSnapshot);
        _ocrView?.ApplySnapshot(_currentSnapshot);
        _pipelineView?.ApplySnapshot(_currentSnapshot);
        _aboutView?.ApplySnapshot(_currentSnapshot);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        UpdateMaximizeGlyph(WindowState);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        _generalView?.CancelHotkeyRecording();
        _privacyView?.CancelHotkeyRecording();
        base.OnDeactivated(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _generalView?.CancelHotkeyRecording();
        _captureView?.Cleanup();
        _privacyView?.Cleanup();
        _pipelineView?.Cleanup();
        _bridge.SetCaptureHotkeyRecordingMode?.Invoke(false);
        _bridge.StateChanged -= OnBridgeStateChanged;
        _bridge.RecordedGlobalHotkeyIntercepted -= OnBridgeRecordedGlobalHotkeyIntercepted;

        PageContentHost.Content = null;
        _generalView = null;
        _captureView = null;
        _pinboardView = null;
        _privacyView = null;
        _ocrView = null;
        _pipelineView = null;
        _aboutView = null;

        base.OnClosed(e);
    }

    private void OnNavigationChecked(object sender, RoutedEventArgs e)
    {
        if (_isSynchronizingNav || _isClosed)
        {
            return;
        }

        if (ReferenceEquals(sender, NavGeneralButton))
        {
            NavigateTo(SettingsNavigationSection.General);
        }
        else if (ReferenceEquals(sender, NavCaptureButton))
        {
            NavigateTo(SettingsNavigationSection.Capture);
        }
        else if (ReferenceEquals(sender, NavPinboardButton))
        {
            NavigateTo(SettingsNavigationSection.Pinboard);
        }
        else if (ReferenceEquals(sender, NavPrivacyButton))
        {
            NavigateTo(SettingsNavigationSection.Privacy);
        }
        else if (ReferenceEquals(sender, NavOcrButton))
        {
            NavigateTo(SettingsNavigationSection.Ocr);
        }
        else if (ReferenceEquals(sender, NavPipelineButton))
        {
            NavigateTo(SettingsNavigationSection.Pipeline);
        }
        else if (ReferenceEquals(sender, NavAboutButton))
        {
            NavigateTo(SettingsNavigationSection.About);
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_generalView is not null && _generalView.HandleWindowPreviewKeyDown(e))
        {
            return;
        }

        if (_privacyView is not null && _privacyView.HandleWindowPreviewKeyDown(e))
        {
            return;
        }

        if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        e.Handled = true;
        Close();
    }

    private void OnWindowPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_generalView is not null && _generalView.HandleWindowPreviewKeyUp(e))
        {
            return;
        }

        _ = _privacyView?.HandleWindowPreviewKeyUp(e);
    }

    private void OnBridgeStateChanged()
    {
        if (_isClosed)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            RefreshFromBridge();
            return;
        }

        _ = Dispatcher.BeginInvoke(RefreshFromBridge);
    }

    private void OnBridgeRecordedGlobalHotkeyIntercepted(HotkeyBinding binding)
    {
        if (_isClosed)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            if (_generalView?.ProcessInterceptedGlobalHotkey(binding) != true)
            {
                _ = _privacyView?.ProcessInterceptedGlobalHotkey(binding);
            }

            return;
        }

        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed && _generalView?.ProcessInterceptedGlobalHotkey(binding) != true)
            {
                _ = _privacyView?.ProcessInterceptedGlobalHotkey(binding);
            }
        });
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void UpdateMaximizeGlyph(WindowState state)
    {
        bool maximized = state == WindowState.Maximized;
        MaximizeGlyphPath.Data = maximized ? RestoreGeometry : MaximizeGeometry;
        MaximizeRestoreButton.ToolTip = maximized ? "向下还原" : "最大化";
    }

    private void UpdateHeaderVersion(AppSettingsSnapshot snapshot)
    {
        string brand = string.IsNullOrWhiteSpace(snapshot.BrandName) ? "SnapLoom" : snapshot.BrandName.Trim();
        SidebarBrandText.Text = brand;
        Title = $"{brand} 设置";

        string version = string.IsNullOrWhiteSpace(snapshot.AppVersion) ? "2.1.0" : snapshot.AppVersion.Trim();
        VersionBadgeText.Text = version.StartsWith('v') || version.StartsWith('V') ? version : $"v{version}";
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        Geometry geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}
