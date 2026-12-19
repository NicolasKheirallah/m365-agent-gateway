using System.Text.Json;

namespace M365Gateway.Infrastructure.Security;

/// <summary>Optional global exact-domain allowlist for m365_send_email recipients.</summary>
public static class EmailRecipientPolicy
{
    public static bool AllRecipientsAllowed(JsonElement arguments, IReadOnlyCollection<string> allowedDomains)
    {
        if (allowedDomains.Count == 0) return true;
        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty("to", out var recipients) ||
            recipients.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        var any = false;
        foreach (var recipient in recipients.EnumerateArray())
        {
            any = true;
            if (recipient.ValueKind != JsonValueKind.String) return false;
            var address = recipient.GetString();
            if (string.IsNullOrWhiteSpace(address)) return false;
            var at = address.LastIndexOf('@');
            if (at <= 0 || at == address.Length - 1) return false;
            var domain = address[(at + 1)..].TrimEnd('.');
            if (!allowedDomains.Any(allowed => string.Equals(allowed, domain, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }
        return any;
    }
}
