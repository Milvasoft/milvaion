using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Secrets;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Triggers;

/// <summary>
/// Reads the project secrets an event trigger's settings name. Values are used for the connection only: never logged,
/// stored or returned.
/// </summary>
public sealed class EventTriggerSecrets(ISecretResolver secretResolver)
{
    /// <summary>
    /// The value of a secret of the trigger's project.
    /// </summary>
    /// <exception cref="EventTriggerException">The secret cannot be read, or secrets are turned off.</exception>
    public async Task<string> GetAsync(WorkflowTrigger trigger, string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var reference = $"{{{{secret:db:{name}}}}}";
        string value;

        try
        {
            value = await secretResolver.ResolveAsync(reference, trigger.ProjectId, cancellationToken);
        }
        catch (SecretResolutionException)
        {
            throw new EventTriggerException($"The secret '{name}' cannot be read.");
        }

        // With secrets turned off the reference comes back as it is.
        if (value == reference)
            throw new EventTriggerException($"The secret '{name}' cannot be read: secrets are turned off.");

        // Values are JSON-escaped for job data.
        return JsonSerializer.Deserialize<string>($"\"{value}\"");
    }
}

/// <summary>
/// Something an event trigger cannot do, told in words a user can act on. Kept as the trigger's last error.
/// </summary>
public sealed class EventTriggerException(string message, Exception inner = null) : Exception(message, inner);
