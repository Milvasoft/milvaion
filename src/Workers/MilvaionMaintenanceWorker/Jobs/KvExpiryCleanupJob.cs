using Dapper;
using Microsoft.Extensions.Options;
using MilvaionMaintenanceWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Npgsql;
using System.Text.Json;

namespace MilvaionMaintenanceWorker.Jobs;

/// <summary>
/// Deletes expired entries of the key/value store. Expired entries are already invisible to reads; this frees their rows.
/// Deletes in batches so a large backlog does not hold one long transaction.
/// Recommended schedule: Hourly.
/// </summary>
public class KvExpiryCleanupJob(IOptions<MaintenanceOptions> options) : IAsyncJobWithResult<string>
{
    private const int _batchSize = 5000;

    private readonly MaintenanceOptions _options = options.Value;

    public async Task<string> ExecuteAsync(IJobContext context)
    {
        context.LogInformation("[KV-EXPIRY-CLEANUP] Expired key/value entry cleanup started");

        await using var connection = new NpgsqlConnection(_options.DatabaseConnectionString);
        await connection.OpenAsync(context.CancellationToken);

        const string sql = @"DELETE FROM ""KvEntries"" WHERE ""Id"" IN (SELECT ""Id"" FROM ""KvEntries"" WHERE ""ExpiresAt"" <= now() LIMIT @batchSize)";

        var total = 0;

        try
        {
            while (!context.CancellationToken.IsCancellationRequested)
            {
                var deleted = await connection.ExecuteAsync(new CommandDefinition(sql, new { batchSize = _batchSize }, cancellationToken: context.CancellationToken));

                total += deleted;

                if (deleted < _batchSize)
                    break;
            }

            context.LogInformation($"[DONE] Expired key/value entry cleanup completed. Deleted entries: {total}");

            return JsonSerializer.Serialize(new { Success = true, DeletedCount = total });
        }
        catch (Exception ex)
        {
            context.LogError($"[ERROR] Expired key/value entry cleanup failed: {ex.Message}");
            throw;
        }
    }
}
