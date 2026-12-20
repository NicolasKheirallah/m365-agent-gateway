using M365Gateway.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>
/// Runs SIEM delivery passes on a timer (AGW-OBS-003). It does nothing unless streaming is enabled. A failed pass backs off
/// up to 60 seconds and is retried from the same cursor. The worker is separate from request handling, so it cannot delay a tool call.
/// </summary>
public sealed class AuditSiemWorker(
    IServiceScopeFactory scopes,
    AuditSiemSettings settings,
    ILogger<AuditSiemWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled) return;

        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(settings.PollSeconds);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<AuditSiemDeliverer>().DeliverOnceAsync(stoppingToken);
                if (result.Outcome == "failed")
                {
                    failures++;
                    delay = Backoff(failures);
                    logger.LogWarning("Audit SIEM delivery failed ({ReasonCode}); retrying in {Seconds} seconds.", result.ReasonCode, delay.TotalSeconds);
                }
                else
                {
                    failures = 0;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                delay = Backoff(failures);
                logger.LogError(ex, "Audit SIEM delivery pass failed; retrying in {Seconds} seconds.", delay.TotalSeconds);
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static TimeSpan Backoff(int failures) => TimeSpan.FromSeconds(Math.Min(60, 1 << Math.Min(failures, 6)));
}
