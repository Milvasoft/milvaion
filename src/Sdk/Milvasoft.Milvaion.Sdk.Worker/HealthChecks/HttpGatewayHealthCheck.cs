using Microsoft.Extensions.Diagnostics.HealthChecks;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;

namespace Milvasoft.Milvaion.Sdk.Worker.HealthChecks;

/// <summary>
/// Health check for the API's worker gateway, for HTTP workers.
/// </summary>
/// <param name="connectionMonitor">The connection monitor, which tracks the broker of the configured transport.</param>
public class HttpGatewayHealthCheck(IConnectionMonitor connectionMonitor) : IHealthCheck
{
    private readonly IConnectionMonitor _connectionMonitor = connectionMonitor;

    /// <inheritdoc/>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await _connectionMonitor.RefreshStatusAsync();

            // On HTTP the monitor's broker state is the gateway's.
            if (_connectionMonitor.IsRabbitMQHealthy)
            {
                return HealthCheckResult.Healthy("Worker gateway is reachable", new Dictionary<string, object>
                {
                    ["ConnectionStatus"] = "Connected"
                });
            }

            return HealthCheckResult.Unhealthy("Worker gateway is not available", null, new Dictionary<string, object>
            {
                ["ConnectionStatus"] = "Disconnected"
            });
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Worker gateway health check failed", ex, new Dictionary<string, object>
            {
                ["Error"] = ex.Message
            });
        }
    }
}
