using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Notifications;
using Microsoft.EntityFrameworkCore;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>Outcome of one delivery pass. Outcome is one of: disabled, idle, delivered, failed.</summary>
public sealed record AuditSiemRunResult(string Outcome, long EventsDelivered, long? Cursor, string? ReasonCode);

/// <summary>
/// Sends audit events to a SIEM as OTLP/HTTP JSON log records (AGW-OBS-003). The cursor moves only after a 2xx response,
/// so a failed or interrupted request is sent again from the same place. Each request is bounded by BatchSize, and no
/// audit gate is held while the network is in use, so recording events is never blocked by the sink.
/// </summary>
public sealed class AuditSiemDeliverer(
    GatewayDbContext db,
    TimeProvider timeProvider,
    IHttpClientFactory httpClientFactory,
    AuditSiemSettings settings)
{
    public const string SinkId = "otlp-logs";
    public const string HttpClientName = "audit-siem";

    private const int MaxBatchesPerRun = 50;
    private const string ServiceName = "m365-agent-gateway";
    private const string ScopeName = "m365-agent-gateway.audit";
    private const int SeverityInfo = 9;

    public async Task<AuditSiemRunResult> DeliverOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!settings.Enabled) return new AuditSiemRunResult("disabled", 0, null, null);
        if (!Uri.TryCreate(settings.Url, UriKind.Absolute, out var endpoint))
        {
            return new AuditSiemRunResult("failed", 0, null, "siem_url_invalid");
        }

        var client = httpClientFactory.CreateClient(HttpClientName);
        long delivered = 0;
        long? cursor = null;
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            var acknowledged = await db.AuditSiemCursors.AsNoTracking()
                .Where(c => c.SinkId == SinkId)
                .Select(c => (long?)c.LastEventId)
                .FirstOrDefaultAsync(cancellationToken) ?? 0;
            cursor = acknowledged;

            var events = await db.AuditEvents.AsNoTracking()
                .Where(e => e.Id > acknowledged)
                .OrderBy(e => e.Id)
                .Take(settings.BatchSize)
                .ToListAsync(cancellationToken);
            if (events.Count == 0)
            {
                return new AuditSiemRunResult(delivered == 0 ? "idle" : "delivered", delivered, cursor, null);
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(BuildPayload(events), Encoding.UTF8, "application/json"),
            };
            if (!string.IsNullOrWhiteSpace(settings.BearerToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.BearerToken);
            }

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or WebhookAddressRefusedException)
            {
                return new AuditSiemRunResult("failed", delivered, cursor, "transport_error");
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    return new AuditSiemRunResult("failed", delivered, cursor, "http_" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
                }
            }

            var last = events[^1].Id;
            await AcknowledgeAsync(last, cancellationToken);
            delivered += events.Count;
            cursor = last;
            if (events.Count < settings.BatchSize)
            {
                return new AuditSiemRunResult("delivered", delivered, cursor, null);
            }
        }
        return new AuditSiemRunResult("delivered", delivered, cursor, null);
    }

    private async Task AcknowledgeAsync(long lastEventId, CancellationToken cancellationToken)
    {
        var row = await db.AuditSiemCursors.FirstOrDefaultAsync(c => c.SinkId == SinkId, cancellationToken);
        if (row is null)
        {
            db.AuditSiemCursors.Add(new AuditSiemCursorEntity
            {
                SinkId = SinkId,
                LastEventId = lastEventId,
                UpdatedAt = timeProvider.GetUtcNow(),
            });
        }
        else
        {
            row.LastEventId = lastEventId;
            row.UpdatedAt = timeProvider.GetUtcNow();
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// OTLP/HTTP JSON <c>ExportLogsServiceRequest</c>. Each record's body is the redacted <see cref="AuditEventRecord"/>
    /// serialised as JSON, the same document the admin export returns. Attributes carry only the event id, type, outcome and hash.
    /// </summary>
    internal static string BuildPayload(IReadOnlyList<AuditEventEntity> events)
    {
        var epochTicks = DateTimeOffset.UnixEpoch.Ticks;
        var records = events.Select(e =>
        {
            var nanos = ((e.Timestamp.ToUniversalTime().UtcTicks - epochTicks) * 100).ToString(CultureInfo.InvariantCulture);
            var attributes = new List<object>
            {
                IntAttribute("audit.event_id", e.Id),
                StringAttribute("audit.event_type", e.EventType),
                StringAttribute("audit.event_hash", e.EventHash),
            };
            if (e.Outcome is not null) attributes.Add(StringAttribute("audit.outcome", e.Outcome));
            return new
            {
                timeUnixNano = nanos,
                observedTimeUnixNano = nanos,
                severityNumber = SeverityInfo,
                severityText = "INFO",
                body = new { stringValue = JsonSerializer.Serialize(AuditEventRecord.From(e), AuditEventRecord.JsonOptions) },
                attributes,
            };
        }).ToArray();

        return JsonSerializer.Serialize(new
        {
            resourceLogs = new[]
            {
                new
                {
                    resource = new { attributes = new[] { StringAttribute("service.name", ServiceName) } },
                    scopeLogs = new[]
                    {
                        new { scope = new { name = ScopeName }, logRecords = records },
                    },
                },
            },
        });
    }

    private static object StringAttribute(string key, string value) => new { key, value = new { stringValue = value } };

    // OTLP/JSON encodes 64-bit integers as strings.
    private static object IntAttribute(string key, long value) =>
        new { key, value = new { intValue = value.ToString(CultureInfo.InvariantCulture) } };
}
