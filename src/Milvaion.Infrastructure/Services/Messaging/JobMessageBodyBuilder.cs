using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Connectors;
using System.Text;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Messaging;

/// <summary>
/// Serializes a job for its worker, the same way for every transport.
/// </summary>
public sealed class JobMessageBodyBuilder(ISecretResolver secretResolver = null, ISecretTemplateStore templateStore = null, IAiJobConnectionExpander connectionExpander = null, IConnectorJobExpander connectorExpander = null)
{
    private readonly ISecretResolver _secretResolver = secretResolver;
    private readonly ISecretTemplateStore _templateStore = templateStore;
    private readonly IAiJobConnectionExpander _connectionExpander = connectionExpander;
    private readonly IConnectorJobExpander _connectorExpander = connectorExpander;

    /// <summary>
    /// Serializer settings of job messages.
    /// </summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Serializes the job for the worker, with the connector action, the AI connection and the secret references in its job data resolved.
    /// </summary>
    /// <remarks>
    /// The job object itself is never changed: it may be the cached or tracked instance, and anything written
    /// to it could end up in Redis or the database. The resolved data exists only in the returned bytes.
    /// </remarks>
    /// <exception cref="SecretResolutionException">A referenced secret could not be resolved, the AI connection is disabled or an AI budget is used up.</exception>
    public async Task<byte[]> BuildAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken)
    {
        var resolved = await ResolveJobDataAsync(job, occurrenceId, cancellationToken);

        if (resolved == null)
            return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(job, JsonOptions));

        if (_templateStore != null)
            await _templateStore.SaveAsync(occurrenceId, job.JobData, cancellationToken);

        var node = JsonSerializer.SerializeToNode(job, JsonOptions)!.AsObject();

        node["jobData"] = resolved;

        return Encoding.UTF8.GetBytes(node.ToJsonString(JsonOptions));
    }

    /// <summary>
    /// The job data with the AI connection and the secret references resolved. Null when there is nothing to resolve.
    /// </summary>
    /// <exception cref="SecretResolutionException">A referenced secret could not be resolved, the AI connection is disabled or an AI budget is used up.</exception>
    public async Task<string> ResolveJobDataAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken)
    {
        if (_connectorExpander != null && await _connectorExpander.ExpandAsync(job, occurrenceId, cancellationToken) is { } request)
            return await ResolveConnectorRequestAsync(request, cancellationToken);

        var (jobData, projectId) = _connectionExpander == null
            ? new AiJobExpansion(job.JobData, job.ProjectId)
            : await _connectionExpander.ExpandAsync(job, occurrenceId, cancellationToken);

        var expanded = jobData != job.JobData;

        if (!expanded && (_secretResolver == null || !SecretReferences.ContainsReference(jobData)))
            return null;

        var resolved = _secretResolver == null ? jobData : await _secretResolver.ResolveAsync(jobData, projectId, cancellationToken);

        // With secret references switched off the key of the connection stays a reference; the provider must not be sent that.
        if (expanded && SecretReferences.Find(resolved).Except(SecretReferences.Find(job.JobData)).Any())
            throw new AiConnectionException("Secret references are disabled on this server, so the key of the AI connection cannot be read. The job was not published to a worker.");

        return resolved;
    }

    private async Task<string> ResolveConnectorRequestAsync(ConnectorJobRequest request, CancellationToken cancellationToken)
    {
        var resolved = _secretResolver == null ? request.JobData : await _secretResolver.ResolveAsync(request.JobData, request.ProjectId, cancellationToken);

        // The target must not be sent a reference in place of a key.
        if (SecretReferences.ContainsReference(request.JobData) && resolved == request.JobData)
            throw new ConnectorException("Secret references are disabled on this server, so the secrets of the connection cannot be read. The job was not published to a worker.");

        return resolved;
    }
}
