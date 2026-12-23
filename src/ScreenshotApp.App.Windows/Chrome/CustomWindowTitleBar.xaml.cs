using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ScreenshotApp.App.Windows.Chrome;

public partial class CustomWindowTitleBar : UserControl
{
    private static readonly Geometry MaximizeGeometry = CreateFrozenGeometry("M 0.8,0.8 H 9.2 V 9.2 H 0.8 Z");
    private static readonly Geometry RestoreGeometry = CreateFrozenGeometry("M 0.8,2.8 H 7.2 V 9.2 H 0.8 Z M 2.8,2.8 V 0.8 H 9.2 V 7.2 H 7.2");

    public static readonly DependencyProperty TitleTextProperty = DependencyProperty.Register(
        nameof(TitleText),
        typeof(string),
        typeof(CustomWindowTitleBar),
        new PropertyMetadata(string.Empty, OnTitleTextChanged));

    public static readonly DependencyProperty SubtitleBadgeTextProperty = DependencyProperty.Register(
        nameof(SubtitleBadgeText),
        typeof(string),
        typeof(CustomWindowTitleBar),
        new PropertyMetadata(string.Empty, OnSubtitleBadgeTextChanged));

    public static readonly DependencyProperty ShowMinimizeButtonProperty = DependencyProperty.Register(
        nameof(ShowMinimizeButton),
        typeof(bool),
        typeof(CustomWindowTitleBar),
        new PropertyMetadata(true, OnCaptionButtonVisibilityChanged));

    public static readonly DependencyProperty ShowMaximizeButtonProperty = DependencyProperty.Register(
        nameof(ShowMaximizeButton),
        typeof(bool),
        typeof(CustomWindowTitleBar),
        new PropertyMetadata(true, OnCaptionButtonVisibilityChanged));

    private Window? _ownerWindow;

    public CustomWindowTitleBar()
    {
        InitializeComponent();
        BrandLogoImage.Source = DarkWindowChromeHelper.BrandLogoImage;
        SyncButtonVisibility();
    }

    public string TitleText
    {
        get => (string)GetValue(TitleTextProperty);
        set => SetValue(TitleTextProperty, value);
    }

    public string SubtitleBadgeText
    {
        get => (string)GetValue(SubtitleBadgeTextProperty);
        set => SetValue(SubtitleBadgeTextProperty, value);
    }

    public bool ShowMinimizeButton
    {
        get => (bool)GetValue(ShowMinimizeButtonProperty);
        set => SetValue(ShowMinimizeButtonProperty, value);
    }

    public bool ShowMaximizeButton
    {
        get => (bool)GetValue(ShowMaximizeButtonProperty);
        set => SetValue(ShowMaximizeButtonProperty, value);
    }

    private static void OnTitleTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CustomWindowTitleBar bar)
        {
            bar.TitleTextBlock.Text = e.NewValue as string ?? string.Empty;
        }
    }

    private static void OnSubtitleBadgeTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CustomWindowTitleBar bar)
        {
            string text = (e.NewValue as string)?.Trim() ?? string.Empty;
            bar.SubtitleBadgeTextBlock.Text = text;
            bar.SubtitleBadgeBorder.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private static void OnCaptionButtonVisibilityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CustomWindowTitleBar bar)
        {
            bar.SyncButtonVisibility();
        }
    }

    private void SyncButtonVisibility()
    {
        MinimizeButton.Visibility = ShowMinimizeButton ? Visibility.Visible : Visibility.Collapsed;
        MaximizeRestoreButton.Visibility = ShowMaximizeButton ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTitleBarLoaded(object sender, RoutedEventArgs e)
    {
        DetachOwnerWindow();
        _ownerWindow = Window.GetWindow(this);
        if (_ownerWindow is not null)
        {
            _ownerWindow.StateChanged += OnOwnerWindowStateChanged;
            UpdateMaximizeGlyph(_ownerWindow.WindowState);
        }
    }

    private void OnTitleBarUnloaded(object sender, RoutedEventArgs e)
    {
        DetachOwnerWindow();
    }

    private void DetachOwnerWindow()
    {
        if (_ownerWindow is not null)
        {
            _ownerWindow.StateChanged -= OnOwnerWindowStateChanged;
            _ownerWindow = null;
        }
    }

    private void OnOwnerWindowStateChanged(object? sender, EventArgs e)
    {
        if (_ownerWindow is not null)
        {
            UpdateMaximizeGlyph(_ownerWindow.WindowState);
        }
    }

    private void UpdateMaximizeGlyph(WindowState state)
    {
        bool maximized = state == WindowState.Maximized;
        MaximizeGlyphPath.Data = maximized ? RestoreGeometry : MaximizeGeometry;
        MaximizeRestoreButton.ToolTip = maximized ? "向下还原" : "最大化";
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        Window? owner = _ownerWindow ?? Window.GetWindow(this);
        if (owner is not null)
        {
            owner.WindowState = WindowState.Minimized;
        }
    }

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        Window? owner = _ownerWindow ?? Window.GetWindow(this);
        if (owner is not null)
        {
            owner.WindowState = owner.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Window? owner = _ownerWindow ?? Window.GetWindow(this);
        owner?.Close();
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        Geometry geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}
