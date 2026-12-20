using M365Gateway.Infrastructure.Providers;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Per-connection circuit breaker for Microsoft Graph outages (AGW-PERF-005). A connection opens only after consecutive
/// outage failures, refuses calls while open, admits one probe when the open period ends, and never lets a stale or
/// neutral result change the state.
/// </summary>
[Trait("Category", "Unit")]
public sealed class GraphCircuitBreakerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan OpenFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProbeLease = TimeSpan.FromSeconds(60);

    private static (GraphCircuitBreaker Breaker, MutableTimeProvider Clock) Create(int threshold = 3)
    {
        var clock = new MutableTimeProvider(Start);
        return (new GraphCircuitBreaker(clock, new GraphCircuitBreakerOptions(threshold, OpenFor, ProbeLease)), clock);
    }

    /// <summary>Admits one call and reports an outage failure for it.</summary>
    private static void Fail(GraphCircuitBreaker breaker, string connection)
    {
        using var permit = breaker.TryAcquire(connection);
        Assert.True(permit.Allowed);
        permit.RecordOutageFailure();
    }

    [Fact]
    public void A_healthy_connection_is_always_admitted_and_never_opens()
    {
        var (breaker, _) = Create();

        for (var i = 0; i < 500; i++)
        {
            using var permit = breaker.TryAcquire("conn-healthy");
            Assert.True(permit.Allowed);
            permit.RecordSuccess();
        }
    }

    [Fact]
    public void Failures_below_the_threshold_keep_the_circuit_closed()
    {
        var (breaker, _) = Create(threshold: 3);

        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");

        Assert.True(breaker.TryAcquire("conn-a").Allowed);
    }

    [Fact]
    public void A_success_resets_the_consecutive_failure_count()
    {
        var (breaker, _) = Create(threshold: 3);
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        using (var ok = breaker.TryAcquire("conn-a")) ok.RecordSuccess();

        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");

        Assert.True(breaker.TryAcquire("conn-a").Allowed);
    }

    [Fact]
    public void Reaching_the_threshold_opens_only_that_connection()
    {
        var (breaker, _) = Create(threshold: 3);
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");

        var refused = breaker.TryAcquire("conn-a");

        Assert.False(refused.Allowed);
        Assert.Equal(30, refused.RetryAfterSeconds);
        Assert.True(breaker.TryAcquire("conn-b").Allowed);
    }

    [Fact]
    public void An_open_circuit_reports_the_remaining_time_and_admits_one_probe_after_the_period()
    {
        var (breaker, clock) = Create(threshold: 3);
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");

        clock.Advance(TimeSpan.FromSeconds(10));
        var midway = breaker.TryAcquire("conn-a");
        Assert.False(midway.Allowed);
        Assert.Equal(20, midway.RetryAfterSeconds);

        clock.Advance(TimeSpan.FromSeconds(21));
        var probe = breaker.TryAcquire("conn-a");
        Assert.True(probe.Allowed);

        var concurrent = breaker.TryAcquire("conn-a");
        Assert.False(concurrent.Allowed);
        probe.Dispose();
    }

    [Fact]
    public void A_successful_probe_closes_the_circuit_and_clears_the_count()
    {
        var (breaker, clock) = Create(threshold: 3);
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        clock.Advance(OpenFor + TimeSpan.FromSeconds(1));
        using (var probe = breaker.TryAcquire("conn-a")) probe.RecordSuccess();

        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");

        Assert.True(breaker.TryAcquire("conn-a").Allowed);
    }

    [Fact]
    public void A_failed_probe_reopens_for_a_full_period()
    {
        var (breaker, clock) = Create(threshold: 3);
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        clock.Advance(OpenFor + TimeSpan.FromSeconds(1));
        using (var probe = breaker.TryAcquire("conn-a")) probe.RecordOutageFailure();

        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.False(breaker.TryAcquire("conn-a").Allowed);

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(breaker.TryAcquire("conn-a").Allowed);
    }

    [Fact]
    public void A_probe_that_ends_without_a_verdict_lets_the_next_call_probe_at_once()
    {
        var (breaker, clock) = Create(threshold: 3);
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        clock.Advance(OpenFor + TimeSpan.FromSeconds(1));
        using (var probe = breaker.TryAcquire("conn-a")) Assert.True(probe.Allowed);

        Assert.True(breaker.TryAcquire("conn-a").Allowed);
    }

    [Fact]
    public void A_probe_whose_lease_runs_out_does_not_block_the_connection_forever()
    {
        var (breaker, clock) = Create(threshold: 3);
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        clock.Advance(OpenFor + TimeSpan.FromSeconds(1));
        var abandoned = breaker.TryAcquire("conn-a");
        Assert.True(abandoned.Allowed);

        clock.Advance(ProbeLease + TimeSpan.FromSeconds(1));

        Assert.True(breaker.TryAcquire("conn-a").Allowed);
        abandoned.Dispose();
    }

    [Fact]
    public void A_result_from_before_the_circuit_opened_cannot_close_it()
    {
        var (breaker, _) = Create(threshold: 3);
        var stale = breaker.TryAcquire("conn-a");
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");
        Fail(breaker, "conn-a");

        stale.RecordSuccess();

        Assert.False(breaker.TryAcquire("conn-a").Allowed);
    }

    [Fact]
    public void Throttling_and_cancelled_calls_are_neutral_and_never_count_as_an_outage()
    {
        var (breaker, _) = Create(threshold: 3);

        for (var i = 0; i < 5; i++)
        {
            using var permit = breaker.TryAcquire("conn-a");
            Assert.True(permit.Allowed);
            // Neither RecordSuccess nor RecordOutageFailure: the permit is simply disposed.
        }

        Assert.True(breaker.TryAcquire("conn-a").Allowed);
    }

    [Fact]
    public void Only_transient_outage_codes_are_outages()
    {
        Assert.True(GraphCircuitBreaker.IsOutageCode("provider_unavailable"));
        Assert.True(GraphCircuitBreaker.IsOutageCode("provider_timeout"));
        Assert.False(GraphCircuitBreaker.IsOutageCode("throttled"));
        Assert.False(GraphCircuitBreaker.IsOutageCode("permission_denied"));
        Assert.False(GraphCircuitBreaker.IsOutageCode("not_found"));
    }
}
