using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Notifications;

/// <summary>The outcome of one delivery attempt. FailureCategory is a stable code and never contains the URL.</summary>
public sealed record WebhookDeliveryResult(bool Delivered, string? FailureCategory, int? StatusCode);

public interface IApprovalWebhookSender
{
    /// <summary>One attempt. The delivery id is the same across retries so a receiver can deduplicate.</summary>
    Task<WebhookDeliveryResult> SendAsync(ApprovalNotification notification, Guid deliveryId, CancellationToken cancellationToken);
}

/// <summary>
/// Sends one signed HTTPS POST per attempt (AGW-APR-004). The response body is never read or logged, and no
/// redirect is followed. Every request carries X-Gateway-Event, X-Gateway-Delivery, X-Gateway-Timestamp and
/// X-Gateway-Signature (HMAC-SHA256 over "timestamp.body", keyed with the configured secret).
/// </summary>
public sealed class ApprovalWebhookSender(
    IHttpClientFactory httpClients,
    IOptions<GatewaySettings> settings,
    TimeProvider timeProvider,
    ILogger<ApprovalWebhookSender> logger) : IApprovalWebhookSender
{
    public const string HttpClientName = "approval-webhook";

    public async Task<WebhookDeliveryResult> SendAsync(ApprovalNotification notification, Guid deliveryId, CancellationToken cancellationToken)
    {
        var webhook = settings.Value.ApprovalWebhook;
        var body = ApprovalWebhookPayload.Build(notification, webhook.Format);
        // Timestamp is per attempt, so a retried request is not stale to a receiver that checks freshness.
        var timestamp = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        using var request = new HttpRequestMessage(HttpMethod.Post, webhook.Url)
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Gateway-Event", ApprovalWebhookPayload.EventName(notification.Kind));
        request.Headers.Add("X-Gateway-Delivery", deliveryId.ToString("D"));
        request.Headers.Add("X-Gateway-Timestamp", timestamp);
        request.Headers.Add("X-Gateway-Signature", ApprovalWebhookPayload.Signature(webhook.Secret!, timestamp, body));

        using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attemptTimeout.CancelAfter(TimeSpan.FromSeconds(webhook.TimeoutSeconds));
        var client = httpClients.CreateClient(HttpClientName);
        try
        {
            using var response = await client.SendAsync(request, attemptTimeout.Token);
            var status = (int)response.StatusCode;
            return response.IsSuccessStatusCode
                ? new WebhookDeliveryResult(true, null, status)
                : new WebhookDeliveryResult(false, "http_status", status);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new WebhookDeliveryResult(false, "timeout", null);
        }
        catch (HttpRequestException ex) when (IsAddressRefused(ex))
        {
            logger.LogWarning("Approval webhook delivery {DeliveryId} refused: the destination is not allowed by the address policy.", deliveryId);
            return new WebhookDeliveryResult(false, "address_refused", null);
        }
        catch (HttpRequestException)
        {
            return new WebhookDeliveryResult(false, "transport_error", null);
        }
    }

    private static bool IsAddressRefused(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is WebhookAddressRefusedException) return true;
        }
        return false;
    }
}
