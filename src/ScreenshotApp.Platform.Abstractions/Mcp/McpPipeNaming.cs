using System.Security.Cryptography;
using System.Text;

namespace ScreenshotApp.Platform.Abstractions.Mcp;

/// <summary>
/// 基于当前 Windows 用户 SID 生成确定性、无多用户碰撞的本地 Named Pipe 名称。
/// </summary>
public static class McpPipeNaming
{
    public const string PipeNamePrefix = "SnapLoom.Mcp.v1.";
    public const int HashHexLength = 24;

    public static string ComputePipeNameForSid(string userSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);

        string normalized = userSid.Trim().ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        string hex = Convert.ToHexString(hash).ToLowerInvariant();
        return PipeNamePrefix + hex[..HashHexLength];
    }
}
