using System.Threading.Channels;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Notifications;

/// <summary>
/// What a notification reports (AGW-APR-007). Requested is the first notice for a new request. Escalated is one later
/// notice that a request is still waiting for a decision. Neither kind changes the request.
/// </summary>
public enum ApprovalNotificationKind
{
    Requested,
    Escalated,
}

/// <summary>
/// The only data a webhook notification carries (AGW-APR-004). Tool arguments, recipients, message content,
/// tokens and identities are deliberately absent.
/// </summary>
public sealed record ApprovalNotification(
    string ApprovalId,
    string ToolName,
    string AgentName,
    string Risk,
    DateTimeOffset ExpiresAt,
    string ConsoleUrl,
    int RequiredApprovals = 1,
    ApprovalNotificationKind Kind = ApprovalNotificationKind.Requested);

/// <summary>Delivery counters and the most recent failure category. Contains no URL and no secret.</summary>
public sealed record ApprovalWebhookSnapshot(
    bool Enabled,
    string Format,
    int QueueCapacity,
    int Queued,
    long Delivered,
    long Failed,
    long Dropped,
    string? LastFailureCategory,
    int? LastFailureStatus,
    DateTimeOffset? LastFailureAt);

/// <summary>
/// Bounded in-memory queue between the approval service and the delivery worker (AGW-APR-004). Enqueueing never
/// waits: when the queue is full, the notification is dropped and counted. Notifications are not persisted, so a
/// restart can lose queued deliveries. The counters make that visible.
/// </summary>
public sealed class ApprovalNotificationQueue(IOptions<GatewaySettings> settings, TimeProvider timeProvider)
{
    private readonly Channel<ApprovalNotification> _channel = Channel.CreateBounded<ApprovalNotification>(
        new BoundedChannelOptions(settings.Value.ApprovalWebhook.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });

    private readonly object _failureLock = new();
    private string? _lastFailureCategory;
    private int? _lastFailureStatus;
    private DateTimeOffset? _lastFailureAt;
    private long _delivered;
    private long _failed;
    private long _dropped;

    private ApprovalWebhookSettings Webhook => settings.Value.ApprovalWebhook;

    public bool Enabled => Webhook.Enabled;

    /// <summary>Queues one notification. Returns false when disabled or full. Never blocks and never throws.</summary>
    public bool TryEnqueue(ApprovalNotification notification)
    {
        if (!Enabled) return false;
        if (_channel.Writer.TryWrite(notification)) return true;
        Interlocked.Increment(ref _dropped);
        return false;
    }

    public ChannelReader<ApprovalNotification> Reader => _channel.Reader;

    public void RecordDelivered() => Interlocked.Increment(ref _delivered);

    public void RecordFailed(string category, int? statusCode)
    {
        Interlocked.Increment(ref _failed);
        lock (_failureLock)
        {
            _lastFailureCategory = category;
            _lastFailureStatus = statusCode;
            _lastFailureAt = timeProvider.GetUtcNow();
        }
    }

    public ApprovalWebhookSnapshot Snapshot()
    {
        string? category;
        int? status;
        DateTimeOffset? at;
        lock (_failureLock)
        {
            category = _lastFailureCategory;
            status = _lastFailureStatus;
            at = _lastFailureAt;
        }
        return new ApprovalWebhookSnapshot(
            Enabled,
            Webhook.Format,
            Webhook.QueueCapacity,
            _channel.Reader.Count,
            Interlocked.Read(ref _delivered),
            Interlocked.Read(ref _failed),
            Interlocked.Read(ref _dropped),
            category,
            status,
            at);
    }
}
