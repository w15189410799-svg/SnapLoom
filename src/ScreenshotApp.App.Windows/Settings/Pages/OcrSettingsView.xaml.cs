using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Abstractions.Services;

namespace ScreenshotApp.App.Windows.Settings.Pages;

public partial class OcrSettingsView : UserControl
{
    private readonly SettingsWindowBridge _bridge;
    private bool _isBinding;

    public OcrSettingsView(SettingsWindowBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        InitializeComponent();
    }

    public void ApplySnapshot(AppSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        OcrSettingsSnapshot ocr = snapshot.Ocr;

        _isBinding = true;
        try
        {
            ModeAutoRadio.IsChecked = ocr.EngineMode == OcrEngineMode.Auto;
            ModeHighAccuracyRadio.IsChecked = ocr.EngineMode == OcrEngineMode.HighAccuracyOnnx;
            ModeSystemOnlyRadio.IsChecked = ocr.EngineMode == OcrEngineMode.SystemWinRt;

            SummaryStatusText.Text = string.IsNullOrWhiteSpace(ocr.SummaryStatusText)
                ? "状态：系统内置 OCR"
                : ocr.SummaryStatusText;
            ApplySummaryBadgeVisual(ocr);

            WorkerIdleHintText.Text =
                $"独立推理子进程空闲 {ocr.WorkerIdleTimeoutSeconds} 秒自动退出并释放全部 ONNX 内存。";

            ChineseOnlyHintBanner.Visibility = ocr.IsSystemOcrChineseOnly && !HasAnyReadyPack(ocr.Packs)
                ? Visibility.Visible
                : Visibility.Collapsed;

            ActivityProgressCard.Visibility = ocr.IsBusy ? Visibility.Visible : Visibility.Collapsed;
            ActivityLabelText.Text = string.IsNullOrWhiteSpace(ocr.ActivityLabel)
                ? "正在处理离线语言包..."
                : ocr.ActivityLabel;
            ActivityDetailText.Text = ocr.ProgressDetailText;

            if (ocr.ProgressPercent.HasValue)
            {
                ActivityProgressBar.IsIndeterminate = false;
                ActivityProgressBar.Value = Math.Clamp(ocr.ProgressPercent.Value, 0.0, 100.0);
            }
            else
            {
                ActivityProgressBar.IsIndeterminate = ocr.IsBusy;
                ActivityProgressBar.Value = 0.0;
            }

            CancelActivityButton.Visibility = ocr.CanCancelActivity ? Visibility.Visible : Visibility.Collapsed;
            CancelActivityButton.IsEnabled = ocr.IsBusy && ocr.CanCancelActivity;

            ImportPackButton.IsEnabled = !ocr.IsBusy;
            PacksDirectoryPathText.Text = string.IsNullOrWhiteSpace(ocr.PacksDirectoryPath)
                ? string.Empty
                : $"目录：{ocr.PacksDirectoryPath}";

            RebuildPackCards(ocr);
        }
        finally
        {
            _isBinding = false;
        }
    }

    private void ApplySummaryBadgeVisual(OcrSettingsSnapshot ocr)
    {
        bool hasActiveReady = false;
        for (int i = 0; i < ocr.Packs.Count; i++)
        {
            if (ocr.Packs[i].IsActive && ocr.Packs[i].IsReady)
            {
                hasActiveReady = true;
                break;
            }
        }

        if (ocr.IsBusy)
        {
            SetBadgeBrush(SummaryStatusBadge, SummaryStatusText, "SettingsAccentSoftBrush", "#4000A8FF", "SettingsAccentBrush");
        }
        else if (ocr.EngineMode == OcrEngineMode.HighAccuracyOnnx && !hasActiveReady)
        {
            SetBadgeBrush(SummaryStatusBadge, SummaryStatusText, "SettingsWarningBgBrush", "#55F59E0B", "SettingsWarningBrush");
        }
        else if (ocr.EngineMode != OcrEngineMode.SystemWinRt && hasActiveReady)
        {
            SetBadgeBrush(SummaryStatusBadge, SummaryStatusText, "SettingsSuccessBgBrush", "#5522C55E", "SettingsSuccessBrush");
        }
        else
        {
            SetBadgeBrush(SummaryStatusBadge, SummaryStatusText, "SettingsAccentSoftBrush", "#4000A8FF", "SettingsAccentBrush");
        }
    }

    private static bool HasAnyReadyPack(IReadOnlyList<OcrPackSettingsItem> packs)
    {
        for (int i = 0; i < packs.Count; i++)
        {
            if (packs[i].IsReady)
            {
                return true;
            }
        }

        return false;
    }

    private void RebuildPackCards(OcrSettingsSnapshot ocr)
    {
        PacksListPanel.Children.Clear();

        if (ocr.Packs.Count == 0)
        {
            PacksListPanel.Children.Add(new TextBlock
            {
                Text = "暂未发现可用的离线语言包，可点击下方「刷新语言包列表」或「从本地目录导入...」。",
                Style = (Style)FindResource("SettingsHintTextStyle")
            });
            return;
        }

        for (int i = 0; i < ocr.Packs.Count; i++)
        {
            OcrPackSettingsItem pack = ocr.Packs[i];
            Border card = CreatePackCard(pack, ocr.IsBusy, isLast: i == ocr.Packs.Count - 1);
            PacksListPanel.Children.Add(card);
        }
    }

    private Border CreatePackCard(OcrPackSettingsItem pack, bool isBusy, bool isLast)
    {
        Grid layout = new();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel infoPanel = new() { VerticalAlignment = VerticalAlignment.Center };

        WrapPanel titleRow = new() { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = pack.DisplayName,
            Style = (Style)FindResource("SettingsRowLabelStyle"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 8, 0)
        });

        titleRow.Children.Add(CreateTagBadge(
            pack.IsOfficial ? "官方" : "社区插件",
            pack.IsOfficial ? "#2400A8FF" : "#26A855F7",
            pack.IsOfficial ? "#5500A8FF" : "#66A855F7",
            pack.IsOfficial ? "#FF38BDF8" : "#FFD8B4FE"));

        titleRow.Children.Add(CreatePackStatusBadge(pack));
        infoPanel.Children.Add(titleRow);

        string meta = string.IsNullOrWhiteSpace(pack.EstimatedSizeText)
            ? pack.Languages
            : $"{pack.Languages}  ·  {pack.EstimatedSizeText}";
        infoPanel.Children.Add(new TextBlock
        {
            Text = meta,
            Style = (Style)FindResource("SettingsHintTextStyle"),
            Margin = new Thickness(0, 4, 12, 0)
        });

        Grid.SetColumn(infoPanel, 0);
        layout.Children.Add(infoPanel);

        StackPanel actionsPanel = BuildPackActionsPanel(pack, isBusy);
        Grid.SetColumn(actionsPanel, 1);
        layout.Children.Add(actionsPanel);

        return new Border
        {
            Tag = pack.PackId,
            Background = (Brush)FindResource("SettingsSubCardBgBrush"),
            BorderBrush = pack.IsActive
                ? (Brush)FindResource("SettingsAccentBrush")
                : (Brush)FindResource("SettingsCardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 8),
            Child = layout
        };
    }

    private StackPanel BuildPackActionsPanel(OcrPackSettingsItem pack, bool isBusy)
    {
        StackPanel panel = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        string packId = pack.PackId;

        if (!pack.IsReady && !pack.IsMissingFiles)
        {
            panel.Children.Add(CreateActionButton(
                "下载安装",
                "SettingsPrimaryButtonStyle",
                isEnabled: !isBusy,
                tag: $"download:{packId}",
                onClick: () => _bridge.DownloadOrRepairOcrPack?.Invoke(packId)));
        }
        else if (!pack.IsReady && pack.IsMissingFiles)
        {
            if (pack.IsOfficial)
            {
                panel.Children.Add(CreateActionButton(
                    "校验修复",
                    "SettingsPrimaryButtonStyle",
                    isEnabled: !isBusy,
                    tag: $"repair:{packId}",
                    onClick: () => _bridge.DownloadOrRepairOcrPack?.Invoke(packId),
                    rightMargin: 6));
            }

            panel.Children.Add(CreateActionButton(
                "卸载",
                "SettingsDangerButtonStyle",
                isEnabled: !isBusy,
                tag: $"uninstall:{packId}",
                onClick: () => _bridge.UninstallOcrPack?.Invoke(packId)));
        }
        else if (pack.IsReady && !pack.IsActive)
        {
            panel.Children.Add(CreateActionButton(
                "切换启用",
                "SettingsPrimaryButtonStyle",
                isEnabled: !isBusy,
                tag: $"activate:{packId}",
                onClick: () => _bridge.SelectOcrActivePack?.Invoke(packId),
                rightMargin: 6));

            panel.Children.Add(CreateActionButton(
                "卸载",
                "SettingsDangerButtonStyle",
                isEnabled: !isBusy,
                tag: $"uninstall:{packId}",
                onClick: () => _bridge.UninstallOcrPack?.Invoke(packId)));
        }
        else
        {
            panel.Children.Add(CreateActionButton(
                "当前使用",
                "SettingsPrimaryButtonStyle",
                isEnabled: false,
                tag: $"active:{packId}",
                onClick: null,
                rightMargin: 6));

            if (pack.IsOfficial)
            {
                panel.Children.Add(CreateActionButton(
                    "校验修复",
                    "SettingsSecondaryButtonStyle",
                    isEnabled: !isBusy,
                    tag: $"repair:{packId}",
                    onClick: () => _bridge.DownloadOrRepairOcrPack?.Invoke(packId),
                    rightMargin: 6));
            }

            panel.Children.Add(CreateActionButton(
                "卸载",
                "SettingsDangerButtonStyle",
                isEnabled: !isBusy,
                tag: $"uninstall:{packId}",
                onClick: () => _bridge.UninstallOcrPack?.Invoke(packId)));
        }

        return panel;
    }

    private Button CreateActionButton(
        string text,
        string styleKey,
        bool isEnabled,
        string tag,
        Action? onClick,
        double rightMargin = 0)
    {
        Button button = new()
        {
            Content = text,
            Style = (Style)FindResource(styleKey),
            Padding = new Thickness(10, 5, 10, 5),
            Margin = rightMargin > 0 ? new Thickness(0, 0, rightMargin, 0) : new Thickness(0),
            IsEnabled = isEnabled,
            Tag = tag
        };

        if (onClick is not null)
        {
            button.Click += (_, _) => onClick();
        }

        return button;
    }

    private static Border CreatePackStatusBadge(OcrPackSettingsItem pack)
    {
        string text = string.IsNullOrWhiteSpace(pack.StatusBadgeText)
            ? (pack.IsActive ? "当前使用" : pack.IsReady ? "已就绪" : pack.IsMissingFiles ? "文件不完整" : "未安装")
            : pack.StatusBadgeText;

        if (pack.IsActive)
        {
            return CreateTagBadge(text, "#1F22C55E", "#5522C55E", "#FF4ADE80");
        }

        if (pack.IsReady)
        {
            return CreateTagBadge(text, "#2400A8FF", "#4D00A8FF", "#FF38BDF8");
        }

        if (pack.IsMissingFiles)
        {
            return CreateTagBadge(text, "#24F59E0B", "#55F59E0B", "#FFFBBF24");
        }

        return CreateTagBadge(text, "#1A94A3B8", "#3394A3B8", "#FF94A3B8");
    }

    private static Border CreateTagBadge(string text, string bgHex, string borderHex, string fgHex)
    {
        return new Border
        {
            Background = CreateFrozenBrush(bgHex),
            BorderBrush = CreateFrozenBrush(borderHex),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = CreateFrozenBrush(fgHex)
            }
        };
    }

    private void SetBadgeBrush(Border border, TextBlock label, string bgKey, string borderHex, string fgKey)
    {
        border.Background = (Brush)FindResource(bgKey);
        border.BorderBrush = CreateFrozenBrush(borderHex);
        label.Foreground = (Brush)FindResource(fgKey);
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        SolidColorBrush brush = new((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private void OnEngineModeChecked(object sender, RoutedEventArgs e)
    {
        if (_isBinding)
        {
            return;
        }

        OcrEngineMode mode = ReferenceEquals(sender, ModeHighAccuracyRadio)
            ? OcrEngineMode.HighAccuracyOnnx
            : ReferenceEquals(sender, ModeSystemOnlyRadio)
                ? OcrEngineMode.SystemWinRt
                : OcrEngineMode.Auto;

        _bridge.SelectOcrEngineMode?.Invoke(mode);
    }

    private void OnCancelActivityClick(object sender, RoutedEventArgs e) => _bridge.CancelOcrPackActivity?.Invoke();

    private void OnImportPackClick(object sender, RoutedEventArgs e) => _bridge.ImportOcrPackFromDirectory?.Invoke();

    private void OnOpenPacksDirectoryClick(object sender, RoutedEventArgs e) => _bridge.OpenOcrPacksDirectory?.Invoke();

    private void OnRefreshPacksClick(object sender, RoutedEventArgs e) => _bridge.RefreshOcrPacks?.Invoke();
}
