using System.Net;
using System.Text.Json;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Notifications;
using M365Gateway.Server.Endpoints;
using M365Gateway.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>Streaming audit events to a SIEM over OTLP/HTTP JSON (AGW-OBS-003).</summary>
public sealed class AuditSiemTests
{
    private const string Url = "https://collector.example.test/v1/logs";

    private static AuditSiemSettings Settings(int batch = 200) => new() { Enabled = true, Url = Url, BatchSize = batch };

    private static AuditSiemDeliverer Deliverer(AuditChainHarness h, HttpMessageHandler handler, AuditSiemSettings settings) =>
        new(h.Db, h.Clock, new SingleClientFactory(handler), settings);

    [Fact]
    public async Task Siem_streaming_is_off_by_default_and_sends_nothing()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(3);
        var sink = new RecordingSink();

        Assert.False(new GatewaySettings().AuditSiem.Enabled);
        var result = await Deliverer(h, sink, new AuditSiemSettings()).DeliverOnceAsync();

        Assert.Equal("disabled", result.Outcome);
        Assert.Equal(0, sink.Calls);
        Assert.Empty(await h.Db.AuditSiemCursors.ToListAsync());
    }

    [Fact]
    public async Task Events_are_delivered_in_id_order_as_otlp_log_records_and_the_cursor_advances()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(3);
        var sink = new RecordingSink();

        var result = await Deliverer(h, sink, Settings()).DeliverOnceAsync();

        Assert.Equal("delivered", result.Outcome);
        Assert.Equal(1, sink.Calls);
        var records = LogRecords(sink.Bodies[0]);
        Assert.Equal([1L, 2L, 3L], records.Select(EventId).ToArray());
        Assert.Equal(3, (await h.Db.AuditSiemCursors.SingleAsync()).LastEventId);
    }

    [Fact]
    public async Task Each_request_carries_at_most_the_configured_batch_size()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(5);
        var sink = new RecordingSink();

        await Deliverer(h, sink, Settings(batch: 2)).DeliverOnceAsync();

        Assert.Equal([2, 2, 1], sink.Bodies.Select(b => LogRecords(b).Count).ToArray());
    }

    [Fact]
    public async Task A_failed_batch_is_not_acknowledged_and_the_next_run_resumes_from_the_cursor()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(5);
        var sink = new RecordingSink();
        sink.Respond(HttpStatusCode.OK, HttpStatusCode.InternalServerError);
        var deliverer = Deliverer(h, sink, Settings(batch: 2));

        var first = await deliverer.DeliverOnceAsync();
        Assert.Equal("failed", first.Outcome);
        Assert.Equal(2, (await h.Db.AuditSiemCursors.SingleAsync()).LastEventId);

        var second = await deliverer.DeliverOnceAsync();
        Assert.Equal("delivered", second.Outcome);
        Assert.Equal(5, (await h.Db.AuditSiemCursors.SingleAsync()).LastEventId);

        // Acknowledged deliveries (2xx) are exactly ids 1 to 5, each once. The failed attempt for ids 3 and 4 was retried.
        var acknowledged = new List<long>();
        for (var i = 0; i < sink.Bodies.Count; i++)
        {
            if (sink.Statuses[i] == HttpStatusCode.OK) acknowledged.AddRange(LogRecords(sink.Bodies[i]).Select(EventId));
        }
        Assert.Equal([1L, 2L, 3L, 4L, 5L], acknowledged.Order().ToArray());
    }

    [Fact]
    public async Task Bearer_token_is_sent_as_an_authorization_header_and_never_in_the_payload()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(1);
        var sink = new RecordingSink();
        var settings = Settings();
        settings.BearerToken = "siem-token-0123456789abcdef";

        await Deliverer(h, sink, settings).DeliverOnceAsync();

        Assert.Equal("Bearer siem-token-0123456789abcdef", sink.Authorizations[0]);
        Assert.DoesNotContain("siem-token", sink.Bodies[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_record_body_is_the_same_redacted_projection_as_the_admin_export()
    {
        using var h = new AuditChainHarness();
        await h.Audit().AppendAsync(new AuditDraft
        {
            EventType = "fixture.redaction",
            ActorType = "System",
            ActorId = "fixture",
            Outcome = "completed",
            Metadata = new Dictionary<string, string> { ["note"] = "visible" },
        });
        var entity = await h.Db.AuditEvents.AsNoTracking().SingleAsync();
        var sink = new RecordingSink();

        await Deliverer(h, sink, Settings()).DeliverOnceAsync();

        var body = LogRecords(sink.Bodies[0]).Single().GetProperty("body").GetProperty("stringValue").GetString()!;
        Assert.Equal(JsonSerializer.Serialize(AuditEventRecord.From(entity), AuditEventRecord.JsonOptions), body);
        var parsed = JsonDocument.Parse(body).RootElement;
        Assert.Equal("visible", parsed.GetProperty("metadata").GetProperty("note").GetString());
        Assert.Equal("fixture.redaction", parsed.GetProperty("eventType").GetString());
        Assert.DoesNotContain("argumentsJson", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("keyHash", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_shared_record_has_exactly_the_export_view_fields_in_the_same_order()
    {
        var exportFields = typeof(AuditEventView).GetProperties().Select(p => p.Name).ToArray();
        var recordFields = typeof(AuditEventRecord).GetProperties().Select(p => p.Name).ToArray();

        Assert.Equal(exportFields, recordFields);
    }

    [Fact]
    public async Task Appending_audit_events_is_not_blocked_while_the_sink_hangs()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(1);
        var sink = new RecordingSink { Hang = true };
        using var cancel = new CancellationTokenSource();
        var delivery = Deliverer(h, sink, Settings()).DeliverOnceAsync(cancel.Token);

        await sink.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var appended = await h.Audit().AppendAsync(AuditChainHarness.Draft("fixture.during_hang")).WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();

        Assert.NotNull(appended);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delivery);
    }

    [Fact]
    public async Task A_private_destination_is_refused_at_connect_time_and_nothing_is_acknowledged()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(2);
        var settings = Settings();
        settings.Url = "https://127.0.0.1:9/v1/logs";
        var deliverer = new AuditSiemDeliverer(h.Db, h.Clock,
            new SingleClientFactory(WebhookAddressPolicy.CreateHandler(allowPrivate: false)), settings);

        var result = await deliverer.DeliverOnceAsync();

        Assert.Equal("failed", result.Outcome);
        Assert.Empty(await h.Db.AuditSiemCursors.ToListAsync());
    }

    [Fact]
    public async Task Retention_never_removes_an_event_the_sink_has_not_acknowledged()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(4);
        h.Clock.Advance(TimeSpan.FromDays(400));
        await h.AppendAsync(2);
        h.Db.AuditSiemCursors.Add(new AuditSiemCursorEntity { SinkId = AuditSiemDeliverer.SinkId, LastEventId = 2, UpdatedAt = h.Clock.GetUtcNow() });
        await h.Db.SaveChangesAsync();

        var result = await new AuditRetentionService(h.Db, h.Clock, h.Audit(), h.Chain,
            new AuditRetentionSettings { Enabled = true, RetainDays = 365 }, Settings()).RunAsync();

        Assert.Equal("pruned", result.Outcome);
        Assert.Equal(2, result.EventsArchived);
        Assert.Equal(2, result.LastArchivedEventId);
    }

    [Fact]
    public async Task Retention_with_siem_streaming_enabled_removes_nothing_before_the_first_acknowledgement()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(4);
        h.Clock.Advance(TimeSpan.FromDays(400));
        await h.AppendAsync(2);

        var result = await new AuditRetentionService(h.Db, h.Clock, h.Audit(), h.Chain,
            new AuditRetentionSettings { Enabled = true, RetainDays = 365 }, Settings()).RunAsync();

        Assert.Equal("nothing_to_prune", result.Outcome);
        Assert.Equal(6, await h.Db.AuditEvents.CountAsync(e => e.EventType == "fixture.event"));
    }

    [Fact]
    public async Task Unsafe_siem_urls_are_refused_and_private_ones_need_an_explicit_setting()
    {
        var plain = Validate(s => { s.AuditSiem.Enabled = true; s.AuditSiem.Url = "http://collector.example.test/v1/logs"; });
        Assert.Contains(plain, e => e.Contains("Gateway:AuditSiem:Url", StringComparison.Ordinal));

        var withCredentials = Validate(s => { s.AuditSiem.Enabled = true; s.AuditSiem.Url = "https://user:pw@collector.example.test/v1/logs"; });
        Assert.Contains(withCredentials, e => e.Contains("Gateway:AuditSiem:Url", StringComparison.Ordinal));

        var privateHost = Validate(s => { s.AuditSiem.Enabled = true; s.AuditSiem.Url = "https://127.0.0.1/v1/logs"; });
        Assert.Contains(privateHost, e => e.Contains("Gateway:AuditSiem:Url", StringComparison.Ordinal));

        var allowedPrivate = Validate(s =>
        {
            s.AuditSiem.Enabled = true;
            s.AuditSiem.Url = "https://127.0.0.1/v1/logs";
            s.AuditSiem.AllowPrivateAddresses = true;
        });
        Assert.DoesNotContain(allowedPrivate, e => e.Contains("Gateway:AuditSiem:Url", StringComparison.Ordinal));
    }

    [Fact]
    public void A_disabled_siem_with_no_url_is_valid_and_a_bad_token_is_refused_without_being_echoed()
    {
        Assert.DoesNotContain(Validate(_ => { }), e => e.Contains("AuditSiem", StringComparison.Ordinal));

        var errors = Validate(s =>
        {
            s.AuditSiem.Enabled = true;
            s.AuditSiem.Url = Url;
            s.AuditSiem.BearerToken = "has a space in it 0123456789";
        });

        var error = Assert.Single(errors, e => e.Contains("Gateway:AuditSiem:BearerToken", StringComparison.Ordinal));
        Assert.DoesNotContain("has a space", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TimeoutSeconds", 0)]
    [InlineData("BatchSize", 1001)]
    [InlineData("PollSeconds", 61)]
    public void Siem_numeric_settings_outside_their_range_are_refused(string property, int value)
    {
        var errors = Validate(s =>
        {
            s.AuditSiem.Enabled = true;
            s.AuditSiem.Url = Url;
            typeof(AuditSiemSettings).GetProperty(property)!.SetValue(s.AuditSiem, value);
        });

        Assert.Contains(errors, e => e.Contains($"Gateway:AuditSiem:{property}", StringComparison.Ordinal));
    }

    private static IReadOnlyList<string> Validate(Action<GatewaySettings> change)
    {
        var settings = new GatewaySettings
        {
            DeploymentMode = "SingleNode",
            PublicBaseUrl = "https://gateway.example.test",
            Admin = new AdminSettings { AllowBootstrapKey = false, AdministratorRole = "Gateway.Administrator" },
            AgentKeys = new AgentKeyPolicySettings { MaxAgeDays = 90 },
            DataProtection = new DataProtectionSettings { CertificatePath = "/run/keyring/keyring.pfx" },
            Entra = new EntraSettings { AdminTenantIds = ["00000000-0000-4000-8000-000000000001"], GatewayAudience = "api://m365-gateway" },
        };
        change(settings);
        return GatewayConfigurationValidator.Validate(settings, new TestHostEnvironment("Development"), "gateway.example.test");
    }

    private static long EventId(JsonElement record)
    {
        foreach (var attribute in record.GetProperty("attributes").EnumerateArray())
        {
            if (attribute.GetProperty("key").GetString() == "audit.event_id")
            {
                return long.Parse(attribute.GetProperty("value").GetProperty("intValue").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        throw new InvalidDataException("record has no audit.event_id");
    }

    private static List<JsonElement> LogRecords(string body)
    {
        using var document = JsonDocument.Parse(body);
        var records = new List<JsonElement>();
        foreach (var resource in document.RootElement.GetProperty("resourceLogs").EnumerateArray())
        {
            foreach (var scope in resource.GetProperty("scopeLogs").EnumerateArray())
            {
                foreach (var record in scope.GetProperty("logRecords").EnumerateArray()) records.Add(record.Clone());
            }
        }
        return records;
    }
}

/// <summary>Records every request, answers with a queued status (200 when the queue is empty), and can hang.</summary>
internal sealed class RecordingSink : HttpMessageHandler
{
    private readonly Queue<HttpStatusCode> _responses = new();

    public List<string> Bodies { get; } = [];
    public List<HttpStatusCode> Statuses { get; } = [];
    public List<string?> Authorizations { get; } = [];
    public bool Hang { get; init; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Calls => Bodies.Count;

    public void Respond(params HttpStatusCode[] codes)
    {
        foreach (var code in codes) _responses.Enqueue(code);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
        Authorizations.Add(request.Headers.Authorization?.ToString());
        Entered.TrySetResult();
        if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
        var status = _responses.Count > 0 ? _responses.Dequeue() : HttpStatusCode.OK;
        Statuses.Add(status);
        return new HttpResponseMessage(status);
    }
}

internal sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}
