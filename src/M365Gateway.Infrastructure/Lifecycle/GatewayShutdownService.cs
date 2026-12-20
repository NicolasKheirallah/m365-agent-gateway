using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Lifecycle;

/// <summary>
/// Graceful shutdown for tool calls (AGW-FND-003). The drain begins as soon as the host starts stopping, so new calls are
/// refused while the HTTP server is still answering. StopAsync then waits DrainSeconds for in-flight calls. Any call still
/// running is cancelled through the forced-stop token and given ForceStopGraceSeconds to record its outcome. The hosted
/// service stops before the web server does, so the server still returns those outcomes to the clients.
/// </summary>
public sealed class GatewayShutdownService(
    GatewayShutdownCoordinator coordinator,
    IHostApplicationLifetime lifetime,
    IOptions<GatewaySettings> settings,
    ILogger<GatewayShutdownService> logger) : IHostedService
{
    private CancellationTokenRegistration _stopping;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stopping = lifetime.ApplicationStopping.Register(static state => ((GatewayShutdownCoordinator)state!).BeginDrain(), coordinator);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        coordinator.BeginDrain();
        _stopping.Dispose();
        var budget = settings.Value.Shutdown;
        if (await WaitSafelyAsync(TimeSpan.FromSeconds(budget.DrainSeconds), cancellationToken))
        {
            logger.LogInformation("Graceful shutdown: every in-flight tool call finished inside the drain budget.");
            return;
        }

        logger.LogWarning(
            "Graceful shutdown: {RemainingCalls} tool call(s) still running after {DrainSeconds} s. Cancelling them; a write that was running ends Indeterminate and is not retried.",
            coordinator.InFlightCalls, budget.DrainSeconds);
        coordinator.ForceStop();
        if (!await WaitSafelyAsync(TimeSpan.FromSeconds(budget.ForceStopGraceSeconds), cancellationToken))
        {
            logger.LogError("Graceful shutdown: {RemainingCalls} tool call(s) had not recorded an outcome after {ForceStopGraceSeconds} s.",
                coordinator.InFlightCalls, budget.ForceStopGraceSeconds);
        }
    }

    private async Task<bool> WaitSafelyAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            return await coordinator.WaitForIdleAsync(timeout, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return coordinator.InFlightCalls == 0;
        }
    }
}
