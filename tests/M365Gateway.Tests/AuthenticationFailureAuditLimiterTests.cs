using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class AuthenticationFailureAuditLimiterTests
{
    [Fact]
    public void Authentication_failure_audit_writes_are_bounded_per_client_and_globally_with_suppression_counts()
    {
        var time = new MutableTimeProvider(new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero));
        var limiter = new AuthenticationFailureAuditLimiter(time);

        for (var i = 0; i < AuthenticationFailureAuditLimiter.PerClientPerMinute; i++)
        {
            Assert.True(limiter.ShouldAudit("198.51.100.1").Emit);
        }
        Assert.False(limiter.ShouldAudit("198.51.100.1").Emit);

        var emitted = AuthenticationFailureAuditLimiter.PerClientPerMinute;
        for (var i = 0; emitted < AuthenticationFailureAuditLimiter.GlobalPerMinute && i < 500; i++)
        {
            if (limiter.ShouldAudit($"198.51.100.{i + 2}").Emit) emitted++;
        }
        Assert.Equal(AuthenticationFailureAuditLimiter.GlobalPerMinute, emitted);
        Assert.False(limiter.ShouldAudit("new-client-at-cap").Emit);
        Assert.False(limiter.ShouldAudit("new-client-at-cap").Emit);

        time.Advance(TimeSpan.FromMinutes(1));
        var next = limiter.ShouldAudit("198.51.100.1");
        Assert.True(next.Emit);
        Assert.Equal(2, next.SuppressedBeforeThisEvent);
        Assert.True(limiter.ShouldAudit("198.51.100.2").Emit);
    }
}
