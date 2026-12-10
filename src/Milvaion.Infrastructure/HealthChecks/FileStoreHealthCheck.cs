using Microsoft.Extensions.Diagnostics.HealthChecks;
using Milvaion.Application.Interfaces.Files;

namespace Milvaion.Infrastructure.HealthChecks;

/// <summary>
/// Checks that the file store answers. Degraded rather than unhealthy when it does not: jobs keep running, only files fail.
/// </summary>
public class FileStoreHealthCheck(IFileStore store) : IHealthCheck
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc/>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, object> { ["Provider"] = store.Name };

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_timeout);

            await store.CheckHealthAsync(timeout.Token);

            return HealthCheckResult.Healthy($"{store.Name} file store is reachable", data);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Degraded($"{store.Name} file store is not reachable", ex, data);
        }
    }
}
