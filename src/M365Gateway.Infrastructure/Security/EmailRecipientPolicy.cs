using System.Text.Json;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Optional global exact-domain allowlist for outbound recipients: <c>to</c> of m365_send_email, and
/// <c>attendees</c> of m365_create_meeting (AGW-TMO-006), since every attendee receives an invitation.
/// </summary>
public static class EmailRecipientPolicy
{
    public static bool AllRecipientsAllowed(JsonElement arguments, IReadOnlyCollection<string> allowedDomains, string recipientArgument = "to")
    {
        if (allowedDomains.Count == 0) return true;
        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty(recipientArgument, out var recipients) ||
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
            if (string.IsNullOrWhiteSpace(address) ||
                address.Any(char.IsWhiteSpace) ||
                address.Any(char.IsControl)) return false;
            var at = address.IndexOf('@');
            if (at <= 0 || at == address.Length - 1) return false;
            if (address.IndexOf('@', at + 1) >= 0) return false;
            var domain = address[(at + 1)..];
            if (domain.EndsWith('.') || domain.StartsWith('.')) return false;
            if (!allowedDomains.Any(allowed => string.Equals(allowed, domain, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }
        return any;
    }
}
