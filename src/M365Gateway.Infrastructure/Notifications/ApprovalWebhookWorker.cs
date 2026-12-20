using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Notifications;

/// <summary>
/// Drains the notification queue and delivers each item with bounded retries (AGW-APR-004). Retries cover timeouts,
/// transport errors, 408, 429 and 5xx responses, with backoff of 1, 2, 4 and 8 seconds. Other responses, including
/// redirects, and refused destinations are final. A failure never stops the loop or reaches the tool call.
/// </summary>
public sealed class ApprovalWebhookWorker(
    ApprovalNotificationQueue queue,
    IApprovalWebhookSender sender,
    IOptions<GatewaySettings> settings,
    ILogger<ApprovalWebhookWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var notification in queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await DeliverAsync(notification, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    queue.RecordFailed("unexpected_error", null);
                    logger.LogError(ex, "Approval webhook delivery stopped with an unexpected error for approval {ApprovalId}.", notification.ApprovalId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown. Queued notifications are not persisted and are not delivered after a restart.
        }
    }

    private async Task DeliverAsync(ApprovalNotification notification, CancellationToken cancellationToken)
    {
        var deliveryId = Guid.NewGuid();
        var maxAttempts = Math.Clamp(settings.Value.ApprovalWebhook.MaxAttempts, 1, 5);
        for (var attempt = 1; ; attempt++)
        {
            var result = await sender.SendAsync(notification, deliveryId, cancellationToken);
            if (result.Delivered)
            {
                queue.RecordDelivered();
                return;
            }

            logger.LogWarning(
                "Approval webhook delivery {DeliveryId} attempt {Attempt} of {MaxAttempts} failed: {FailureCategory} (status {StatusCode}).",
                deliveryId, attempt, maxAttempts, result.FailureCategory, result.StatusCode);
            if (attempt >= maxAttempts || !IsRetryable(result))
            {
                queue.RecordFailed(result.FailureCategory ?? "unknown", result.StatusCode);
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(1 << (attempt - 1)), cancellationToken);
        }
    }

    private static bool IsRetryable(WebhookDeliveryResult result) => result.FailureCategory switch
    {
        "timeout" or "transport_error" => true,
        "http_status" => result.StatusCode is 408 or 429 or >= 500,
        _ => false,
    };
}
