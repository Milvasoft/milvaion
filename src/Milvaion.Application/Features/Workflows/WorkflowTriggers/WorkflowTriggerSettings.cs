using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers;

/// <summary>
/// The settings of a trigger of any kind, read and checked as the API checks them, for callers that do not go through
/// the API commands (Git sync).
/// </summary>
/// <param name="Config">The settings as stored; null for a webhook without a preset.</param>
/// <param name="SecretNames">Secrets of the project the settings name, the signing secret among them.</param>
/// <param name="SourceId">The job or workflow a flow trigger watches.</param>
/// <param name="Endpoint">The endpoint of an endpoint trigger.</param>
public sealed record WorkflowTriggerSettings(string Config, IReadOnlyList<string> SecretNames, Guid? SourceId, WorkflowEndpoint Endpoint)
{
    /// <summary>
    /// Reads and checks the settings of a kind.
    /// </summary>
    /// <param name="kind">Kind of the trigger.</param>
    /// <param name="config">Its settings; may be null for a webhook.</param>
    /// <param name="secretName">The signing secret of a webhook or endpoint, as its name.</param>
    /// <param name="errors">What is wrong; empty when they are good.</param>
    public static WorkflowTriggerSettings Check(WorkflowTriggerKind kind, JsonObject config, string secretName, out List<string> errors)
    {
        secretName = string.IsNullOrWhiteSpace(secretName) ? null : secretName.Trim().ToLowerInvariant();

        if (WorkflowTriggerPage.IsPage(kind))
        {
            var page = WorkflowTriggerPage.Parse(kind, config, out errors);

            if (secretName != null)
                errors.Add("secret: Only a webhook or an endpoint is signed.");

            return errors.Count > 0 ? null : new WorkflowTriggerSettings(page.ToJson(), [], null, null);
        }

        switch (kind)
        {
            case WorkflowTriggerKind.Endpoint:
                var endpoint = WorkflowEndpoint.Parse(config, out errors);

                return errors.Count > 0 ? null : new WorkflowTriggerSettings(endpoint.ToJson(), secretName == null ? [] : [secretName], null, endpoint);

            case WorkflowTriggerKind.Webhook:
                var preset = WebhookPresetConfig.Parse(config, out errors);

                if (preset != null && secretName == null)
                    errors.Add("secret: A webhook for a service needs its signing secret.");

                return errors.Count > 0 ? null : new WorkflowTriggerSettings(preset?.ToJson(), [.. (preset?.SecretNames ?? []).Prepend(secretName).Where(s => s != null).Distinct()], null, null);

            default:
                var settings = EventTriggerConfig.Parse(kind, config ?? [], out errors);

                if (secretName != null)
                    errors.Add("secret: Only a webhook or an endpoint is signed.");

                return errors.Count > 0 ? null : new WorkflowTriggerSettings(settings.ToJson(), [.. settings.SecretNames.Distinct()], (settings as FlowTriggerConfig)?.SourceId, null);
        }
    }
}
