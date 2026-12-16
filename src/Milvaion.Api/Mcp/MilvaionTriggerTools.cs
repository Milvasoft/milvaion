using MediatR;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Domain.Enums;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Types.Structs;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json.Nodes;

namespace Milvaion.Api.Mcp;

/// <summary>
/// MCP tools covering workflow triggers: webhooks, flow, polling, mail, queue (RabbitMQ, Kafka, SQS, Service Bus, MQTT,
/// NATS, Redis Streams, Pub/Sub), file (SFTP, S3, Azure Blob, GCS), database changes, WebSockets, forms, chats and endpoints.
/// </summary>
/// <remarks>
/// Every tool sends the same MediatR request the REST API uses, so the settings are checked by the same rules, and the
/// tools need the permissions the API endpoints need.
/// </remarks>
[McpServerToolType]
public class MilvaionTriggerTools(IMediator mediator, McpPermissionGuard guard)
{
    private const string _kinds = "webhook, flow, polling, email, queue, file, form, chat, endpoint, database or webSocket";

    private const string _settingsHelp =
        "Settings by kind (JSON, camelCase; secrets are always NAMES of project secrets, never values). " +
        "flow: { sourceType: job|workflow, sourceId, states: [success, failure, timeout, cancelled, partial] }. " +
        "polling: { intervalSeconds, source: http|job|connector, http: { url, method, headers, secretHeaders, body }, jobId, connector, dedupeKey }. " +
        "email: { host, port, security: ssl|starttls|none, username, passwordSecret, folder, unseenOnly, afterProcessing }. " +
        "queue: { broker: rabbitmq|kafka|sqs|serviceBus|mqtt|nats|redisStreams|pubsub, connectionSecret, queue, ... } - " +
        "mqtt: url mqtt://host:1883, queue = topic filter, qos, username; nats: url nats://host:4222, queue = subject, stream (JetStream) and groupId; " +
        "redisStreams: connectionSecret = connection string, queue = stream key, groupId; pubsub: projectId, queue = subscription, connectionSecret = service account JSON key. " +
        "file: { protocol: sftp|s3|azureBlob|gcs, bucket (container for azureBlob), prefix, pattern, connectionSecret (azureBlob connection string, gcs key JSON), intervalSeconds, afterProcessing }. " +
        "database: { engine: postgres, connectionSecret (a PostgreSQL connection string), tables: [schema.table], operations: [insert, update, delete, truncate] } - the server needs wal_level=logical. " +
        "webSocket: { url wss://..., headers, secretHeaders, initialMessages, reconnectMinSeconds, reconnectMaxSeconds }. " +
        "Every event trigger also takes condition ({{ ... }} expression over input) and inputTemplate. Stream kinds (queue, database, webSocket) take mode perMessage|batch, batchSize, maxConcurrentRuns.";

    private readonly IMediator _mediator = mediator;
    private readonly McpPermissionGuard _guard = guard;

    /// <summary>
    /// Lists the triggers of a workflow.
    /// </summary>
    [McpServerTool(Name = "list_triggers", ReadOnly = true)]
    [Description("Lists the triggers of a workflow with their kind, settings, whether they are on, when they last fired, how often, and the last error of event triggers. Use list_workflows to find the workflow id.")]
    public async Task<object> ListTriggersAsync(
        [Description("The workflow's GUID id.")] Guid workflowId,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Detail);

        var response = await _mediator.Send(new GetWorkflowTriggersQuery { WorkflowId = workflowId }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(Message(response, "The triggers could not be listed."));

        return new { workflowId, triggers = response.Data };
    }

    /// <summary>
    /// Creates a trigger.
    /// </summary>
    [McpServerTool(Name = "create_trigger")]
    [Description("Creates a trigger that starts runs of a workflow. " + _settingsHelp + " A webhook, form or chat returns its token and path once, in this answer only: tell the user to keep it.")]
    public async Task<object> CreateTriggerAsync(
        [Description("The workflow's GUID id.")] Guid workflowId,
        [Description("Name, at most 100 characters.")] string name,
        [Description("Kind: " + _kinds + ".")] string kind,
        [Description("Settings of the kind as a JSON object; see the tool description. Not needed for a plain webhook.")] JsonObject config = null,
        [Description("Name of the project secret webhook or endpoint requests are signed with.")] string secretName = null,
        [Description("Runs started (or requests accepted) per minute, 1 to 10000. Default 60.")] int rateLimitPerMinute = 60,
        [Description("Seconds a webhook request waits for its run, 1 to 60. Omit to answer at once.")] int? responseTimeoutSeconds = null,
        [Description("Whether it starts on. Default true.")] bool isEnabled = true,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);
        _guard.Require(PermissionCatalog.WorkflowManagement.Trigger);

        var response = await _mediator.Send(new CreateWorkflowTriggerCommand
        {
            WorkflowId = workflowId,
            Name = name,
            Kind = ParseKind(kind),
            Config = config,
            SecretName = secretName,
            RateLimitPerMinute = rateLimitPerMinute,
            ResponseTimeoutSeconds = responseTimeoutSeconds,
            IsEnabled = isEnabled,
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(Message(response, "The trigger could not be created."));

        return new
        {
            triggerId = response.Data.Id,
            token = response.Data.Token,
            path = response.Data.Path,
            message = response.Data.Token == null
                ? "Trigger created. Event triggers start looking for events within a few seconds; list_triggers shows the last error if the source cannot be reached."
                : "Trigger created. The token is shown only now: give it to the user to keep.",
        };
    }

    /// <summary>
    /// Changes a trigger.
    /// </summary>
    [McpServerTool(Name = "update_trigger", Idempotent = true)]
    [Description("Changes a trigger. Only the fields given change; the kind cannot. config replaces the whole settings object (read it with list_triggers first and send it back changed). " + _settingsHelp)]
    public async Task<object> UpdateTriggerAsync(
        [Description("The trigger's GUID id, from list_triggers.")] Guid triggerId,
        [Description("New name.")] string name = null,
        [Description("Turn it on or off.")] bool? isEnabled = null,
        [Description("New settings, the whole object.")] JsonObject config = null,
        [Description("New signing secret name of a webhook or endpoint; an empty text removes it.")] string secretName = null,
        [Description("Runs per minute, 1 to 10000.")] int? rateLimitPerMinute = null,
        [Description("Seconds a webhook request waits for its run, 1 to 60.")] int? responseTimeoutSeconds = null,
        [Description("Forget what an event trigger has seen (its watermark, handled files and values), so they fire again.")] bool resetState = false,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);
        _guard.Require(PermissionCatalog.WorkflowManagement.Trigger);

        var command = new UpdateWorkflowTriggerCommand { TriggerId = triggerId, ResetState = resetState };

        if (name != null)
            command.Name = new UpdateProperty<string> { Value = name, IsUpdated = true };

        if (isEnabled != null)
            command.IsEnabled = new UpdateProperty<bool> { Value = isEnabled.Value, IsUpdated = true };

        if (config != null)
            command.Config = new UpdateProperty<JsonObject> { Value = config, IsUpdated = true };

        if (secretName != null)
            command.SecretName = new UpdateProperty<string> { Value = secretName.Length == 0 ? null : secretName, IsUpdated = true };

        if (rateLimitPerMinute != null)
            command.RateLimitPerMinute = new UpdateProperty<int> { Value = rateLimitPerMinute.Value, IsUpdated = true };

        if (responseTimeoutSeconds != null)
            command.ResponseTimeoutSeconds = new UpdateProperty<int?> { Value = responseTimeoutSeconds, IsUpdated = true };

        var response = await _mediator.Send(command, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(Message(response, "The trigger could not be changed."));

        return new { triggerId, message = "Trigger changed." };
    }

    /// <summary>
    /// Deletes a trigger.
    /// </summary>
    [McpServerTool(Name = "delete_trigger", Destructive = true)]
    [Description("Deletes a trigger. A database trigger's replication slot and publication that it made are dropped with it. Ask the user before deleting.")]
    public async Task<object> DeleteTriggerAsync(
        [Description("The trigger's GUID id, from list_triggers.")] Guid triggerId,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);

        var response = await _mediator.Send(new DeleteWorkflowTriggerCommand { TriggerId = triggerId }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(Message(response, "The trigger could not be deleted."));

        var note = response.Messages?.Select(m => m.Message).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));

        return new { triggerId, message = note ?? "Trigger deleted." };
    }

    /// <summary>
    /// The kind named by a text, as the API names it.
    /// </summary>
    /// <exception cref="McpException">It is not a kind.</exception>
    public static WorkflowTriggerKind ParseKind(string kind)
        => Enum.TryParse<WorkflowTriggerKind>(kind?.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !int.TryParse(kind, out _)
            ? parsed
            : throw new McpException($"'{kind}' is not a trigger kind. Use one of: {_kinds}.");

    private static string Message<T>(Response<T> response, string fallback)
        => response.Messages?.Select(m => m.Message).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? fallback;
}
