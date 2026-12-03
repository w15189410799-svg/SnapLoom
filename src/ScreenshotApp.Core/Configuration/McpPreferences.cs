namespace ScreenshotApp.Core.Configuration;

/// <summary>
/// 轻量本地 MCP 桥接偏好设置（双层默认全关闭，确保默认未启用时 0 管道、0 后台线程、0.00 MB 常驻增量）。
/// </summary>
public sealed record McpPreferences
{
    public const int DefaultCaptureTimeoutSecondsValue = 60;
    public const int MinCaptureTimeoutSeconds = 15;
    public const int MaxCaptureTimeoutSeconds = 120;

    public bool Enabled { get; init; }

    public bool AllowCaptureRequests { get; init; }

    public int DefaultCaptureTimeoutSeconds { get; init; } = DefaultCaptureTimeoutSecondsValue;

    public McpPreferences Normalize()
    {
        return new McpPreferences
        {
            Enabled = Enabled,
            AllowCaptureRequests = AllowCaptureRequests,
            DefaultCaptureTimeoutSeconds = Math.Clamp(
                DefaultCaptureTimeoutSeconds,
                MinCaptureTimeoutSeconds,
                MaxCaptureTimeoutSeconds)
        };
    }
}
