using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace M365Gateway.Infrastructure.Approvals;

/// <summary>
/// Periodically marks overdue pending approvals as Expired and writes an audit record.
/// ApprovalService already refuses expired requests; this sweep keeps admin lists and
/// telemetry accurate without changing any authorization outcome.
/// </summary>
public sealed class ApprovalExpiryWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<ApprovalExpiryWorker> logger) : BackgroundService
{
    public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(SweepInterval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
                    var expired = await approvals.ExpireDueAsync(stoppingToken);
                    if (expired > 0)
                    {
                        logger.LogInformation("Approval expiry sweep marked {ExpiredCount} overdue request(s) expired.", expired);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // A failed sweep never makes an approval usable: approve/consume paths enforce expiry.
                    logger.LogError("Approval expiry sweep failed ({ErrorType}); overdue requests remain non-approvable.", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
