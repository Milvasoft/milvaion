using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Ai;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Ai;

/// <summary>
/// Reads the connection of the job's own project and adds its settings to the job data.
/// </summary>
public class AiJobConnectionExpander(IServiceScopeFactory scopeFactory, IAiBudgetGuard budgetGuard) : IAiJobConnectionExpander
{
    // Relaxed escaping: an escaped character inside a secret reference would stop it from being recognised.
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <inheritdoc/>
    public async Task<AiJobExpansion> ExpandAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        if (job.JobNameInWorker != AiJobConnection.JobName)
            return new AiJobExpansion(job.JobData, job.ProjectId);

        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        // Dispatch runs outside any request, so the project is an explicit condition instead of the filter.
        var occurrence = await dbContext.JobOccurrences
                                        .IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                        .Where(o => o.Id == occurrenceId)
                                        .Select(o => new { o.ProjectId, WorkflowId = (Guid?)o.WorkflowRun.WorkflowId })
                                        .FirstOrDefaultAsync(cancellationToken);

        var projectId = occurrence?.ProjectId ?? job.ProjectId;
        var jobData = job.JobData;
        AiConnection connection = null;

        if (ParseNamingData(job.JobData, out var name) is { } data)
        {
            connection = await dbContext.AiConnections
                                        .IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                        .AsNoTracking()
                                        .FirstOrDefaultAsync(c => c.ProjectId == projectId && c.Name == name, cancellationToken);

            jobData = Expand(data, connection);
        }

        await budgetGuard.EnsureAllowedAsync(projectId, occurrence?.WorkflowId, connection.HasPrices(), cancellationToken);

        return new AiJobExpansion(jobData, projectId);
    }

    /// <summary>
    /// The job data when it names a connection, otherwise null.
    /// </summary>
    internal static JsonObject ParseNamingData(string jobData, out string name)
    {
        name = null;

        // Cheap enough for every dispatch.
        if (string.IsNullOrWhiteSpace(jobData) || !jobData.Contains(AiJobConnection.NameProperty, StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            if (JsonNode.Parse(jobData) is not JsonObject data)
                return null;

            if (data.FirstOrDefault(p => p.Key.Equals(AiJobConnection.NameProperty, StringComparison.OrdinalIgnoreCase)).Value is not JsonValue value || !value.TryGetValue<string>(out var text))
                return null;

            if (string.IsNullOrWhiteSpace(text))
                return null;

            name = text.Trim().ToLowerInvariant();

            return data;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // Malformed data (or a repeated property) is the worker's to report, as before.
            return null;
        }
    }

    /// <summary>
    /// Adds the settings of <paramref name="connection"/>. Settings already in the data are dropped: they can only have been
    /// typed in, and would otherwise pass for the connection's.
    /// </summary>
    internal static string Expand(JsonObject data, AiConnection connection)
    {
        foreach (var key in data.Select(p => p.Key).Where(k => k.Equals(AiJobConnection.SettingsProperty, StringComparison.OrdinalIgnoreCase)).ToList())
            data.Remove(key);

        // No such connection in the project: the worker looks in its own AiConfig.
        if (connection == null)
            return JsonSerializer.Serialize(data, _jsonOptions);

        if (!connection.IsEnabled)
            throw new AiConnectionException($"The AI connection '{connection.Name}' is disabled, so the job was not published to a worker.");

        data[AiJobConnection.SettingsProperty] = JsonSerializer.SerializeToNode(connection.ToProviderConfig(connection.KeyReference()), _jsonOptions);

        return JsonSerializer.Serialize(data, _jsonOptions);
    }
}
