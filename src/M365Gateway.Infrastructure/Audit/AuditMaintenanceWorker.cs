using M365Gateway.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>
/// Creates audit checkpoints and, when enabled, runs retention on their configured intervals (AGW-OBS-002, AGW-OBS-004).
/// It runs beside request handling: a failed run is logged and retried on a later tick, and it never blocks a tool call.
/// </summary>
public sealed class AuditMaintenanceWorker(
    IServiceScopeFactory scopes,
    TimeProvider timeProvider,
    AuditCheckpointSettings checkpointSettings,
    AuditRetentionSettings retentionSettings,
    ILogger<AuditMaintenanceWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset? lastCheckpoint = null;
        DateTimeOffset? lastRetention = null;
        using var timer = new PeriodicTimer(Tick, timeProvider);
        do
        {
            var now = timeProvider.GetUtcNow();
            if (checkpointSettings.Enabled && (lastCheckpoint is null
                || now - lastCheckpoint.Value >= TimeSpan.FromMinutes(checkpointSettings.IntervalMinutes)))
            {
                lastCheckpoint = now;
                await RunCheckpointAsync(stoppingToken);
            }
            if (retentionSettings.Enabled && (lastRetention is null
                || now - lastRetention.Value >= TimeSpan.FromHours(retentionSettings.IntervalHours)))
            {
                lastRetention = now;
                await RunRetentionAsync(stoppingToken);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunCheckpointAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var checkpoint = await scope.ServiceProvider.GetRequiredService<AuditCheckpointService>()
                .CreateCheckpointAsync(cancellationToken: stoppingToken);
            if (checkpoint is not null)
            {
                logger.LogInformation("Audit checkpoint {CheckpointId} recorded through event {EventId}.", checkpoint.Id, checkpoint.LastEventId);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Audit checkpoint run failed; it will be retried.");
        }
    }

    private async Task RunRetentionAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<AuditRetentionService>().RunAsync(stoppingToken);
            // Clears identifiers of old events that carry a digest (AGW-SEC-011). Does nothing unless configured.
            var cleared = await scope.ServiceProvider.GetRequiredService<AuditIdentityRetention>().RunAsync(stoppingToken);
            if (cleared > 0) logger.LogInformation("Audit identifiers cleared on {EventCount} events.", cleared);
            if (result.Outcome == "failed")
            {
                logger.LogWarning("Audit retention did not prune anything: {ReasonCode}.", result.ReasonCode);
            }
            else if (result.Outcome == "pruned")
            {
                logger.LogInformation("Audit retention archived {EventCount} events to {ArchiveFile}.", result.EventsArchived, result.ArchiveFileName);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Audit retention run failed; it will be retried.");
        }
    }
}
