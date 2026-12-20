using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Lifecycle;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Graceful shutdown (AGW-FND-003). Once shutdown starts, new tool calls are refused and audited. In-flight calls get a
/// bounded drain. A call still running at the deadline is cancelled, and an approved write it was running ends
/// Indeterminate and is never executed again. An approval left Consumed by a crash is marked Indeterminate at startup.
/// </summary>
[Trait("Category", "Security")]
public sealed class GracefulShutdownTests
{
    private const string MockTenant = "11111111-1111-1111-1111-111111111111";
    private const string SendEmailTool = "m365_send_email";
    private const string ProfileTool = "m365_user_profile";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Coordinator_refuses_new_calls_once_draining_and_waits_for_calls_in_flight()
    {
        using var coordinator = new GatewayShutdownCoordinator();
        using var call = coordinator.TryBeginCall();
        Assert.NotNull(call);
        Assert.Equal(1, coordinator.InFlightCalls);

        coordinator.BeginDrain();

        Assert.True(coordinator.IsDraining);
        Assert.Null(coordinator.TryBeginCall());
        Assert.False(await coordinator.WaitForIdleAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None));
        call!.Dispose();
        call.Dispose();
        Assert.True(await coordinator.WaitForIdleAsync(TimeSpan.FromSeconds(2), CancellationToken.None));
        Assert.Equal(0, coordinator.InFlightCalls);
    }

    [Fact]
    public void Force_stop_cancels_the_token_of_every_call_still_in_flight()
    {
        using var coordinator = new GatewayShutdownCoordinator();
        using var first = coordinator.TryBeginCall();
        using var second = coordinator.TryBeginCall();
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.False(first.ForcedStop.IsCancellationRequested);

        coordinator.ForceStop();

        Assert.True(coordinator.IsDraining);
        Assert.True(first.ForcedStop.IsCancellationRequested);
        Assert.True(second.ForcedStop.IsCancellationRequested);
    }

    [Fact]
    public async Task Waiting_for_idle_reports_false_at_the_budget_and_does_not_cancel_the_call()
    {
        using var coordinator = new GatewayShutdownCoordinator();
        using var call = coordinator.TryBeginCall();
        Assert.NotNull(call);
        coordinator.BeginDrain();
        var started = DateTime.UtcNow;

        Assert.False(await coordinator.WaitForIdleAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None));

        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(250));
        Assert.False(call.ForcedStop.IsCancellationRequested);
    }

    [Fact]
    public async Task Stopping_the_application_starts_the_drain_before_any_hosted_service_stops()
    {
        var coordinator = new GatewayShutdownCoordinator();
        using var lifetime = new ManualLifetime();
        var service = new GatewayShutdownService(coordinator, lifetime, Options.Create(new GatewaySettings()), NullLogger<GatewayShutdownService>.Instance);
        await service.StartAsync(CancellationToken.None);

        Assert.False(coordinator.IsDraining);
        lifetime.StopApplication();

        Assert.True(coordinator.IsDraining);
        Assert.Null(coordinator.TryBeginCall());
    }

    [Fact]
    public async Task The_stop_hook_drains_then_forces_stop_when_the_budget_expires_and_returns_in_time()
    {
        var coordinator = new GatewayShutdownCoordinator();
        var settings = new GatewaySettings { Shutdown = new ShutdownSettings { DrainSeconds = 1, ForceStopGraceSeconds = 1 } };
        var service = new GatewayShutdownService(coordinator, new ManualLifetime(), Options.Create(settings), NullLogger<GatewayShutdownService>.Instance);
        await service.StartAsync(CancellationToken.None);
        using var stuck = coordinator.TryBeginCall();
        Assert.NotNull(stuck);

        var stopped = service.StopAsync(CancellationToken.None);
        await stopped.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(coordinator.IsDraining);
        Assert.True(stuck.ForcedStop.IsCancellationRequested);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(61, 10)]
    [InlineData(20, 0)]
    [InlineData(20, 31)]
    public void Shutdown_budgets_outside_their_ranges_are_refused_at_startup(int drainSeconds, int graceSeconds)
    {
        var settings = new GatewaySettings { Shutdown = new ShutdownSettings { DrainSeconds = drainSeconds, ForceStopGraceSeconds = graceSeconds } };

        var errors = GatewayConfigurationValidator.Validate(settings, new TestHostEnvironment("Development"), null);

        Assert.Contains(errors, error => error.Contains("Gateway:Shutdown:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_call_during_the_drain_is_refused_with_gateway_shutting_down_and_audited_without_running()
    {
        var gate = new GatedWriteProvider();
        using var factory = CreateFactory(gate);
        var apiKey = await CreateAgentAsync(factory);
        await using var agent = await ConnectAsync(factory, apiKey);
        factory.Services.GetRequiredService<GatewayShutdownCoordinator>().BeginDrain();

        var refused = await CallAsync(agent, ProfileTool);

        Assert.Equal(ToolResultStatuses.Denied, refused.Envelope.Status);
        Assert.Equal("gateway_shutting_down", refused.Envelope.Error?.Code);
        Assert.Equal(0, gate.WriteCalls);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var audit = await db.AuditEvents.AsNoTracking().SingleAsync(e => e.ReasonCode == "gateway_shutting_down");
        Assert.Equal("denied", audit.Outcome);
        Assert.Equal(ProfileTool, audit.ToolName);
        Assert.True((await scope.ServiceProvider.GetRequiredService<IAuditService>().VerifyChainAsync(CancellationToken.None)).Valid);
    }

    [Fact]
    public async Task An_approved_write_in_flight_when_the_drain_starts_completes_inside_the_budget()
    {
        var gate = new GatedWriteProvider();
        using var factory = CreateFactory(gate);
        var apiKey = await CreateAgentAsync(factory);
        await using var agent = await ConnectAsync(factory, apiKey);
        var args = EmailArgs("Completes during the drain");
        var approvalId = await ApproveAsync(factory, agent, args);
        var coordinator = factory.Services.GetRequiredService<GatewayShutdownCoordinator>();

        var inFlight = CallAsync(agent, SendEmailTool, args);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        coordinator.BeginDrain();
        var refused = await CallAsync(agent, ProfileTool);
        gate.Release();
        var outcome = await inFlight;

        Assert.Equal("gateway_shutting_down", refused.Envelope.Error?.Code);
        Assert.Equal(ToolResultStatuses.Completed, outcome.Envelope.Status);
        Assert.True(await coordinator.WaitForIdleAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(1, gate.WriteCalls);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(ApprovalStatus.Completed, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId)).Status);
    }

    [Fact]
    public async Task An_approved_write_still_running_at_the_deadline_ends_indeterminate_and_is_never_run_again()
    {
        var gate = new GatedWriteProvider();
        using var factory = CreateFactory(gate);
        var apiKey = await CreateAgentAsync(factory);
        await using var agent = await ConnectAsync(factory, apiKey);
        var args = EmailArgs("Cut off at the deadline");
        var approvalId = await ApproveAsync(factory, agent, args);
        var coordinator = factory.Services.GetRequiredService<GatewayShutdownCoordinator>();

        var inFlight = CallAsync(agent, SendEmailTool, args);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        coordinator.BeginDrain();
        coordinator.ForceStop();
        var outcome = await inFlight.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(ToolResultStatuses.Indeterminate, outcome.Envelope.Status);
        Assert.Equal("gateway_shutdown_deadline", outcome.Envelope.Error?.Code);
        Assert.True(await coordinator.WaitForIdleAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(1, gate.WriteCalls);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var stored = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId);
        Assert.Equal(ApprovalStatus.Indeterminate, stored.Status);
        Assert.Equal("shutdown_deadline", stored.FailureCode);
        Assert.True((await scope.ServiceProvider.GetRequiredService<IAuditService>().VerifyChainAsync(CancellationToken.None)).Valid);
    }

    [Fact]
    public async Task An_approval_left_consumed_by_a_crash_is_marked_indeterminate_at_startup_and_never_rerun()
    {
        using var factory = new TestGatewayFactory();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var agent = await db.Agents.AsNoTracking().FirstAsync();
            var binding = new ApprovalBinding(agent.Id, agent.PolicyId, 1, agent.ConnectionId, MockTenant, "restart-user",
                "restart-client", AuthenticationMode.OnBehalfOf, SendEmailTool, "1.0.0", "restart-hash");
            var pending = await approvals.CreatePendingAsync(binding, "{}", 15, "restart-create", CancellationToken.None);
            var approved = await approvals.ApproveAsync(pending.Id, "restart-approver", "Reviewed.", "restart-approve", CancellationToken.None);
            Assert.True(approved.Success, approved.ReasonCode);
            // The process stops here, after the approval was consumed and before the provider result was recorded.
            Assert.True(await approvals.TryConsumeAsync(pending.Id, binding, CancellationToken.None));
        }

        Assert.Equal(1, await InterruptedApprovalRecovery.RecoverAsync(factory.Services, CancellationToken.None));
        Assert.Equal(0, await InterruptedApprovalRecovery.RecoverAsync(factory.Services, CancellationToken.None));

        await using var check = factory.Services.CreateAsyncScope();
        var store = check.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var stranded = await store.Approvals.AsNoTracking().SingleAsync(a => a.ToolName == SendEmailTool && a.Status == ApprovalStatus.Indeterminate);
        Assert.Equal("interrupted_by_restart", stranded.FailureCode);
        Assert.NotNull(stranded.CompletedAt);
        var audit = await store.AuditEvents.AsNoTracking().SingleAsync(e => e.EventType == "approval.execution_failed" && e.ApprovalId == stranded.Id);
        Assert.Equal("indeterminate", audit.Outcome);
        Assert.Equal("interrupted_by_restart", audit.ReasonCode);
        Assert.True((await check.ServiceProvider.GetRequiredService<IAuditService>().VerifyChainAsync(CancellationToken.None)).Valid);
    }

    private static TestGatewayFactory CreateFactory(GatedWriteProvider gate) => new(services =>
    {
        services.RemoveAll<IMicrosoft365Provider>();
        services.AddSingleton<IMicrosoft365Provider>(sp => gate.Bind(sp.GetRequiredService<MockMicrosoft365Provider>()));
        services.AddSingleton<IMicrosoft365Provider>(sp => sp.GetRequiredService<GraphMicrosoft365Provider>());
    });

    private static async Task<string> CreateAgentAsync(TestGatewayFactory factory)
    {
        using var admin = factory.CreateAdminClient();
        using var policy = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = "shutdown-" + Guid.NewGuid().ToString("N"),
            description = "Shutdown test policy",
            document = PolicyDocument(),
            changeNote = "Created by shutdown test",
        });
        Assert.Equal(HttpStatusCode.Created, policy.StatusCode);
        using var policyJson = JsonDocument.Parse(await policy.Content.ReadAsStringAsync());
        var policyId = policyJson.RootElement.GetProperty("policy").GetProperty("id").GetString()!;

        using var response = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "shutdown-" + Guid.NewGuid().ToString("N")[..8],
            description = "Shutdown test agent",
            owner = "tests",
            clientType = "test",
            connectionId = "conn_mock_contoso",
            policyId,
            allowedTools = new[] { ProfileTool, SendEmailTool },
            allowedTenants = new[] { MockTenant },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("apiKey").GetString()!;
    }

    private static async Task<string> ApproveAsync(TestGatewayFactory factory, McpClient agent, object args)
    {
        var pending = await CallAsync(agent, SendEmailTool, args);
        Assert.Equal(ToolResultStatuses.ApprovalRequired, pending.Envelope.Status);
        var approvalId = Assert.IsType<string>(pending.Envelope.Approval?.ApprovalId);
        using var admin = factory.CreateAdminClient();
        using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Reviewed for the shutdown test." });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        return approvalId;
    }

    private static object PolicyDocument() => new
    {
        schemaVersion = 1,
        description = "Shutdown test policy",
        allowedTools = new[] { ProfileTool, SendEmailTool },
        deniedTools = Array.Empty<string>(),
        allowedTenants = new[] { MockTenant },
        allowedAuthModes = new[] { "mockDelegated" },
        rules = new object[]
        {
            new
            {
                id = "allow-reads",
                effect = "allow",
                tools = new[] { "*" },
                operations = new[] { "read" },
                authModes = Array.Empty<string>(),
                riskLevels = new[] { "low", "medium" },
                dataSensitivities = new[] { "public", "internal", "confidential" },
                tenants = Array.Empty<string>(),
                users = Array.Empty<string>(),
                resourcePrefixes = Array.Empty<string>(),
                timeWindowsUtc = Array.Empty<object>(),
            },
            new
            {
                id = "allow-approval-bound-writes",
                effect = "allow",
                tools = new[] { SendEmailTool },
                operations = new[] { "write" },
                authModes = Array.Empty<string>(),
                riskLevels = new[] { "low", "medium", "high" },
                dataSensitivities = new[] { "public", "internal", "confidential" },
                tenants = Array.Empty<string>(),
                users = Array.Empty<string>(),
                resourcePrefixes = Array.Empty<string>(),
                timeWindowsUtc = Array.Empty<object>(),
            },
        },
        rateLimits = new Dictionary<string, int> { ["read"] = 500, ["write"] = 500, ["search"] = 500 },
        approvalTtlMinutes = 15,
    };

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory, string apiKey)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}" },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private static object EmailArgs(string subject) => new
    {
        to = new[] { "alex.wilber@contoso.example" },
        subject,
        body_text = "Synthetic test message. No real email is sent.",
    };

    private sealed record CallOutcome(CallToolResult Raw, string Text, ToolResultEnvelope Envelope);

    private static async Task<CallOutcome> CallAsync(McpClient client, string tool, object? arguments = null)
    {
        IReadOnlyDictionary<string, object?>? args = arguments is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments, JsonOptions), JsonOptions);
        var raw = await client.CallToolAsync(tool, args);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        var envelope = JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
                       ?? throw new InvalidOperationException("MCP tool result did not deserialize as a gateway envelope.");
        return new CallOutcome(raw, text, envelope);
    }

    /// <summary>
    /// Wraps the mock provider. A send_email write signals when it starts and then waits for Release, or for cancellation,
    /// so a test controls exactly when the write is in flight. WriteCalls counts how often the provider was reached.
    /// </summary>
    private sealed class GatedWriteProvider
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _writeCalls;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int WriteCalls => Volatile.Read(ref _writeCalls);
        public void Release() => _release.TrySetResult();

        public IMicrosoft365Provider Bind(IMicrosoft365Provider inner) => new Wrapper(this, inner);

        private sealed class Wrapper(GatedWriteProvider gate, IMicrosoft365Provider inner) : IMicrosoft365Provider
        {
            public string ProviderId => inner.ProviderId;
            public string DataSource => inner.DataSource;
            public bool IsSynthetic => inner.IsSynthetic;

            public async Task<ProviderResult> ExecuteAsync(IdentityContext identity, JsonElement arguments, DownstreamCredential? credential, CancellationToken cancellationToken)
            {
                if (identity.Operation == SendEmailTool)
                {
                    Interlocked.Increment(ref gate._writeCalls);
                    gate.Entered.TrySetResult();
                    await gate._release.Task.WaitAsync(cancellationToken);
                }
                return await inner.ExecuteAsync(identity, arguments, credential, cancellationToken);
            }

            public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) => inner.CheckHealthAsync(tenantId, cancellationToken);
        }
    }

    private sealed class ManualLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _started = new();
        private readonly CancellationTokenSource _stopping = new();
        private readonly CancellationTokenSource _stopped = new();

        public CancellationToken ApplicationStarted => _started.Token;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => _stopped.Token;
        public void StopApplication() => _stopping.Cancel();

        public void Dispose()
        {
            _started.Dispose();
            _stopping.Dispose();
            _stopped.Dispose();
        }
    }
}
