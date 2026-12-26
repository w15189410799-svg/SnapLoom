using System.Windows.Controls;
using ScreenshotApp.App.Windows.Settings;
using ScreenshotApp.App.Windows.Settings.Pages;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Settings;
using ScreenshotApp.Platform.Windows.Diagnostics;
using ScreenshotApp.Platform.Windows.Windows;
using Xunit;
using static ScreenshotApp.App.Windows.Tests.Settings.SettingsWindowTests;

namespace ScreenshotApp.App.Windows.Tests.Settings;

public sealed class ToolbarCustomizationSectionTests
{
    [Fact]
    public void ToolbarCustomizationSection_GroupSwitchToggleReorderPreviewAndResetDefault_SyncEndToEnd()
    {
        RunOnStaThread(() =>
        {
            int liveDibsBefore = GdiResourceTracker.LiveDIBs;
            AppSettingsSnapshot snapshot = new()
            {
                OverlayToolbarPreferences = OverlayToolbarPreferences.CreateDefault()
            };
            List<OverlayToolbarPreferences> updates = [];

            SettingsWindowBridge? bridge = null;
            bridge = new SettingsWindowBridge
            {
                GetSnapshot = () => snapshot,
                TryApplyCaptureHotkey = static _ => (true, "已生效"),
                SetIdleDestroyTimeout = static _ => { },
                DestroyWarmWindowsNow = static () => { },
                SetStartupEnabled = static _ => (true, null),
                TogglePrivilegeMode = static () => { },
                OpenConfigDirectory = static () => { },
                UpdateQueuePreferences = static _ => { },
                ShowQueueDock = static () => { },
                ClearQueue = static () => { },
                UpdateScrollingPreferences = static _ => { },
                UpdatePinPreferences = static _ => { },
                SavePinWorkspace = static () => { },
                RestorePinWorkspace = static () => { },
                ClearPinWorkspace = static () => { },
                DockAllPins = static () => { },
                UndockAllPins = static () => { },
                DisableAllPinClickThrough = static () => { },
                UpdatePrivacyPreferences = static _ => { },
                UpdateOverlayToolbarPreferences = prefs =>
                {
                    updates.Add(prefs);
                    snapshot = snapshot with { OverlayToolbarPreferences = prefs };
                    bridge!.NotifyStateChanged();
                }
            };

            SettingsWindow window = new(bridge, SettingsNavigationSection.Capture);
            try
            {
                window.Show();
                CaptureSettingsView capture = Assert.IsType<CaptureSettingsView>(window.CurrentCaptureView);
                ToolbarCustomizationSection section = Assert.IsType<ToolbarCustomizationSection>(capture.ToolbarCustomizationSection);

                // 1. 默认态：24 / 24 项，恢复默认禁用，标注组 13 行，首项禁上移、末项禁下移，预览条 24 项且含分组分隔线
                Assert.Equal(OverlayToolbarGroup.Annotation, section.ActiveGroup);
                Assert.Equal("24 / 24 项", section.EnabledCountTextControl.Text);
                Assert.Equal("标注工具 (13/13)", section.AnnotationGroupTabControl.Content as string);
                Assert.Equal("输出与功能动作 (11/11)", section.ActionGroupTabControl.Content as string);
                Assert.False(section.ResetDefaultButtonControl.IsEnabled);
                Assert.True(section.IsPreviewGroupDividerVisible);
                Assert.Equal(24, section.GetPreviewItemIds().Count);
                Assert.Equal(13, section.GetDisplayedRowItemIds().Count);

                Assert.True(section.TryGetRowControls(OverlayToolbarItemId.Select, out Button selectUp, out Button selectDown, out CheckBox selectToggle));
                Assert.False(selectUp.IsEnabled);
                Assert.True(selectDown.IsEnabled);
                Assert.True(selectToggle.IsChecked);

                Assert.True(section.TryGetRowControls(OverlayToolbarItemId.Redo, out Button redoUp, out Button redoDown, out _));
                Assert.True(redoUp.IsEnabled);
                Assert.False(redoDown.IsEnabled);

                // 2. 隐藏 Mosaic -> 计数变 23 / 24 项，预览条实时移除 Mosaic，恢复默认启用
                Assert.True(section.TryGetRowControls(OverlayToolbarItemId.Mosaic, out _, out _, out CheckBox mosaicToggle));
                mosaicToggle.IsChecked = false;
                Assert.Single(updates);
                Assert.False(updates[^1].IsItemVisible(OverlayToolbarItemId.Mosaic));
                Assert.Equal("23 / 24 项", section.EnabledCountTextControl.Text);
                Assert.Equal("标注工具 (12/13)", section.AnnotationGroupTabControl.Content as string);
                Assert.True(section.ResetDefaultButtonControl.IsEnabled);
                Assert.DoesNotContain(OverlayToolbarItemId.Mosaic, section.GetPreviewItemIds());
                Assert.Equal(23, section.GetPreviewItemIds().Count);

                // 3. 上移 Shape -> 列表与微缩预览条同时把 Shape 提到首位
                Assert.True(section.TryGetRowControls(OverlayToolbarItemId.Shape, out Button shapeUp, out _, out _));
                Click(shapeUp);
                Assert.Equal(OverlayToolbarItemId.Shape, section.GetDisplayedRowItemIds()[0]);
                Assert.Equal(OverlayToolbarItemId.Select, section.GetDisplayedRowItemIds()[1]);
                Assert.Equal(OverlayToolbarItemId.Shape, section.GetPreviewItemIds()[0]);
                Assert.Equal(OverlayToolbarItemId.Select, section.GetPreviewItemIds()[1]);

                // 4. 拖拽重排（将 Text 拖到列表首位 insertionSlot=0）
                section.ApplyDropReorderForTesting(OverlayToolbarItemId.Text, insertionSlot: 0);
                Assert.Equal(OverlayToolbarItemId.Text, section.GetDisplayedRowItemIds()[0]);
                Assert.Equal(OverlayToolbarItemId.Text, section.GetPreviewItemIds()[0]);

                // 5. 切换至「输出与功能动作」组：Copy 锁定必显不可关，但可自由上移；Cancel 可隐藏
                section.ActionGroupTabControl.IsChecked = true;
                Assert.Equal(OverlayToolbarGroup.Action, section.ActiveGroup);
                Assert.Equal(11, section.GetDisplayedRowItemIds().Count);

                Assert.True(section.TryGetRowControls(OverlayToolbarItemId.Copy, out Button copyUp, out Button copyDown, out CheckBox copyToggle));
                Assert.True(copyToggle.IsChecked);
                Assert.False(copyToggle.IsEnabled);
                Assert.True(copyUp.IsEnabled);
                Assert.False(copyDown.IsEnabled);

                Click(copyUp);
                IReadOnlyList<OverlayToolbarItemId> actionRows = section.GetDisplayedRowItemIds();
                Assert.Equal(OverlayToolbarItemId.Copy, actionRows[^2]);
                Assert.Equal(OverlayToolbarItemId.Cancel, actionRows[^1]);
                IReadOnlyList<OverlayToolbarItemId> previewAfterCopyUp = section.GetPreviewItemIds();
                Assert.Equal(OverlayToolbarItemId.Copy, previewAfterCopyUp[^2]);
                Assert.Equal(OverlayToolbarItemId.Cancel, previewAfterCopyUp[^1]);

                Assert.True(section.TryGetRowControls(OverlayToolbarItemId.Cancel, out _, out _, out CheckBox cancelToggle));
                Assert.True(cancelToggle.IsEnabled);
                cancelToggle.IsChecked = false;
                Assert.False(updates[^1].IsItemVisible(OverlayToolbarItemId.Cancel));
                Assert.DoesNotContain(OverlayToolbarItemId.Cancel, section.GetPreviewItemIds());
                Assert.Equal("22 / 24 项", section.EnabledCountTextControl.Text);

                // 6. 整组隐藏全部标注工具 -> 微缩预览条自动隐藏分组分隔线（无孤立分隔线）
                OverlayToolbarPreferences allAnnotationsHidden = updates[^1];
                foreach (OverlayToolbarItemDescriptor item in OverlayToolbarCatalog.AnnotationItems)
                {
                    allAnnotationsHidden = allAnnotationsHidden.SetItemVisible(item.Id, false);
                }

                snapshot = snapshot with { OverlayToolbarPreferences = allAnnotationsHidden };
                bridge.NotifyStateChanged();
                Assert.False(section.IsPreviewGroupDividerVisible);
                Assert.Equal("标注工具 (0/13)", section.AnnotationGroupTabControl.Content as string);

                // 7. 点击「恢复默认」-> 全部 24 项显隐、排序与分隔线还原，恢复默认按钮重新禁用
                Click(section.ResetDefaultButtonControl);
                Assert.True(updates[^1].IsDefault());
                Assert.Equal("24 / 24 项", section.EnabledCountTextControl.Text);
                Assert.Equal("标注工具 (13/13)", section.AnnotationGroupTabControl.Content as string);
                Assert.Equal("输出与功能动作 (11/11)", section.ActionGroupTabControl.Content as string);
                Assert.False(section.ResetDefaultButtonControl.IsEnabled);
                Assert.True(section.IsPreviewGroupDividerVisible);
                Assert.Equal(24, section.GetPreviewItemIds().Count);
                Assert.Equal(OverlayToolbarItemId.Copy, section.GetPreviewItemIds()[^1]);
            }
            finally
            {
                window.Close();
            }

            Assert.Equal(liveDibsBefore, GdiResourceTracker.LiveDIBs);
            Assert.Equal(0, Win32UiaInterop.LiveComObjects);
            Assert.False(MediaResourceTracker.HasAnyLiveResources);
        });
    }

    [Theory]
    [InlineData(0, 0, 4, 0)]
    [InlineData(0, 1, 4, 0)]
    [InlineData(0, 2, 4, 1)]
    [InlineData(0, 4, 4, 3)]
    [InlineData(3, 0, 4, 0)]
    [InlineData(3, 1, 4, 1)]
    [InlineData(3, 3, 4, 3)]
    [InlineData(3, 4, 4, 3)]
    [InlineData(1, 3, 4, 2)]
    public void ResolveDropTargetIndex_MapsInsertionSlotsAccurately(
        int sourceIndex,
        int insertionSlot,
        int itemCount,
        int expectedTarget)
    {
        Assert.Equal(expectedTarget, ToolbarCustomizationSection.ResolveDropTargetIndex(sourceIndex, insertionSlot, itemCount));
    }
}
