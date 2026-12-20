using System.Text.Json;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>
/// The redacted audit projection used by the admin export and by SIEM delivery (AGW-OBS-003). Field order and names match
/// the export view exactly; a test enforces that.
/// </summary>
public sealed record AuditEventRecord(
    long Id,
    DateTimeOffset Timestamp,
    string CorrelationId,
    string? RequestId,
    string EventType,
    string ActorType,
    string ActorId,
    string? AgentId,
    string? TenantId,
    string? UserObjectId,
    string? ToolName,
    string? Operation,
    string? AuthenticationMode,
    string? PolicyId,
    int? PolicyVersion,
    string? PolicyDecision,
    string? ReasonCode,
    string? ApprovalId,
    string? Outcome,
    string? ErrorCategory,
    long? LatencyMs,
    JsonElement Metadata,
    string PreviousHash,
    string EventHash)
{
    /// <summary>The JSON format of the export and the SIEM body: web defaults, so property names are camelCase.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Projects a stored event. Only these fields leave the database; metadata is the stored allowlisted JSON or an empty object.</summary>
    public static AuditEventRecord From(AuditEventEntity e) => new(
        e.Id, e.Timestamp, e.CorrelationId, e.RequestId, e.EventType, e.ActorType, e.ActorId, e.AgentId, e.TenantId,
        e.UserObjectId, e.ToolName, e.Operation, e.AuthenticationMode, e.PolicyId, e.PolicyVersion, e.PolicyDecision,
        e.ReasonCode, e.ApprovalId, e.Outcome, e.ErrorCategory, e.LatencyMs, ParseMetadata(e.MetadataJson), e.PreviousHash, e.EventHash);

    public static JsonElement ParseMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return JsonSerializer.SerializeToElement(new { });
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(new { });
        }
    }
}
