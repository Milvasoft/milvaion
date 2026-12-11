using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Globalization;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// Events of external schedulers (Quartz, Hangfire) that reach the API over the gateway, for installations without a
/// broker. They go into the same queues a broker would carry, with the project of the caller's API key in a header, and
/// <see cref="BackgroundServices.ExternalJobTrackerService"/> handles them as usual.
/// </summary>
public sealed partial class WorkerGatewayService
{
    /// <summary>
    /// Header with the project of the API key that sent an external event. Only the gateway writes it: workers reach the
    /// PostgreSQL queues through the gateway alone.
    /// </summary>
    public const string ProjectHeader = "milvaion-project-id";

    /// <summary>
    /// Queues the registrations of external jobs. Jobs whose id belongs to a job of another project are refused, so a key
    /// cannot take over or change another project's jobs. Returns how many were accepted.
    /// </summary>
    public async Task<int> ExternalRegistrationsAsync(GatewayCaller caller, List<ExternalJobRegistrationMessage> messages, CancellationToken cancellationToken)
    {
        var foreign = await GetForeignExternalJobIdsAsync(caller, [.. messages.Select(m => m.ExternalJobId)], cancellationToken);
        var accepted = messages.Where(m => !foreign.Contains(m.ExternalJobId)).ToList();

        foreach (var id in foreign)
            _logger.Warning("Refused external job registration {ExternalJobId}: a job of another project has this id", id);

        return await PublishExternalAsync(caller, WorkerConstant.Queues.ExternalJobRegistration, accepted, cancellationToken);
    }

    /// <summary>
    /// Queues occurrence events of external jobs, except those of jobs of another project. Returns how many were accepted.
    /// </summary>
    public async Task<int> ExternalOccurrencesAsync(GatewayCaller caller, List<ExternalJobOccurrenceMessage> messages, CancellationToken cancellationToken)
    {
        var foreign = await GetForeignExternalJobIdsAsync(caller, [.. messages.Select(m => m.ExternalJobId)], cancellationToken);
        var accepted = messages.Where(m => !foreign.Contains(m.ExternalJobId)).ToList();

        if (accepted.Count < messages.Count)
            _logger.Warning("Refused {Count} external occurrence events of jobs of another project", messages.Count - accepted.Count);

        return await PublishExternalAsync(caller, WorkerConstant.Queues.ExternalJobOccurrence, accepted, cancellationToken);
    }

    /// <summary>
    /// The project an external event was sent for, or null when it did not come through the gateway.
    /// </summary>
    public static int? ReadProject(IDictionary<string, object> headers)
        => headers != null
           && headers.TryGetValue(ProjectHeader, out var value)
           && int.TryParse(value is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var projectId)
           && projectId > 0
            ? projectId
            : null;

    private async Task<HashSet<string>> GetForeignExternalJobIdsAsync(GatewayCaller caller, List<string> externalJobIds, CancellationToken cancellationToken)
    {
        var ids = externalJobIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();

        if (ids.Count == 0)
            return [];

        // The project is compared below, so the query must see every project.
        using var system = projectContext.EnterSystemScope();

        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var owners = await dbContext.ScheduledJobs.AsNoTracking()
                                    .Where(j => j.IsExternal && ids.Contains(j.ExternalJobId))
                                    .Select(j => new { j.ExternalJobId, j.ProjectId })
                                    .ToListAsync(cancellationToken);

        // The tracker updates the oldest job of an id, but any job of another project with it is reason enough to refuse.
        return [.. owners.Where(o => o.ProjectId != caller.ProjectId).Select(o => o.ExternalJobId)];
    }

    private async Task<int> PublishExternalAsync<T>(GatewayCaller caller, string queueName, List<T> messages, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string> { [ProjectHeader] = caller.ProjectId.ToString(CultureInfo.InvariantCulture) };

        foreach (var message in messages)
        {
            if (!await queue.PublishAsync(queueName, JsonSerializer.SerializeToUtf8Bytes(message), headers, null, null, 0, cancellationToken))
                throw new InvalidOperationException($"Queue '{queueName}' is not declared.");
        }

        return messages.Count;
    }
}
