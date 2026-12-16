using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Infrastructure.Services.Triggers.Sources;

namespace Milvaion.Infrastructure.Services.Triggers;

/// <summary>
/// Drops the replication slot and publication a database trigger made for itself, so a deleted trigger does not keep
/// WAL on the database.
/// </summary>
public sealed class EventTriggerResources(EventTriggerSecrets secrets, IOptions<EventTriggerOptions> options, ILogger<EventTriggerResources> logger) : IEventTriggerResources
{
    /// <inheritdoc/>
    public async Task<string> ReleaseAsync(WorkflowTrigger trigger, CancellationToken cancellationToken)
    {
        if (trigger.Kind != WorkflowTriggerKind.Database)
            return null;

        try
        {
            var config = EventTriggerConfig.Read<DatabaseTriggerConfig>(trigger.Config);

            if (config.Slot != null && config.Publication != null)
                return null;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            var connection = await secrets.GetAsync(trigger, config.ConnectionSecret, timeout.Token);
            var error = await PostgresChangeConsumer.DropOwnAsync(trigger.Id, config, connection, options.Value.AllowPrivateAddresses, timeout.Token);

            return error == null ? null : $"The replication slot or publication of the trigger could not be dropped: {error}. Drop it on the database (milvaion_{trigger.Id:N}).";
        }
        catch (Exception ex) when (ex is EventTriggerException or FormatException or System.Text.Json.JsonException or OperationCanceledException)
        {
            logger.LogWarning("The replication slot of trigger {TriggerId} could not be dropped: {Error}", trigger.Id, ex.Message);

            return $"The replication slot or publication of the trigger could not be dropped: {ex.Message} Drop milvaion_{trigger.Id:N} on the database, or it keeps WAL.";
        }
    }
}
