using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Connectors;
using Milvaion.Application.Interfaces;
using Milvaion.Infrastructure.Persistence.Context;

namespace Milvaion.Infrastructure.Services.Connectors;

/// <summary>
/// Builds the request of a connector job from the connection of the occurrence's own project.
/// </summary>
public class ConnectorJobExpander(IServiceScopeFactory scopeFactory, IConnectorOAuthService oauthService = null) : IConnectorJobExpander
{
    /// <inheritdoc/>
    public async Task<ConnectorJobRequest> ExpandAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        if (job.JobNameInWorker != ConnectorJobData.JobName || ConnectorJobData.Parse(job.JobData) is not { } data)
            return null;

        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        // Dispatch runs outside any request, so the project is an explicit condition instead of the filter.
        var projectId = await dbContext.JobOccurrences.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                      .Where(o => o.Id == occurrenceId)
                                                      .Select(o => (int?)o.ProjectId)
                                                      .FirstOrDefaultAsync(cancellationToken) ?? job.ProjectId;

        var connection = await dbContext.ConnectorConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                             .AsNoTracking()
                                                             .FirstOrDefaultAsync(c => c.ProjectId == projectId && c.Name == data.Connection, cancellationToken)
                         ?? throw new ConnectorException($"This project has no connector connection named '{data.Connection}'. The job was not published to a worker.");

        if (!connection.IsEnabled)
            throw new ConnectorException($"The connector connection '{connection.Name}' is disabled, so the job was not published to a worker.");

        var connector = await FindAsync(dbContext, projectId, connection.ConnectorKey, data.Version, cancellationToken)
                        ?? throw new ConnectorException($"The connector '{connection.ConnectorKey}' has no {(data.Version is null ? "version" : $"version {data.Version}")}. The job was not published to a worker.");

        var action = connector.Actions.Find(a => a.Name == data.Action)
                     ?? throw new ConnectorException($"The connector '{connector.Key}' has no action '{data.Action}'. The job was not published to a worker.");

        var settings = connection.ToSettings();
        string accessToken = null;

        // The server refreshes an OAuth 2 sign-in; the worker gets only the access token.
        if (ConnectorRequestBuilder.AuthOf(connector, settings) is { Type: ConnectorAuthType.OAuth2 } auth)
            accessToken = await (oauthService ?? throw new ConnectorException("This server cannot sign connections in.")).GetAccessTokenAsync(connection, auth, cancellationToken);

        // A step with a policy is retried by the engine.
        return new ConnectorJobRequest(ConnectorRequestBuilder.Build(connector, action, settings, data.Input, withRetry: job.MaxWorkerRetries != 0, accessToken: accessToken), projectId);
    }

    internal static async Task<ConnectorDefinition> FindAsync(MilvaionDbContext dbContext, int projectId, string key, int? version, CancellationToken cancellationToken)
    {
        if (BuiltInConnectors.Find(key) is not null)
            return BuiltInConnectors.Find(key, version);

        var row = await dbContext.Connectors.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                            .AsNoTracking()
                                            .Where(c => c.ProjectId == projectId && c.Key == key && (version == null || c.Version == version))
                                            .OrderByDescending(c => c.Version)
                                            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
            return null;

        var definition = ConnectorConnectionRules.Read(row);

        // Only the connection decides where the secrets of an imported connector go.
        definition.BaseUrl = null;

        return definition;
    }
}
