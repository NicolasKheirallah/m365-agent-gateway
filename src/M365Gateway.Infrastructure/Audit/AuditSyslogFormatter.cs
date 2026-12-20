using System.Globalization;
using System.Text;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>
/// Formats redacted audit events as RFC 5424 Syslog messages with structured data (AGW-OBS-003).
/// Excludes credentials, tool arguments, and message bodies; includes only safe metadata and hash-chain IDs.
/// </summary>
public static class AuditSyslogFormatter
{
    private const int FacilitySecurity = 10; // security/authorization (authpriv)

    public static string Format(AuditEventEntity entry, string hostname = "m365-agent-gateway", string appName = "m365-gateway")
    {
        ArgumentNullException.ThrowIfNull(entry);
        var severity = entry.Outcome switch
        {
            "denied" or "rejected" or "authentication_error" or "permission_denied" => 4, // Warning
            "indeterminate" or "failed" or "internal_error" => 3, // Error
            _ => 6, // Informational
        };
        var pri = (FacilitySecurity * 8) + severity;
        var timestamp = entry.Timestamp.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var host = SanitizeToken(hostname, "m365-agent-gateway");
        var app = SanitizeToken(appName, "m365-gateway");
        var msgId = SanitizeToken(entry.EventType, "audit");

        var sd = new StringBuilder();
        sd.Append("[m365gw@32473");
        AppendParam(sd, "id", entry.Id.ToString(CultureInfo.InvariantCulture));
        AppendParam(sd, "eventType", entry.EventType);
        AppendParam(sd, "actorType", entry.ActorType);
        AppendParam(sd, "outcome", entry.Outcome ?? "unknown");
        if (!string.IsNullOrWhiteSpace(entry.AgentId)) AppendParam(sd, "agentId", entry.AgentId);
        if (!string.IsNullOrWhiteSpace(entry.ToolName)) AppendParam(sd, "tool", entry.ToolName);
        if (!string.IsNullOrWhiteSpace(entry.PolicyDecision)) AppendParam(sd, "decision", entry.PolicyDecision);
        if (!string.IsNullOrWhiteSpace(entry.ReasonCode)) AppendParam(sd, "reason", entry.ReasonCode);
        if (!string.IsNullOrWhiteSpace(entry.CorrelationId)) AppendParam(sd, "correlationId", entry.CorrelationId);
        sd.Append(']');

        return $"<{pri}>1 {timestamp} {host} {app} - {msgId} {sd} {entry.EventType} outcome={entry.Outcome ?? "unknown"}";
    }

    private static string SanitizeToken(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var clean = new string(value.Trim().Where(c => c is >= '!' and <= '~').Take(48).ToArray());
        return clean.Length == 0 ? fallback : clean;
    }

    private static void AppendParam(StringBuilder sb, string key, string value)
    {
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("]", "\\]", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
        sb.Append(' ').Append(key).Append("=\"").Append(escaped).Append('"');
    }
}
