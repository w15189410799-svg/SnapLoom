using ScreenshotApp.Core.Imaging;

namespace ScreenshotApp.App.Windows.Mcp;

public enum McpCapturePromptDecision
{
    Accepted,
    Declined,
    SilencedFiveMinutes,
    Cancelled,
    TimedOut
}

public sealed record McpCapturePromptRequest(
    string RequestId,
    string ClientName,
    string Reason,
    int TimeoutSeconds);

public enum McpInteractiveCaptureStatus
{
    Captured,
    Cancelled,
    Busy,
    TimedOut
}

public sealed record McpInteractiveCaptureOutcome(
    McpInteractiveCaptureStatus Status,
    CapturedImage? Image = null,
    string SourceWindowTitle = "",
    int RedactionCount = 0,
    string SourceProcessName = "");

public sealed record McpStagedCaptureExtraMetadata(
    string SourceWindow,
    int RedactionCount)
{
    public static readonly McpStagedCaptureExtraMetadata Empty = new(string.Empty, 0);

    public bool Redacted => RedactionCount > 0;
}
