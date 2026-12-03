using System.Text;

namespace ScreenshotApp.Core.Mcp;

public enum McpCaptureAcquireStatus
{
    Allowed,
    Busy,
    RateLimited
}

public readonly record struct McpCaptureAcquireResult(
    McpCaptureAcquireStatus Status,
    int RetryAfterSeconds,
    bool IsSilenced);

public enum McpCaptureCompletionKind
{
    Captured,
    UserDeclined,
    UserSilencedFiveMinutes,
    UserCancelled,
    Timeout,
    AbortedWithoutCooldown
}

/// <summary>
/// 纯内存 MCP 调用审计条目（严禁存储图像字节或敏感 OCR 原文）。
/// </summary>
public sealed record McpAuditEntry(
    DateTimeOffset TimestampUtc,
    string ClientName,
    string ToolName,
    string Status,
    string Summary);

/// <summary>
/// request_user_capture 并发互斥、分档冷却、连续拒接熔断静默与最近 20 条纯内存审计环缓冲状态机。
/// 支持 TimeProvider 注入以实现 100% 确定性单元测试。
/// </summary>
public sealed class McpCaptureGuard
{
    public static readonly TimeSpan NormalCooldown = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan RejectionCooldown = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan CircuitBreakerSilenceDuration = TimeSpan.FromMinutes(5);

    public const int CircuitBreakerFailureThreshold = 3;
    public const int MaxAuditEntries = 20;
    public const int MaxReasonLength = 120;
    public const int MaxClientNameLength = 64;
    public const int MaxAuditSummaryLength = 160;

    private readonly TimeProvider _timeProvider;
    private readonly object _syncRoot = new();
    private readonly McpAuditEntry[] _auditRing = new McpAuditEntry[MaxAuditEntries];

    private string? _activeRequestId;
    private long _cooldownStartTimestamp;
    private TimeSpan _cooldownDuration;
    private long _silenceStartTimestamp;
    private TimeSpan _silenceDuration;
    private int _consecutiveRejections;
    private int _auditHead;
    private int _auditCount;

    public McpCaptureGuard(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool HasActiveRequest
    {
        get
        {
            lock (_syncRoot)
            {
                return _activeRequestId is not null;
            }
        }
    }

    public string? ActiveRequestId
    {
        get
        {
            lock (_syncRoot)
            {
                return _activeRequestId;
            }
        }
    }

    public bool IsSilenced => GetRemainingSilence() > TimeSpan.Zero;

    public int ConsecutiveRejections
    {
        get
        {
            lock (_syncRoot)
            {
                return _consecutiveRejections;
            }
        }
    }

    public TimeSpan GetRemainingSilence()
    {
        long now = _timeProvider.GetTimestamp();
        lock (_syncRoot)
        {
            return ComputeRemainingLocked(_silenceStartTimestamp, _silenceDuration, now);
        }
    }

    public TimeSpan GetRemainingCooldown()
    {
        long now = _timeProvider.GetTimestamp();
        lock (_syncRoot)
        {
            return ComputeRemainingLocked(_cooldownStartTimestamp, _cooldownDuration, now);
        }
    }

    public McpCaptureAcquireResult TryBeginRequest(string requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);

        long now = _timeProvider.GetTimestamp();
        lock (_syncRoot)
        {
            if (_activeRequestId is not null)
            {
                return new McpCaptureAcquireResult(McpCaptureAcquireStatus.Busy, RetryAfterSeconds: 0, IsSilenced: false);
            }

            TimeSpan remainingSilence = ComputeRemainingLocked(_silenceStartTimestamp, _silenceDuration, now);
            if (remainingSilence > TimeSpan.Zero)
            {
                return new McpCaptureAcquireResult(
                    McpCaptureAcquireStatus.RateLimited,
                    RetryAfterSeconds: CeilSeconds(remainingSilence),
                    IsSilenced: true);
            }

            TimeSpan remainingCooldown = ComputeRemainingLocked(_cooldownStartTimestamp, _cooldownDuration, now);
            if (remainingCooldown > TimeSpan.Zero)
            {
                return new McpCaptureAcquireResult(
                    McpCaptureAcquireStatus.RateLimited,
                    RetryAfterSeconds: CeilSeconds(remainingCooldown),
                    IsSilenced: false);
            }

            _activeRequestId = requestId;
            return new McpCaptureAcquireResult(McpCaptureAcquireStatus.Allowed, RetryAfterSeconds: 0, IsSilenced: false);
        }
    }

    public void CompleteRequest(string requestId, McpCaptureCompletionKind completion)
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        long now = _timeProvider.GetTimestamp();
        lock (_syncRoot)
        {
            if (!string.Equals(_activeRequestId, requestId, StringComparison.Ordinal))
            {
                return;
            }

            _activeRequestId = null;

            switch (completion)
            {
                case McpCaptureCompletionKind.Captured:
                    _consecutiveRejections = 0;
                    _cooldownStartTimestamp = now;
                    _cooldownDuration = NormalCooldown;
                    break;

                case McpCaptureCompletionKind.UserCancelled:
                    _cooldownStartTimestamp = now;
                    _cooldownDuration = NormalCooldown;
                    break;

                case McpCaptureCompletionKind.UserDeclined:
                case McpCaptureCompletionKind.Timeout:
                    _consecutiveRejections++;
                    if (_consecutiveRejections >= CircuitBreakerFailureThreshold)
                    {
                        _consecutiveRejections = 0;
                        _silenceStartTimestamp = now;
                        _silenceDuration = CircuitBreakerSilenceDuration;
                        _cooldownDuration = TimeSpan.Zero;
                    }
                    else
                    {
                        _cooldownStartTimestamp = now;
                        _cooldownDuration = RejectionCooldown;
                    }

                    break;

                case McpCaptureCompletionKind.UserSilencedFiveMinutes:
                    _consecutiveRejections = 0;
                    _silenceStartTimestamp = now;
                    _silenceDuration = CircuitBreakerSilenceDuration;
                    _cooldownDuration = TimeSpan.Zero;
                    break;

                case McpCaptureCompletionKind.AbortedWithoutCooldown:
                    break;
            }
        }
    }

    public void SilenceForFiveMinutes()
    {
        SilenceFor(CircuitBreakerSilenceDuration);
    }

    public void SilenceFor(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        long now = _timeProvider.GetTimestamp();
        lock (_syncRoot)
        {
            _consecutiveRejections = 0;
            _silenceStartTimestamp = now;
            _silenceDuration = duration;
            _cooldownDuration = TimeSpan.Zero;
        }
    }

    public void ClearSilence()
    {
        lock (_syncRoot)
        {
            _consecutiveRejections = 0;
            _silenceDuration = TimeSpan.Zero;
            _cooldownDuration = TimeSpan.Zero;
        }
    }

    public void ClearAudit()
    {
        lock (_syncRoot)
        {
            Array.Clear(_auditRing);
            _auditHead = 0;
            _auditCount = 0;
        }
    }

    public void RecordAudit(string? clientName, string toolName, string status, string? summary)
    {
        McpAuditEntry entry = new(
            TimestampUtc: _timeProvider.GetUtcNow(),
            ClientName: SanitizeClientName(clientName),
            ToolName: SanitizeSingleLine(toolName, 48),
            Status: SanitizeSingleLine(status, 32),
            Summary: SanitizeSingleLine(summary, MaxAuditSummaryLength));

        lock (_syncRoot)
        {
            _auditRing[_auditHead] = entry;
            _auditHead = (_auditHead + 1) % MaxAuditEntries;
            if (_auditCount < MaxAuditEntries)
            {
                _auditCount++;
            }
        }
    }

    /// <summary>
    /// 返回最近最多 20 条纯内存审计记录（按时间倒序，索引 0 为最新）。
    /// </summary>
    public IReadOnlyList<McpAuditEntry> GetAuditSnapshot()
    {
        lock (_syncRoot)
        {
            if (_auditCount == 0)
            {
                return [];
            }

            McpAuditEntry[] result = new McpAuditEntry[_auditCount];
            for (int i = 0; i < _auditCount; i++)
            {
                int index = (_auditHead - 1 - i + MaxAuditEntries) % MaxAuditEntries;
                result[i] = _auditRing[index];
            }

            return result;
        }
    }

    public static string SanitizeReason(string? rawReason)
    {
        return SanitizeSingleLine(rawReason, MaxReasonLength);
    }

    public static string SanitizeClientName(string? rawClientName)
    {
        string sanitized = SanitizeSingleLine(rawClientName, MaxClientNameLength);
        return string.IsNullOrEmpty(sanitized) ? "MCP Client" : sanitized;
    }

    public static string SanitizeSingleLine(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || maxLength <= 0)
        {
            return string.Empty;
        }

        StringBuilder sb = new(Math.Min(value.Length, maxLength));
        bool lastWasSpace = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsControl(c))
            {
                if ((c == '\r' || c == '\n' || c == '\t') && sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            sb.Append(c);
            lastWasSpace = false;
        }

        string trimmed = sb.ToString().Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        int cut = maxLength;
        if (cut > 0 && char.IsHighSurrogate(trimmed[cut - 1]))
        {
            cut--;
        }

        return trimmed[..cut].TrimEnd();
    }

    private TimeSpan ComputeRemainingLocked(long startTimestamp, TimeSpan duration, long nowTimestamp)
    {
        if (duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        TimeSpan elapsed = _timeProvider.GetElapsedTime(startTimestamp, nowTimestamp);
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        TimeSpan remaining = duration - elapsed;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private static int CeilSeconds(TimeSpan remaining)
    {
        return Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
    }
}
