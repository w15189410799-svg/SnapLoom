using System.Windows;
using System.Windows.Controls;
using ScreenshotApp.App.Windows.Chrome;
using ScreenshotApp.Core.Settings;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class AboutSettingsView : UserControl
{
    private const string DefaultRepositoryUrl = "https://github.com/w15189410799-svg/SnapLoom";

    private readonly SettingsWindowBridge _bridge;
    private string _repositoryUrl = DefaultRepositoryUrl;

    public AboutSettingsView(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
        AboutBrandLogoImage.Source = DarkWindowChromeHelper.BrandLogoImage;
    }

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        string brand = string.IsNullOrWhiteSpace(snapshot.BrandName) ? "SnapLoom" : snapshot.BrandName.Trim();
        string version = string.IsNullOrWhiteSpace(snapshot.AppVersion) ? "2.1.0" : snapshot.AppVersion.Trim();
        string versionTag = version.StartsWith('v') || version.StartsWith('V') ? version : $"v{version}";
        string license = string.IsNullOrWhiteSpace(snapshot.LicenseName) ? "GNU GPL-3.0" : snapshot.LicenseName.Trim();

        BrandNameText.Text = brand;
        AboutVersionBadgeText.Text = versionTag;
        LicenseBadgeText.Text = license.Contains("开源", StringComparison.Ordinal)
            ? license
            : $"{license} 开源软件";

        _repositoryUrl = string.IsNullOrWhiteSpace(snapshot.RepositoryUrl)
            ? DefaultRepositoryUrl
            : snapshot.RepositoryUrl.Trim().TrimEnd('/');
        RepositoryUrlText.Text = _repositoryUrl;
    }

    internal bool TryTriggerExternalUrl(string? url)
    {
        if (!App.TryValidateSafeHttpsUrl(url, out Uri? validatedUri) || validatedUri is null)
        {
            return false;
        }

        _bridge.OpenExternalUrl?.Invoke(validatedUri.AbsoluteUri);
        return true;
    }

    private void OnOpenRepositoryClick(object sender, RoutedEventArgs e)
    {
        _ = TryTriggerExternalUrl(_repositoryUrl);
    }

    private void OnOpenIssuesClick(object sender, RoutedEventArgs e)
    {
        _ = TryTriggerExternalUrl($"{_repositoryUrl}/issues");
    }

    private void OnOpenConfigDirectoryClick(object sender, RoutedEventArgs e)
    {
        _bridge.OpenConfigDirectory();
    }
}
