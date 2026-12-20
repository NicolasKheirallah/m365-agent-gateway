using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Notifications;

/// <summary>
/// Request bodies and signatures for approval notifications (AGW-APR-004). The generic body has exactly the
/// notification fields. The teamsWorkflow body is an Adaptive Card message for a Microsoft Teams Workflows
/// webhook, documented at https://learn.microsoft.com/en-us/microsoftteams/platform/webhooks-and-connectors/how-to/add-incoming-webhook
/// (Adaptive Card envelope: type "message", attachments[].contentType application/vnd.microsoft.card.adaptive).
/// </summary>
public static class ApprovalWebhookPayload
{
    /// <summary>The event name for a notification kind. The generic body and the X-Gateway-Event header both carry it.</summary>
    public static string EventName(ApprovalNotificationKind kind) => kind switch
    {
        ApprovalNotificationKind.Requested => "approval.requested",
        ApprovalNotificationKind.Escalated => "approval.escalated",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown approval notification kind."),
    };

    public static byte[] Build(ApprovalNotification notification, string format)
    {
        if (format == ApprovalWebhookSettings.TeamsWorkflowFormat)
        {
            return Encoding.UTF8.GetBytes(BuildTeamsWorkflow(notification).ToJsonString());
        }

        // requiredApprovals is added only for a two-approver request, so the default body is unchanged.
        var body = new Dictionary<string, object?>
        {
            ["event"] = EventName(notification.Kind),
            ["approvalId"] = notification.ApprovalId,
            ["toolName"] = notification.ToolName,
            ["agentName"] = notification.AgentName,
            ["risk"] = notification.Risk,
            ["expiresAt"] = notification.ExpiresAt,
            ["consoleUrl"] = notification.ConsoleUrl,
        };
        if (notification.RequiredApprovals > 1) body["requiredApprovals"] = notification.RequiredApprovals;
        return JsonSerializer.SerializeToUtf8Bytes(body);
    }

    /// <summary>The X-Gateway-Signature value: "sha256=" followed by lowercase hex HMAC-SHA256 over "timestamp.body".</summary>
    public static string Signature(string secret, string timestamp, ReadOnlySpan<byte> body)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message.AsSpan(prefix.Length));
        return "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(key, message));
    }

    private static JsonObject BuildTeamsWorkflow(ApprovalNotification n)
    {
        var facts = new JsonArray(
            Fact("Approval", n.ApprovalId),
            Fact("Agent", n.AgentName),
            Fact("Risk", n.Risk),
            Fact("Expires", n.ExpiresAt.ToString("u", CultureInfo.InvariantCulture)));
        if (n.RequiredApprovals > 1)
        {
            facts.Add(Fact("Approvals", n.RequiredApprovals.ToString(CultureInfo.InvariantCulture) + " required, from different approvers"));
        }
        var card = new JsonObject
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.2",
            ["body"] = new JsonArray(
                new JsonObject
                {
                    ["type"] = "TextBlock",
                    ["text"] = (n.Kind == ApprovalNotificationKind.Escalated ? "Approval still pending: " : "Approval requested: ") + n.ToolName,
                    ["weight"] = "Bolder",
                    ["wrap"] = true,
                },
                new JsonObject
                {
                    ["type"] = "FactSet",
                    ["facts"] = facts,
                },
                new JsonObject
                {
                    ["type"] = "TextBlock",
                    ["text"] = "Review in the admin console: " + n.ConsoleUrl,
                    ["wrap"] = true,
                }),
        };

        return new JsonObject
        {
            ["type"] = "message",
            ["attachments"] = new JsonArray(new JsonObject
            {
                ["contentType"] = "application/vnd.microsoft.card.adaptive",
                ["contentUrl"] = null,
                ["content"] = card,
            }),
        };
    }

    private static JsonObject Fact(string title, string value) => new()
    {
        ["title"] = title,
        ["value"] = value,
    };
}
