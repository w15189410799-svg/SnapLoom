using System.Globalization;
using ScreenshotApp.Core.Mcp;
using Xunit;

namespace ScreenshotApp.Core.Tests.Mcp;

public sealed class McpCaptureGuardTests
{
    [Fact]
    public void TryBeginRequest_EnforcesSingleConcurrencyLock()
    {
        FakeTimeProvider clock = new(DateTimeOffset.Parse("2026-04-01T12:00:00Z", CultureInfo.InvariantCulture));
        McpCaptureGuard guard = new(clock);

        McpCaptureAcquireResult first = guard.TryBeginRequest("req-1");
        Assert.Equal(McpCaptureAcquireStatus.Allowed, first.Status);
        Assert.True(guard.HasActiveRequest);

        McpCaptureAcquireResult concurrent = guard.TryBeginRequest("req-2");
        Assert.Equal(McpCaptureAcquireStatus.Busy, concurrent.Status);

        guard.CompleteRequest("req-1", McpCaptureCompletionKind.Captured);
        Assert.False(guard.HasActiveRequest);
    }

    [Fact]
    public void CompleteRequest_AppliesThreeSecondNormalCooldownAndTwentySecondRejectionCooldown()
    {
        FakeTimeProvider clock = new(DateTimeOffset.Parse("2026-04-01T12:00:00Z", CultureInfo.InvariantCulture));
        McpCaptureGuard guard = new(clock);

        Assert.Equal(McpCaptureAcquireStatus.Allowed, guard.TryBeginRequest("req-1").Status);
        guard.CompleteRequest("req-1", McpCaptureCompletionKind.Captured);

        McpCaptureAcquireResult duringNormal = guard.TryBeginRequest("req-2");
        Assert.Equal(McpCaptureAcquireStatus.RateLimited, duringNormal.Status);
        Assert.False(duringNormal.IsSilenced);
        Assert.Equal(3, duringNormal.RetryAfterSeconds);

        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(McpCaptureAcquireStatus.Allowed, guard.TryBeginRequest("req-2").Status);

        guard.CompleteRequest("req-2", McpCaptureCompletionKind.UserDeclined);
        McpCaptureAcquireResult duringReject = guard.TryBeginRequest("req-3");
        Assert.Equal(McpCaptureAcquireStatus.RateLimited, duringReject.Status);
        Assert.False(duringReject.IsSilenced);
        Assert.Equal(20, duringReject.RetryAfterSeconds);

        clock.Advance(TimeSpan.FromSeconds(19));
        Assert.Equal(McpCaptureAcquireStatus.RateLimited, guard.TryBeginRequest("req-3").Status);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(McpCaptureAcquireStatus.Allowed, guard.TryBeginRequest("req-3").Status);
    }

    [Fact]
    public void ThreeConsecutiveDeclinesOrTimeouts_TriggerFiveMinuteCircuitBreakerAndManualClearWorks()
    {
        FakeTimeProvider clock = new(DateTimeOffset.Parse("2026-04-01T12:00:00Z", CultureInfo.InvariantCulture));
        McpCaptureGuard guard = new(clock);

        Assert.Equal(McpCaptureAcquireStatus.Allowed, guard.TryBeginRequest("r1").Status);
        guard.CompleteRequest("r1", McpCaptureCompletionKind.UserDeclined);
        clock.Advance(TimeSpan.FromSeconds(20));

        Assert.Equal(McpCaptureAcquireStatus.Allowed, guard.TryBeginRequest("r2").Status);
        guard.CompleteRequest("r2", McpCaptureCompletionKind.Timeout);
        clock.Advance(TimeSpan.FromSeconds(20));

        Assert.Equal(McpCaptureAcquireStatus.Allowed, guard.TryBeginRequest("r3").Status);
        guard.CompleteRequest("r3", McpCaptureCompletionKind.UserDeclined);

        Assert.True(guard.IsSilenced);
        McpCaptureAcquireResult blocked = guard.TryBeginRequest("r4");
        Assert.Equal(McpCaptureAcquireStatus.RateLimited, blocked.Status);
        Assert.True(blocked.IsSilenced);
        Assert.Equal(300, blocked.RetryAfterSeconds);

        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.True(guard.IsSilenced);

        guard.ClearSilence();
        Assert.False(guard.IsSilenced);
        Assert.Equal(McpCaptureAcquireStatus.Allowed, guard.TryBeginRequest("r5").Status);
    }

    [Fact]
    public void ManualSilenceForFiveMinutes_BlocksUntilExpiry()
    {
        FakeTimeProvider clock = new(DateTimeOffset.Parse("2026-04-01T12:00:00Z", CultureInfo.InvariantCulture));
        McpCaptureGuard guard = new(clock);

        guard.SilenceForFiveMinutes();
        Assert.True(guard.IsSilenced);

        McpCaptureAcquireResult during = guard.TryBeginRequest("r1");
        Assert.Equal(McpCaptureAcquireStatus.RateLimited, during.Status);
        Assert.True(during.IsSilenced);

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(guard.IsSilenced);
        Assert.Equal(McpCaptureAcquireStatus.Allowed, guard.TryBeginRequest("r2").Status);
    }

    [Fact]
    public void AuditRingBuffer_KeepsMostRecentTwentyEntriesAndSanitizesInputs()
    {
        FakeTimeProvider clock = new(DateTimeOffset.Parse("2026-04-01T12:00:00Z", CultureInfo.InvariantCulture));
        McpCaptureGuard guard = new(clock);

        for (int i = 1; i <= 25; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            guard.RecordAudit("Cursor\r\nHost", "list_staged_captures", "ok", $"entry-{i}\nline2");
        }

        IReadOnlyList<McpAuditEntry> snapshot = guard.GetAuditSnapshot();
        Assert.Equal(McpCaptureGuard.MaxAuditEntries, snapshot.Count);
        Assert.Equal("entry-25 line2", snapshot[0].Summary);
        Assert.Equal("entry-6 line2", snapshot[^1].Summary);
        Assert.Equal("Cursor Host", snapshot[0].ClientName);

        string longReason = new string('A', 200) + "\r\n\0";
        string sanitized = McpCaptureGuard.SanitizeReason(longReason);
        Assert.Equal(McpCaptureGuard.MaxReasonLength, sanitized.Length);
        Assert.DoesNotContain('\n', sanitized);
        Assert.DoesNotContain('\0', sanitized);
    }

    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc;
        private long _timestampTicks = startUtc.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public override long GetTimestamp() => _timestampTicks;

        public void Advance(TimeSpan delta)
        {
            _utcNow += delta;
            _timestampTicks += delta.Ticks;
        }
    }
}
