using ScreenshotApp.Core.Annotations;
using ScreenshotApp.Core.Imaging;
using ScreenshotApp.Core.Ocr;
using ScreenshotApp.Platform.Abstractions.Primitives;
using ScreenshotApp.Platform.Abstractions.Services;
using Xunit;

namespace ScreenshotApp.Core.Tests.Annotations;

public sealed class AutoRedactionSessionAndRendererTests
{
    [Fact]
    public void HitTestAutoRedactedMosaicIndex_SkipsManualMosaicsAndReturnsTopmostAutoRedactedBlock()
    {
        AnnotationSessionState state = new();

        MosaicRectAnnotation manualBottom = new(new PixelRect(100, 100, 120, 40), 12);
        MosaicRectAnnotation autoLower = new(
            new PixelRect(100, 100, 120, 40),
            12,
            IsAutoRedacted: true,
            AutoRedactionLabel: "邮箱");
        MosaicRectAnnotation autoTop = new(
            new PixelRect(140, 110, 80, 30),
            12,
            IsAutoRedacted: true,
            AutoRedactionLabel: "密钥");
        MosaicRectAnnotation manualTop = new(new PixelRect(140, 110, 80, 30), 12);

        Assert.False(manualBottom.IsAutoRedacted);
        Assert.Null(manualBottom.AutoRedactionLabel);

        Assert.Equal(4, state.AddCommittedBatch([manualBottom, autoLower, autoTop, manualTop]));
        Assert.True(state.HasAnyAutoRedactedMosaic);

        // 重叠区域 (160, 120) 跳过最顶层手动马赛克(index 3)，命中更上层的自动脱敏块 autoTop(index 2)
        Assert.Equal(2, state.HitTestAutoRedactedMosaicIndex(160, 120));

        // 仅覆盖 autoLower 与 manualBottom 的区域 (110, 110) 命中 autoLower(index 1)
        Assert.Equal(1, state.HitTestAutoRedactedMosaicIndex(110, 110));

        // 仅手动马赛克或空白区域返回 -1
        Assert.Equal(-1, state.HitTestAutoRedactedMosaicIndex(50, 50));

        // 严格守卫：SelectTool 依然跳过马赛克（SupportsActiveEdit 不可破坏）
        Assert.False(AnnotationEditMath.SupportsActiveEdit(autoTop));
        Assert.False(AnnotationEditMath.SupportsActiveEdit(manualTop));
        Assert.False(state.HitTestForSelectTool(160, 120, new PixelRect(0, 0, 500, 500)).IsHit);
    }

    [Fact]
    public void TryRemoveAutoRedactedMosaicAt_InterleavesCleanlyWithAddBatchUndoAndRedoInPlace()
    {
        AnnotationSessionState state = new();
        PixelRect selection = new(0, 0, 800, 600);

        // 先放一个矢量矩形 (index 0)
        state.SelectTool(AnnotationTool.Rectangle);
        Assert.True(state.BeginStroke(20, 20, selection));
        Assert.True(state.UpdateStroke(80, 80, selection));
        Assert.True(state.CommitStroke());
        state.DeactivateTool();

        MosaicRectAnnotation autoKey = new(new PixelRect(100, 100, 140, 24), 12, IsAutoRedacted: true, AutoRedactionLabel: "密钥");
        MosaicRectAnnotation autoEmail = new(new PixelRect(100, 140, 160, 24), 12, IsAutoRedacted: true, AutoRedactionLabel: "邮箱");
        MosaicRectAnnotation autoPhone = new(new PixelRect(100, 180, 120, 24), 12, IsAutoRedacted: true, AutoRedactionLabel: "手机号");
        MosaicRectAnnotation manualMosaic = new(new PixelRect(300, 100, 100, 24), 12);

        Assert.Equal(3, state.AddCommittedBatch([autoKey, autoEmail, autoPhone]));
        Assert.Equal(1, state.AddCommittedBatch([manualMosaic]));
        Assert.Equal(5, state.CommittedItems.Count);

        // 非自动脱敏块、越界索引均安全拒绝且不污染撤销栈
        Assert.False(state.TryRemoveAutoRedactedMosaicAt(0));
        Assert.False(state.TryRemoveAutoRedactedMosaicAt(4));
        Assert.False(state.TryRemoveAutoRedactedMosaicAt(-1));
        Assert.False(state.TryRemoveAutoRedactedMosaicAt(99));
        Assert.Equal(5, state.CommittedItems.Count);

        // 原位删除中间的 autoEmail (index 2)
        Assert.True(state.TryRemoveAutoRedactedMosaicAt(2));
        Assert.Equal(4, state.CommittedItems.Count);
        Assert.Equal(autoKey, state.CommittedItems[1]);
        Assert.Equal(autoPhone, state.CommittedItems[2]);
        Assert.Equal(manualMosaic, state.CommittedItems[3]);
        Assert.False(state.CanRedo);

        // 第 1 次 Undo：原位恢复被删单块 autoEmail 到 index 2
        Assert.True(state.Undo());
        Assert.Equal(5, state.CommittedItems.Count);
        Assert.Equal(autoKey, state.CommittedItems[1]);
        Assert.Equal(autoEmail, state.CommittedItems[2]);
        Assert.Equal(autoPhone, state.CommittedItems[3]);
        Assert.True(state.CanRedo);

        // 第 2 次 Undo：撤回 manualMosaic 批处理；第 3 次 Undo：整体撤回 3 块 AddBatch
        Assert.True(state.Undo());
        Assert.Equal(4, state.CommittedItems.Count);
        Assert.True(state.Undo());
        Assert.Single(state.CommittedItems);
        Assert.IsType<RectangleAnnotation>(state.CommittedItems[0]);
        Assert.False(state.HasAnyAutoRedactedMosaic);

        // 连续 3 次 Redo：先还原 3 块 AddBatch，再还原 manualMosaic，最后再次原位删除 autoEmail
        Assert.True(state.Redo());
        Assert.Equal(4, state.CommittedItems.Count);
        Assert.True(state.Redo());
        Assert.Equal(5, state.CommittedItems.Count);
        Assert.True(state.Redo());
        Assert.Equal(4, state.CommittedItems.Count);
        Assert.Equal(autoKey, state.CommittedItems[1]);
        Assert.Equal(autoPhone, state.CommittedItems[2]);
        Assert.Equal(manualMosaic, state.CommittedItems[3]);
    }

    [Fact]
    public void AnnotationRenderer_AlwaysBakesAutoRedactedMosaics_IncludingNegativeCoordinates()
    {
        // 负坐标副屏选区：(-400, -200, 48, 24)，左半区红色(220,20,20)、右半区蓝色(20,20,220)
        PixelRect sourceBounds = new(-400, -200, 48, 24);
        byte[] pixels = new byte[48 * 24 * 4];
        for (int y = 0; y < 24; y++)
        {
            for (int x = 0; x < 48; x++)
            {
                int idx = ((y * 48) + x) * 4;
                bool isLeftHalf = x < 24;
                pixels[idx] = isLeftHalf ? (byte)20 : (byte)220;     // B
                pixels[idx + 1] = 20;                                // G
                pixels[idx + 2] = isLeftHalf ? (byte)220 : (byte)20; // R
                pixels[idx + 3] = 255;                               // A
            }
        }

        CapturedImage source = new(sourceBounds, 48, 24, 48 * 4, pixels);

        // 跨越中线 x=24 的自动脱敏马赛克块（blockSize=16，使中线格同时采样红蓝形成紫色均值，确保 100% 发生像素打码）
        MosaicRectAnnotation autoMosaic = new(
            new PixelRect(-384, -200, 16, 24),
            BlockSize: 16,
            IsAutoRedacted: true,
            AutoRedactionLabel: "密钥");

        CapturedImage rendered = AnnotationRenderer.Render(source, [autoMosaic]);
        ReadOnlySpan<byte> outPixels = rendered.GetPixelBytes();

        // 格 [16..32) 在选区内横跨红(16..24)与蓝(24..32)，平均颜色应为约 R=120, G=20, B=120（与原图显著不同）
        int sampleInside = ((12 * 48) + 20) * 4;
        Assert.InRange(outPixels[sampleInside], 100, 140);     // B
        Assert.InRange(outPixels[sampleInside + 2], 100, 140); // R

        // 马赛克区域外的像素必须 1:1 保持原底图红/蓝（无任何额外交互边框残留）
        int sampleOutsideLeft = ((12 * 48) + 4) * 4;
        Assert.Equal(20, outPixels[sampleOutsideLeft]);
        Assert.Equal(220, outPixels[sampleOutsideLeft + 2]);

        int sampleOutsideRight = ((12 * 48) + 40) * 4;
        Assert.Equal(220, outPixels[sampleOutsideRight]);
        Assert.Equal(20, outPixels[sampleOutsideRight + 2]);
    }

    [Fact]
    public void SensitiveRedactionPlan_CarriesLabeledRegionsWithoutLeakingRawSecrets()
    {
        string syntheticApiKeyLine = "API_KEY=" + "sk-proj-" + "1234567890abcdefghijklmnop";
        OcrRecognitionResult ocr = OcrRecognitionResult.Success(
            "en-US",
            [
                new OcrLine(
                    syntheticApiKeyLine,
                    [new OcrWord(syntheticApiKeyLine, new PixelRect(10, 10, 320, 20))],
                    new PixelRect(10, 10, 320, 20)),
                new OcrLine(
                    "contact: user@example.com",
                    [
                        new OcrWord("contact:", new PixelRect(10, 50, 70, 20)),
                        new OcrWord("user@example.com", new PixelRect(90, 50, 160, 20))
                    ],
                    new PixelRect(10, 50, 240, 20))
            ]);

        PixelRect selection = new(200, 100, 400, 200);
        SensitiveRedactionPlan plan = SensitiveRedactionDetector.Detect(ocr, selection);

        Assert.Equal(2, plan.Regions.Count);
        Assert.Equal(2, plan.LabeledRegions.Count);
        Assert.Equal(plan.Regions[0], plan.LabeledRegions[0].Bounds);
        Assert.Equal(SensitiveDataCategory.ApiKeyOrToken, plan.LabeledRegions[0].PrimaryCategory);
        Assert.Equal("密钥", plan.LabeledRegions[0].DisplayLabel);

        Assert.Equal(plan.Regions[1], plan.LabeledRegions[1].Bounds);
        Assert.Equal(SensitiveDataCategory.Email, plan.LabeledRegions[1].PrimaryCategory);
        Assert.Equal("邮箱", plan.LabeledRegions[1].DisplayLabel);

        Assert.Equal(
            "邮箱 · 单击取消 · Alt 透视",
            SensitiveRedactionSummaryFormatter.FormatAutoRedactionHoverHint(plan.LabeledRegions[1].DisplayLabel));
        Assert.Equal(
            "敏感信息 · 单击取消 · Alt 透视",
            SensitiveRedactionSummaryFormatter.FormatAutoRedactionHoverHint(null));
    }
}
