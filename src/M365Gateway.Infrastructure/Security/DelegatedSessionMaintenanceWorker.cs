using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Periodically scrubs encrypted upstream token caches from expired Mode A sessions. Revocation
/// already scrubs caches synchronously; expiry never needs the cache again once the session is unusable.
/// </summary>
public sealed class DelegatedSessionMaintenanceWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<DelegatedSessionMaintenanceWorker> logger) : BackgroundService
{
    public static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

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
                    var oauth = scope.ServiceProvider.GetRequiredService<DelegatedOAuthService>();
                    var scrubbed = await oauth.ScrubExpiredCredentialsAsync(stoppingToken);
                    if (scrubbed > 0)
                    {
                        logger.LogInformation("Delegated session maintenance scrubbed encrypted token caches for {ExpiredCount} expired session(s).", scrubbed);
                    }
                    var scrubbedRequests = await oauth.ScrubExpiredAuthorizationVerifiersAsync(stoppingToken);
                    if (scrubbedRequests > 0)
                    {
                        logger.LogInformation("Delegated session maintenance scrubbed protected PKCE verifiers for {ExpiredRequestCount} expired authorization request(s).", scrubbedRequests);
                    }
                    var prunedRequests = await oauth.PruneStaleAuthorizationRequestsAsync(stoppingToken);
                    if (prunedRequests > 0)
                    {
                        logger.LogInformation("Delegated session maintenance pruned {StaleRequestCount} stale authorization request metadata row(s).", prunedRequests);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Expired sessions are already rejected by session validation; failed scrubbing
                    // leaves no usable authorization path and is retried on the next tick.
                    logger.LogWarning("Delegated session maintenance sweep failed ({ErrorType}).", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
