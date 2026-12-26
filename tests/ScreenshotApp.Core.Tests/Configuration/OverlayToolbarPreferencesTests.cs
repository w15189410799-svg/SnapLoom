using ScreenshotApp.Core.Configuration;
using Xunit;

namespace ScreenshotApp.Core.Tests.Configuration;

public sealed class OverlayToolbarPreferencesTests
{
    private static readonly OverlayToolbarItemId[] ExpectedDefaultAnnotationOrder =
    [
        OverlayToolbarItemId.Select,
        OverlayToolbarItemId.Shape,
        OverlayToolbarItemId.Line,
        OverlayToolbarItemId.Pen,
        OverlayToolbarItemId.Highlighter,
        OverlayToolbarItemId.Mosaic,
        OverlayToolbarItemId.Text,
        OverlayToolbarItemId.Eraser,
        OverlayToolbarItemId.StepCounter,
        OverlayToolbarItemId.Spotlight,
        OverlayToolbarItemId.Loupe,
        OverlayToolbarItemId.Undo,
        OverlayToolbarItemId.Redo
    ];

    private static readonly OverlayToolbarItemId[] ExpectedDefaultActionOrder =
    [
        OverlayToolbarItemId.SmartRedact,
        OverlayToolbarItemId.ExtractText,
        OverlayToolbarItemId.ScrollingCapture,
        OverlayToolbarItemId.Recording,
        OverlayToolbarItemId.Pin,
        OverlayToolbarItemId.Beautify,
        OverlayToolbarItemId.Save,
        OverlayToolbarItemId.QuickSave,
        OverlayToolbarItemId.Enqueue,
        OverlayToolbarItemId.Cancel,
        OverlayToolbarItemId.Copy
    ];

    [Fact]
    public void CreateDefault_Has13AnnotationsAnd11ActionsInExpectedOrderAndOnlyCopyRequired()
    {
        OverlayToolbarPreferences defaults = OverlayToolbarPreferences.CreateDefault();

        Assert.True(defaults.IsDefault());
        Assert.Equal(24, OverlayToolbarCatalog.AllItems.Count);
        Assert.Equal(13, defaults.AnnotationItems.Count);
        Assert.Equal(11, defaults.ActionItems.Count);
        Assert.Equal(24, defaults.GetVisibleCount());
        Assert.Equal(13, defaults.GetGroupVisibleCount(OverlayToolbarGroup.Annotation));
        Assert.Equal(11, defaults.GetGroupVisibleCount(OverlayToolbarGroup.Action));

        Assert.Equal(ExpectedDefaultAnnotationOrder, defaults.AnnotationItems.Select(static e => e.Id).ToArray());
        Assert.Equal(ExpectedDefaultActionOrder, defaults.ActionItems.Select(static e => e.Id).ToArray());
        Assert.All(defaults.AnnotationItems, static e => Assert.True(e.Visible));
        Assert.All(defaults.ActionItems, static e => Assert.True(e.Visible));

        foreach (OverlayToolbarItemDescriptor descriptor in OverlayToolbarCatalog.AllItems)
        {
            Assert.False(string.IsNullOrWhiteSpace(descriptor.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.ShortcutHint));
            Assert.Equal(descriptor.Id == OverlayToolbarItemId.Copy, descriptor.IsRequired);
            Assert.Equal(descriptor.Id == OverlayToolbarItemId.Copy, OverlayToolbarCatalog.IsRequired(descriptor.Id));
        }
    }

    [Fact]
    public void Normalize_FiltersUnknownAndWrongGroup_DeduplicatesFirstOccurrence_BackfillsMissing_AndForcesCopyVisible()
    {
        OverlayToolbarPreferences malformed = new()
        {
            AnnotationItems =
            [
                new OverlayToolbarItemEntry((OverlayToolbarItemId)999, visible: false),
                new OverlayToolbarItemEntry(OverlayToolbarItemId.Copy, visible: false),
                new OverlayToolbarItemEntry(OverlayToolbarItemId.Mosaic, visible: false),
                new OverlayToolbarItemEntry(OverlayToolbarItemId.Mosaic, visible: true),
                new OverlayToolbarItemEntry(OverlayToolbarItemId.Shape, visible: true)
            ],
            ActionItems =
            [
                new OverlayToolbarItemEntry(OverlayToolbarItemId.Pen, visible: false),
                new OverlayToolbarItemEntry(OverlayToolbarItemId.Copy, visible: false),
                new OverlayToolbarItemEntry(OverlayToolbarItemId.Cancel, visible: false),
                new OverlayToolbarItemEntry(OverlayToolbarItemId.Cancel, visible: true),
                new OverlayToolbarItemEntry((OverlayToolbarItemId)(-5), visible: true)
            ]
        };

        OverlayToolbarPreferences normalized = malformed.Normalize();

        Assert.Equal(13, normalized.AnnotationItems.Count);
        Assert.Equal(OverlayToolbarItemId.Mosaic, normalized.AnnotationItems[0].Id);
        Assert.False(normalized.AnnotationItems[0].Visible);
        Assert.Equal(OverlayToolbarItemId.Shape, normalized.AnnotationItems[1].Id);
        Assert.True(normalized.AnnotationItems[1].Visible);
        // 缺失项按默认顺序补齐且默认 Visible = true
        Assert.Equal(OverlayToolbarItemId.Select, normalized.AnnotationItems[2].Id);
        Assert.True(normalized.AnnotationItems[2].Visible);
        Assert.Equal(OverlayToolbarItemId.Redo, normalized.AnnotationItems[^1].Id);

        Assert.Equal(11, normalized.ActionItems.Count);
        Assert.Equal(OverlayToolbarItemId.Copy, normalized.ActionItems[0].Id);
        Assert.True(normalized.ActionItems[0].Visible); // Copy 强制可见
        Assert.Equal(OverlayToolbarItemId.Cancel, normalized.ActionItems[1].Id);
        Assert.False(normalized.ActionItems[1].Visible); // 首次出现去重保留 false
        Assert.Equal(OverlayToolbarItemId.SmartRedact, normalized.ActionItems[2].Id);
        Assert.True(normalized.ActionItems[2].Visible);
        Assert.Equal(OverlayToolbarItemId.Enqueue, normalized.ActionItems[^1].Id);
    }

    [Fact]
    public void SetItemVisible_AllowsHidingAnyNonRequiredItemIncludingCancel_AndRejectsHidingCopy()
    {
        OverlayToolbarPreferences prefs = OverlayToolbarPreferences.CreateDefault();

        prefs = prefs.SetItemVisible(OverlayToolbarItemId.Mosaic, false);
        prefs = prefs.SetItemVisible(OverlayToolbarItemId.Cancel, false);
        prefs = prefs.SetItemVisible(OverlayToolbarItemId.Copy, false);

        Assert.False(prefs.IsDefault());
        Assert.False(prefs.IsItemVisible(OverlayToolbarItemId.Mosaic));
        Assert.False(prefs.IsItemVisible(OverlayToolbarItemId.Cancel));
        Assert.True(prefs.IsItemVisible(OverlayToolbarItemId.Copy));
        Assert.Equal(22, prefs.GetVisibleCount());
        Assert.Equal(12, prefs.GetGroupVisibleCount(OverlayToolbarGroup.Annotation));
        Assert.Equal(10, prefs.GetGroupVisibleCount(OverlayToolbarGroup.Action));

        // 恢复可见后回到默认态
        prefs = prefs.SetItemVisible(OverlayToolbarItemId.Mosaic, true)
                     .SetItemVisible(OverlayToolbarItemId.Cancel, true);
        Assert.True(prefs.IsDefault());
    }

    [Fact]
    public void MoveItem_AndMoveItemToIndex_HandleInGroupReorderAndBoundsSafely()
    {
        OverlayToolbarPreferences prefs = OverlayToolbarPreferences.CreateDefault();

        // 首项上移 / 末项下移 / 跨组误调均安全无操作
        Assert.Equal(prefs, prefs.MoveItem(OverlayToolbarGroup.Annotation, OverlayToolbarItemId.Select, -1));
        Assert.Equal(prefs, prefs.MoveItem(OverlayToolbarGroup.Annotation, OverlayToolbarItemId.Redo, 1));
        Assert.Equal(prefs, prefs.MoveItem(OverlayToolbarGroup.Annotation, OverlayToolbarItemId.Copy, -1));

        // 正常上移 / 下移
        OverlayToolbarPreferences moved = prefs
            .MoveItem(OverlayToolbarGroup.Annotation, OverlayToolbarItemId.Shape, -1)
            .MoveItem(OverlayToolbarGroup.Action, OverlayToolbarItemId.Copy, -1);

        Assert.False(moved.IsDefault());
        Assert.Equal(OverlayToolbarItemId.Shape, moved.AnnotationItems[0].Id);
        Assert.Equal(OverlayToolbarItemId.Select, moved.AnnotationItems[1].Id);
        Assert.Equal(OverlayToolbarItemId.Copy, moved.ActionItems[^2].Id);
        Assert.Equal(OverlayToolbarItemId.Cancel, moved.ActionItems[^1].Id);

        // MoveItemToIndex 支持越界钳位（负数钳位到 0，超大值钳位到末尾）
        OverlayToolbarPreferences dragged = moved
            .MoveItemToIndex(OverlayToolbarGroup.Action, OverlayToolbarItemId.Copy, -99)
            .MoveItemToIndex(OverlayToolbarGroup.Annotation, OverlayToolbarItemId.Shape, 999);

        Assert.Equal(OverlayToolbarItemId.Copy, dragged.ActionItems[0].Id);
        Assert.Equal(OverlayToolbarItemId.Shape, dragged.AnnotationItems[^1].Id);
    }

    [Fact]
    public void JsonAppConfigStore_LegacyConfigWithoutOverlayToolbar_FallsBackToDefault_AndCustomRoundTripsSafely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ScreenshotApp_ToolbarTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.json");
            JsonAppConfigStore store = new(configPath);

            // 1. 老版本 config.json 缺失 overlayToolbar 字段 -> 平滑回退 24 项全显默认布局
            File.WriteAllText(configPath, """
                {
                  "schemaVersion": 1,
                  "idleDestroyTimeoutSeconds": 300,
                  "enableSmartSubRegionSnap": true
                }
                """);

            AppConfigLoadResult legacyLoaded = store.Load();
            Assert.True(legacyLoaded.LoadedFromDisk);
            Assert.False(legacyLoaded.RecoveredFromCorruption);
            Assert.True(legacyLoaded.Config.OverlayToolbar.IsDefault());
            Assert.Equal(24, legacyLoaded.Config.OverlayToolbar.GetVisibleCount());

            // 2. 自定义布局保存与重新加载 round-trip
            OverlayToolbarPreferences customized = OverlayToolbarPreferences.CreateDefault()
                .SetItemVisible(OverlayToolbarItemId.Loupe, false)
                .SetItemVisible(OverlayToolbarItemId.Cancel, false)
                .MoveItemToIndex(OverlayToolbarGroup.Annotation, OverlayToolbarItemId.Text, 0)
                .MoveItemToIndex(OverlayToolbarGroup.Action, OverlayToolbarItemId.Copy, 0);

            AppConfig toSave = AppConfig.CreateDefault() with { OverlayToolbar = customized };
            Assert.True(store.TrySave(toSave, out string? error));
            Assert.Null(error);

            AppConfigLoadResult roundTripped = store.Load();
            Assert.True(roundTripped.LoadedFromDisk);
            Assert.False(roundTripped.RecoveredFromCorruption);
            Assert.Equal(customized, roundTripped.Config.OverlayToolbar);
            Assert.Equal(OverlayToolbarItemId.Text, roundTripped.Config.OverlayToolbar.AnnotationItems[0].Id);
            Assert.Equal(OverlayToolbarItemId.Copy, roundTripped.Config.OverlayToolbar.ActionItems[0].Id);
            Assert.False(roundTripped.Config.OverlayToolbar.IsItemVisible(OverlayToolbarItemId.Loupe));
            Assert.False(roundTripped.Config.OverlayToolbar.IsItemVisible(OverlayToolbarItemId.Cancel));

            // 3. 含未知字符串 ID 与 Copy=false 的手改 JSON -> 宽容过滤未知项、补齐缺失项且强制 Copy=true，不损坏整份配置
            File.WriteAllText(configPath, """
                {
                  "schemaVersion": 1,
                  "overlayToolbar": {
                    "annotationItems": [
                      { "id": "FutureMagicTool", "visible": true },
                      { "id": "Pen", "visible": false }
                    ],
                    "actionItems": [
                      { "id": "Copy", "visible": false },
                      { "id": "Enqueue" }
                    ]
                  }
                }
                """);

            AppConfigLoadResult tolerantLoaded = store.Load();
            Assert.True(tolerantLoaded.LoadedFromDisk);
            Assert.False(tolerantLoaded.RecoveredFromCorruption);
            Assert.Equal(13, tolerantLoaded.Config.OverlayToolbar.AnnotationItems.Count);
            Assert.Equal(OverlayToolbarItemId.Pen, tolerantLoaded.Config.OverlayToolbar.AnnotationItems[0].Id);
            Assert.False(tolerantLoaded.Config.OverlayToolbar.AnnotationItems[0].Visible);
            Assert.Equal(11, tolerantLoaded.Config.OverlayToolbar.ActionItems.Count);
            Assert.Equal(OverlayToolbarItemId.Copy, tolerantLoaded.Config.OverlayToolbar.ActionItems[0].Id);
            Assert.True(tolerantLoaded.Config.OverlayToolbar.ActionItems[0].Visible);
            Assert.Equal(OverlayToolbarItemId.Enqueue, tolerantLoaded.Config.OverlayToolbar.ActionItems[1].Id);
            Assert.True(tolerantLoaded.Config.OverlayToolbar.ActionItems[1].Visible);

            // 4. 缺失 id 或键名拼错的 JSON 条目不得静默落入枚举 0 (Select)，且不能覆盖后续合法 Select
            File.WriteAllText(configPath, """
                {
                  "schemaVersion": 1,
                  "overlayToolbar": {
                    "annotationItems": [
                      { "visible": false },
                      { "tool": "Pen", "visible": false },
                      { "id": "Shape", "visible": true },
                      { "id": "Select", "visible": true }
                    ],
                    "actionItems": [
                      { "visible": false },
                      { "id": "Save", "visible": false }
                    ]
                  }
                }
                """);

            AppConfigLoadResult missingIdLoaded = store.Load();
            Assert.True(missingIdLoaded.LoadedFromDisk);
            Assert.False(missingIdLoaded.RecoveredFromCorruption);
            Assert.Equal(13, missingIdLoaded.Config.OverlayToolbar.AnnotationItems.Count);
            Assert.Equal(OverlayToolbarItemId.Shape, missingIdLoaded.Config.OverlayToolbar.AnnotationItems[0].Id);
            Assert.Equal(OverlayToolbarItemId.Select, missingIdLoaded.Config.OverlayToolbar.AnnotationItems[1].Id);
            Assert.True(missingIdLoaded.Config.OverlayToolbar.AnnotationItems[1].Visible);
            Assert.Equal(11, missingIdLoaded.Config.OverlayToolbar.ActionItems.Count);
            Assert.Equal(OverlayToolbarItemId.Save, missingIdLoaded.Config.OverlayToolbar.ActionItems[0].Id);
            Assert.False(missingIdLoaded.Config.OverlayToolbar.ActionItems[0].Visible);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
