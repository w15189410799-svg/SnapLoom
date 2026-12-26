using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 截图浮窗主工具条逻辑分组。
/// </summary>
public enum OverlayToolbarGroup
{
    Annotation,
    Action
}

/// <summary>
/// 截图浮窗主工具条 24 项稳定唯一标识（与持久化配置解耦于 UI 控件名）。
/// </summary>
[JsonConverter(typeof(LenientOverlayToolbarItemIdJsonConverter))]
public enum OverlayToolbarItemId
{
    // 标注工具组（13 项）
    Select,
    Shape,
    Line,
    Pen,
    Highlighter,
    Mosaic,
    Text,
    Eraser,
    StepCounter,
    Spotlight,
    Loupe,
    Undo,
    Redo,

    // 输出与功能动作组（11 项）
    SmartRedact,
    ExtractText,
    ScrollingCapture,
    Recording,
    Pin,
    Beautify,
    Save,
    QuickSave,
    Enqueue,
    Cancel,
    Copy
}

/// <summary>
/// 截图浮窗工具栏单项静态元数据。
/// </summary>
public sealed record OverlayToolbarItemDescriptor(
    OverlayToolbarItemId Id,
    OverlayToolbarGroup Group,
    string DisplayName,
    string ShortcutHint,
    bool IsRequired = false);

/// <summary>
/// 截图浮窗工具栏 24 项权威目录（标注工具 13 项 + 输出与功能动作 11 项）。
/// </summary>
public static class OverlayToolbarCatalog
{
    internal const OverlayToolbarItemId UnknownItemSentinel = (OverlayToolbarItemId)(-1);

    private static readonly OverlayToolbarItemDescriptor[] AnnotationDescriptors =
    [
        new(OverlayToolbarItemId.Select, OverlayToolbarGroup.Annotation, "选择 / 编辑标注", "V"),
        new(OverlayToolbarItemId.Shape, OverlayToolbarGroup.Annotation, "图形标注", "1"),
        new(OverlayToolbarItemId.Line, OverlayToolbarGroup.Annotation, "线条 / 箭头", "2"),
        new(OverlayToolbarItemId.Pen, OverlayToolbarGroup.Annotation, "画笔标注", "3"),
        new(OverlayToolbarItemId.Highlighter, OverlayToolbarGroup.Annotation, "记号笔", "4"),
        new(OverlayToolbarItemId.Mosaic, OverlayToolbarGroup.Annotation, "马赛克", "5"),
        new(OverlayToolbarItemId.Text, OverlayToolbarGroup.Annotation, "文字标注", "6"),
        new(OverlayToolbarItemId.Eraser, OverlayToolbarGroup.Annotation, "橡皮擦", "7"),
        new(OverlayToolbarItemId.StepCounter, OverlayToolbarGroup.Annotation, "步骤序号", "8"),
        new(OverlayToolbarItemId.Spotlight, OverlayToolbarGroup.Annotation, "聚光灯", "9"),
        new(OverlayToolbarItemId.Loupe, OverlayToolbarGroup.Annotation, "放大镜", "0"),
        new(OverlayToolbarItemId.Undo, OverlayToolbarGroup.Annotation, "撤销标注", "Ctrl+Z"),
        new(OverlayToolbarItemId.Redo, OverlayToolbarGroup.Annotation, "重做标注", "Ctrl+Y")
    ];

    private static readonly OverlayToolbarItemDescriptor[] ActionDescriptors =
    [
        new(OverlayToolbarItemId.SmartRedact, OverlayToolbarGroup.Action, "智能脱敏", "M"),
        new(OverlayToolbarItemId.ExtractText, OverlayToolbarGroup.Action, "提取文字 (OCR)", "O"),
        new(OverlayToolbarItemId.ScrollingCapture, OverlayToolbarGroup.Action, "滚动长截图", "L"),
        new(OverlayToolbarItemId.Recording, OverlayToolbarGroup.Action, "区域录屏", "R"),
        new(OverlayToolbarItemId.Pin, OverlayToolbarGroup.Action, "原位贴图", "F3"),
        new(OverlayToolbarItemId.Beautify, OverlayToolbarGroup.Action, "美化出片", "B"),
        new(OverlayToolbarItemId.Save, OverlayToolbarGroup.Action, "保存图像", "Ctrl+S"),
        new(OverlayToolbarItemId.QuickSave, OverlayToolbarGroup.Action, "快速保存", "Ctrl+Shift+S"),
        new(OverlayToolbarItemId.Enqueue, OverlayToolbarGroup.Action, "加入连拍队列", "Space"),
        new(OverlayToolbarItemId.Cancel, OverlayToolbarGroup.Action, "取消截屏", "Esc"),
        new(OverlayToolbarItemId.Copy, OverlayToolbarGroup.Action, "复制到剪贴板", "Enter", IsRequired: true)
    ];

    private static readonly OverlayToolbarItemDescriptor[] AllDescriptors =
        [.. AnnotationDescriptors, .. ActionDescriptors];

    private static readonly Dictionary<OverlayToolbarItemId, OverlayToolbarItemDescriptor> ById =
        AllDescriptors.ToDictionary(static d => d.Id);

    public static IReadOnlyList<OverlayToolbarItemDescriptor> AllItems => AllDescriptors;

    public static IReadOnlyList<OverlayToolbarItemDescriptor> AnnotationItems => AnnotationDescriptors;

    public static IReadOnlyList<OverlayToolbarItemDescriptor> ActionItems => ActionDescriptors;

    public static IReadOnlyList<OverlayToolbarItemDescriptor> GetGroupDescriptors(OverlayToolbarGroup group)
    {
        return group switch
        {
            OverlayToolbarGroup.Annotation => AnnotationDescriptors,
            OverlayToolbarGroup.Action => ActionDescriptors,
            _ => []
        };
    }

    public static bool TryGetDescriptor(OverlayToolbarItemId id, out OverlayToolbarItemDescriptor descriptor)
    {
        return ById.TryGetValue(id, out descriptor!);
    }

    public static OverlayToolbarItemDescriptor GetDescriptor(OverlayToolbarItemId id)
    {
        if (ById.TryGetValue(id, out OverlayToolbarItemDescriptor? descriptor))
        {
            return descriptor;
        }

        throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown overlay toolbar item id.");
    }

    public static bool IsRequired(OverlayToolbarItemId id)
    {
        return ById.TryGetValue(id, out OverlayToolbarItemDescriptor? descriptor) && descriptor.IsRequired;
    }
}

/// <summary>
/// 宽容反序列化器：手改或未来版本新增未知字符串/数字 ID 时不中断整份 config.json 读取，
/// 转为未定义哨兵值交由 <see cref="OverlayToolbarPreferences.Normalize"/> 安全过滤。
/// </summary>
internal sealed class LenientOverlayToolbarItemIdJsonConverter : JsonConverter<OverlayToolbarItemId>
{
    public override OverlayToolbarItemId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string? text = reader.GetString();
            if (!string.IsNullOrWhiteSpace(text) &&
                Enum.TryParse(text.Trim(), ignoreCase: true, out OverlayToolbarItemId parsed) &&
                Enum.IsDefined(parsed))
            {
                return parsed;
            }

            return OverlayToolbarCatalog.UnknownItemSentinel;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int numeric))
        {
            OverlayToolbarItemId candidate = (OverlayToolbarItemId)numeric;
            return Enum.IsDefined(candidate) ? candidate : OverlayToolbarCatalog.UnknownItemSentinel;
        }

        reader.Skip();
        return OverlayToolbarCatalog.UnknownItemSentinel;
    }

    public override void Write(Utf8JsonWriter writer, OverlayToolbarItemId value, JsonSerializerOptions options)
    {
        if (Enum.IsDefined(value))
        {
            writer.WriteStringValue(value.ToString());
            return;
        }

        writer.WriteNumberValue((int)value);
    }
}
