using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Configuration;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Platform.Abstractions.Primitives;
using SkiaSharp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class TextFontSizeAndFamilyTests
{
    private static readonly PixelRect Selection = new(0, 0, 320, 200);
    private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void StyleMetrics_ClampDpiRoundTripStepAndNormalizeFontFamily_WorkAcrossEdgeCases()
    {
        Assert.Equal(AnnotationStyleMetrics.DefaultLogicalFontSize, AnnotationStyleMetrics.ClampLogicalFontSize(float.NaN));
        Assert.Equal(AnnotationStyleMetrics.DefaultLogicalFontSize, AnnotationStyleMetrics.ClampLogicalFontSize(float.PositiveInfinity));
        Assert.Equal(AnnotationStyleMetrics.DefaultLogicalFontSize, AnnotationStyleMetrics.ClampLogicalFontSize(float.NegativeInfinity));
        Assert.Equal(AnnotationStyleMetrics.MinLogicalFontSize, AnnotationStyleMetrics.ClampLogicalFontSize(3f));
        Assert.Equal(AnnotationStyleMetrics.MaxLogicalFontSize, AnnotationStyleMetrics.ClampLogicalFontSize(260f));
        Assert.Equal(23f, AnnotationStyleMetrics.ClampLogicalFontSize(22.6f));

        foreach (double dpi in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            foreach (float logical in new[] { 10f, 15f, 20f, 33f, 72f, 144f })
            {
                float physical = AnnotationStyleMetrics.GetPhysicalFontSize(logical, dpi);
                Assert.Equal(logical, AnnotationStyleMetrics.GetLogicalFontSize(physical, dpi));
            }
        }

        Assert.Equal(22f, AnnotationStyleMetrics.StepLogicalFontSize(20f, 1));
        Assert.Equal(18f, AnnotationStyleMetrics.StepLogicalFontSize(20f, -1));
        Assert.Equal(21f, AnnotationStyleMetrics.StepLogicalFontSize(20f, 1, 1f));
        Assert.Equal(19f, AnnotationStyleMetrics.StepLogicalFontSize(20f, -1, 1f));
        Assert.Equal(AnnotationStyleMetrics.MinLogicalFontSize, AnnotationStyleMetrics.StepLogicalFontSize(10f, -5));
        Assert.Equal(AnnotationStyleMetrics.MaxLogicalFontSize, AnnotationStyleMetrics.StepLogicalFontSize(144f, 5));

        Assert.Equal(AnnotationStyleMetrics.DefaultTextFontFamily, AnnotationStyleMetrics.NormalizeFontFamily(null));
        Assert.Equal(AnnotationStyleMetrics.DefaultTextFontFamily, AnnotationStyleMetrics.NormalizeFontFamily("   \t\r\n "));
        Assert.Equal("Consolas", AnnotationStyleMetrics.NormalizeFontFamily(" \u0001Consolas\u0007 \n"));
        string oversized = new('A', 200);
        Assert.Equal(AnnotationStyleMetrics.MaxFontFamilyNameLength, AnnotationStyleMetrics.NormalizeFontFamily(oversized).Length);
    }

    [Fact]
    public void AnnotationPreferences_LegacyConfigFallbackAndRoundTrip_PersistFreeFontSizeAndFamily()
    {
        string legacyJson = """
        {
          "schemaVersion": 1,
          "annotation": {
            "colorHex": "#EF4444",
            "sizePreset": "Large"
          }
        }
        """;
        AppConfig? parsedLegacy = JsonSerializer.Deserialize<AppConfig>(legacyJson, CaseInsensitiveJsonOptions);
        Assert.NotNull(parsedLegacy);
        Assert.Null(parsedLegacy.Annotation.TextFontSize);
        Assert.Null(parsedLegacy.Annotation.TextFontFamily);
        Assert.Equal(30f, parsedLegacy.Annotation.GetEffectiveTextFontSize());
        Assert.Equal(AnnotationStyleMetrics.DefaultTextFontFamily, parsedLegacy.Annotation.GetEffectiveTextFontFamily());

        AnnotationPreferences legacySmall = new()
        {
            ToolStyles = AnnotationToolStylesPreferences.CreateDefault() with
            {
                Text = new ColoredToolStylePreference { ColorHex = "#EF4444", SizePreset = AnnotationSizePreset.Small }
            }
        };
        Assert.Equal(14f, legacySmall.GetEffectiveTextFontSize());
        Assert.Equal(14f, legacySmall.Normalize().TextFontSize);

        AnnotationPreferences legacyMedium = new()
        {
            ToolStyles = AnnotationToolStylesPreferences.CreateDefault() with
            {
                Text = new ColoredToolStylePreference { ColorHex = "#EF4444", SizePreset = AnnotationSizePreset.Medium }
            }
        };
        Assert.Equal(20f, legacyMedium.GetEffectiveTextFontSize());

        AnnotationPreferences invalidValues = new()
        {
            TextFontSize = 999f,
            TextFontFamily = "  \u0000SimSun\r\n "
        };
        AnnotationPreferences normalizedInvalid = invalidValues.Normalize();
        Assert.Equal(144f, normalizedInvalid.TextFontSize);
        Assert.Equal("SimSun", normalizedInvalid.TextFontFamily);

        string tempDir = Path.Combine(Path.GetTempPath(), $"snaploom-font-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            JsonAppConfigStore store = new(Path.Combine(tempDir, "config.json"));
            AppConfig toSave = AppConfig.CreateDefault() with
            {
                Annotation = new AnnotationPreferences
                {
                    TextFontSize = 37f,
                    TextFontFamily = "Consolas"
                }.Normalize()
            };
            store.Save(toSave);

            AppConfigLoadResult reloaded = store.Load();
            Assert.True(reloaded.LoadedFromDisk);
            Assert.Equal(37f, reloaded.Config.Annotation.GetEffectiveTextFontSize());
            Assert.Equal("Consolas", reloaded.Config.Annotation.GetEffectiveTextFontFamily());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SessionState_FreeFontSizeAndFamily_CoversAllFourStatesClampAndUndo()
    {
        AnnotationSessionState state = new();

        // 4. 空闲态改默认字号与字体，下一次落笔生效且 ClearAll 不丢记忆
        state.SelectToolGroup(AnnotationToolGroup.Text);
        state.SetTextFontSize(26f, activeDpiScale: 1.5, Selection);
        state.SetTextFontFamily("Consolas", Selection);
        Assert.Equal(26f, state.CurrentTextLogicalFontSize);
        Assert.Equal("Consolas", state.CurrentTextFontFamily);
        Assert.Equal(26f, state.GetDisplayTextLogicalFontSize(1.5));
        Assert.Equal("Consolas", state.GetDisplayTextFontFamily());

        // 1. 新建文字草稿实时更新并同步记忆默认值
        Assert.True(state.BeginTextEdit(240, 160, Selection, dpiScale: 1.5));
        Assert.Equal(39f, state.ActiveTextDraft!.FontSize);
        Assert.Equal("Consolas", state.ActiveTextDraft.FontFamily);

        state.SetTextFontSize(34f, activeDpiScale: 1.5, Selection);
        state.SetTextFontFamily("SimSun", Selection);
        Assert.Equal(51f, state.ActiveTextDraft.FontSize);
        Assert.Equal("SimSun", state.ActiveTextDraft.FontFamily);
        Assert.Equal(34f, state.CurrentTextLogicalFontSize);
        Assert.Equal("SimSun", state.CurrentTextFontFamily);

        state.UpdateTextDraft("EdgeBoundText");
        Assert.True(state.CommitTextEdit());
        TextAnnotation committed = Assert.IsType<TextAnnotation>(Assert.Single(state.CommittedItems));

        // 3. Select 选中已有文字：放大字号触发 ClampTextAnchor 防越界，并完整支持 Ctrl+Z 撤销，且不污染默认值
        state.SelectToolGroup(AnnotationToolGroup.Select);
        state.SetTextFontSize(12f, activeDpiScale: 1.5, Selection); // 未选中时不污染
        state.SetTextFontFamily("Arial", Selection);
        Assert.Equal(34f, state.CurrentTextLogicalFontSize);
        Assert.Equal("SimSun", state.CurrentTextFontFamily);

        Assert.True(state.TrySelectAnnotationByIndex(0));
        Assert.Equal(34f, state.GetDisplayTextLogicalFontSize(1.5));
        Assert.Equal("SimSun", state.GetDisplayTextFontFamily());

        state.SetTextFontSize(80f, activeDpiScale: 1.0, Selection);
        TextAnnotation enlarged = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(80f, enlarged.FontSize);
        Assert.Equal(80f, state.GetDisplayTextLogicalFontSize(1.0));
        Assert.True(enlarged.Anchor.X <= committed.Anchor.X);
        Assert.True(enlarged.Anchor.Y <= committed.Anchor.Y);
        PixelRect enlargedBounds = AnnotationTextMetrics.MeasureTextBounds(enlarged);
        Assert.True(enlargedBounds.Left >= Selection.Left);
        Assert.True(enlargedBounds.Top >= Selection.Top);
        Assert.Equal(34f, state.CurrentTextLogicalFontSize); // 不污染默认值

        state.SetTextFontFamily("Consolas", Selection);
        Assert.Equal("Consolas", Assert.IsType<TextAnnotation>(state.CommittedItems[0]).FontFamily);
        Assert.Equal("Consolas", state.GetDisplayTextFontFamily());
        Assert.Equal("SimSun", state.CurrentTextFontFamily); // 不污染默认值

        Assert.True(state.Undo());
        Assert.Equal("SimSun", Assert.IsType<TextAnnotation>(state.CommittedItems[0]).FontFamily);
        Assert.True(state.Undo());
        Assert.Equal(committed, Assert.IsType<TextAnnotation>(state.CommittedItems[0]));

        // 2. 双击重编历史文字：仅修改重编草稿，绝不污染默认值
        Assert.True(state.TrySelectAnnotationByIndex(0));
        Assert.True(state.BeginReeditActiveText());
        Assert.True(state.IsReeditingHistoricalText);
        state.SetTextFontSize(48f, activeDpiScale: 1.0, Selection);
        state.SetTextFontFamily("Segoe UI", Selection);
        Assert.Equal(48f, state.ActiveTextDraft!.FontSize);
        Assert.Equal("Segoe UI", state.ActiveTextDraft.FontFamily);
        Assert.Equal(48f, state.GetDisplayTextLogicalFontSize(1.0));
        Assert.Equal("Segoe UI", state.GetDisplayTextFontFamily());
        Assert.Equal(34f, state.CurrentTextLogicalFontSize);
        Assert.Equal("SimSun", state.CurrentTextFontFamily);
        Assert.True(state.CommitTextEdit());

        TextAnnotation reedited = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(48f, reedited.FontSize);
        Assert.Equal("Segoe UI", reedited.FontFamily);

        state.ClearAll();
        Assert.Equal(34f, state.CurrentTextLogicalFontSize);
        Assert.Equal("SimSun", state.CurrentTextFontFamily);
    }

    [Fact]
    public void Renderer_TryCreateTextTypeface_AcceptsCanonicalAndLocalizedChineseAliasesWithoutFallbackKill()
    {
        using SKTypeface? yaheiUi = AnnotationRenderer.TryCreateTextTypeface("Microsoft YaHei UI");
        Assert.NotNull(yaheiUi);
        Assert.Contains("YaHei", yaheiUi.FamilyName, StringComparison.OrdinalIgnoreCase);

        using SKTypeface? localizedYahei = AnnotationRenderer.TryCreateTextTypeface("微软雅黑");
        Assert.NotNull(localizedYahei);
        Assert.True(
            localizedYahei.FamilyName.Contains("YaHei", StringComparison.OrdinalIgnoreCase) ||
            localizedYahei.FamilyName.Contains("微软雅黑", StringComparison.OrdinalIgnoreCase),
            $"Expected localized alias '微软雅黑' to resolve to Microsoft YaHei without false rejection, got '{localizedYahei.FamilyName}'.");

        using SKTypeface? localizedSimSun = AnnotationRenderer.TryCreateTextTypeface("宋体");
        Assert.NotNull(localizedSimSun);
        Assert.True(
            localizedSimSun.FamilyName.Contains("SimSun", StringComparison.OrdinalIgnoreCase) ||
            localizedSimSun.FamilyName.Contains("宋体", StringComparison.OrdinalIgnoreCase),
            $"Expected localized alias '宋体' to resolve to SimSun without false rejection, got '{localizedSimSun.FamilyName}'.");

        using SKTypeface? missing = AnnotationRenderer.TryCreateTextTypeface("__NonExistent_Font_Family_9999__");
        Assert.NotNull(missing);
        Assert.False(string.IsNullOrWhiteSpace(missing.FamilyName));

        // 端到端烘焙不同字体与自由字号，验证有真实像素渲染且无异常泄漏
        byte[] bgra = new byte[240 * 120 * 4];
        CapturedImage baseImage = new(new PixelRect(0, 0, 240, 120), 240, 120, 240 * 4, bgra);
        CapturedImage rendered = AnnotationRenderer.RenderLocal(
            baseImage,
            [
                new TextAnnotation(new PixelPoint(16, 16), "中文ABC", AnnotationColor.Red, 36f, "宋体"),
                new TextAnnotation(new PixelPoint(16, 68), "Code 123", AnnotationColor.Blue, 27f, "Consolas")
            ]);

        int nonZeroPixels = 0;
        ReadOnlySpan<byte> pixels = rendered.GetPixelBytes();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0)
            {
                nonZeroPixels++;
            }
        }

        Assert.True(nonZeroPixels > 50, $"Expected visible rendered text pixels, got {nonZeroPixels}.");
    }

    [Fact]
    public void SessionState_PreviewTextFontSize_ReboundsAnchorAndCoalescesSliderDragIntoSingleUndoEntry()
    {
        AnnotationSessionState state = new();
        PixelRect selection = new(0, 0, 220, 120);

        state.SelectTool(AnnotationTool.Text);
        Assert.True(state.BeginTextEdit(120, 80, selection, dpiScale: 1.0));
        state.UpdateTextDraft("EdgeText");
        Assert.True(state.CommitTextEdit());

        TextAnnotation original = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        PixelPoint originalAnchor = original.Anchor;

        // 切到 Select 选中历史文字
        state.SelectToolGroup(AnnotationToolGroup.Select);
        Assert.True(state.TrySelectAnnotationByIndex(0));
        Assert.True(state.IsHistoricalSelectionActive);

        // 连续滑块预览 20 -> 48 -> 72 -> 24 -> 20：放大触发 ClampTextAnchor 偏移，缩小与回拖至 20 时锚点逐步回弹
        state.PreviewTextFontSize(48f, activeDpiScale: 1.0, selectionBounds: selection);
        state.PreviewTextFontSize(72f, activeDpiScale: 1.0, selectionBounds: selection);
        TextAnnotation enlarged = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(72f, enlarged.FontSize);
        Assert.True(enlarged.Anchor.X < originalAnchor.X || enlarged.Anchor.Y < originalAnchor.Y);

        state.PreviewTextFontSize(22f, activeDpiScale: 1.0, selectionBounds: selection);
        TextAnnotation shrunkBack = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.True(shrunkBack.Anchor.X > enlarged.Anchor.X || shrunkBack.Anchor.Y > enlarged.Anchor.Y);

        state.PreviewTextFontSize(20f, activeDpiScale: 1.0, selectionBounds: selection);
        TextAnnotation rebounded = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(20f, rebounded.FontSize);
        Assert.Equal(originalAnchor, rebounded.Anchor);
        Assert.False(state.CommitPreviewTextFontSize()); // 回到起始状态不产生无意义 Undo

        // 再次连续拖动 20 -> 34 -> 52 -> 64，仅提交 1 条 Modify 记录，单次 Undo 完整还原字号与原始锚点
        state.PreviewTextFontSize(34f, activeDpiScale: 1.0, selectionBounds: selection);
        state.PreviewTextFontSize(52f, activeDpiScale: 1.0, selectionBounds: selection);
        state.PreviewTextFontSize(64f, activeDpiScale: 1.0, selectionBounds: selection);
        Assert.True(state.IsPreviewingTextFontSize);
        Assert.True(state.CommitPreviewTextFontSize());
        Assert.False(state.IsPreviewingTextFontSize);

        TextAnnotation committed = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(64f, committed.FontSize);

        Assert.True(state.Undo());
        TextAnnotation undone = Assert.IsType<TextAnnotation>(state.CommittedItems[0]);
        Assert.Equal(20f, undone.FontSize);
        Assert.Equal(originalAnchor, undone.Anchor);

        // 验证只有 1 条 Modify：再按一次 Undo 会直接撤销最初的 Add（清空已提交项）
        Assert.True(state.Undo());
        Assert.Empty(state.CommittedItems);
    }
}
