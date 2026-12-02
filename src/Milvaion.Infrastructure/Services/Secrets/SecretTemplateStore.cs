using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.Services.Secrets;

/// <summary>
/// <see cref="ISecretTemplateStore"/> on the shared key-value store. Only templates are stored here, never resolved values.
/// </summary>
public class SecretTemplateStore(IKeyValueStore keyValues,
                                 IOptionsMonitor<SecretsOptions> secretsOptions,
                                 ILoggerFactory loggerFactory) : ISecretTemplateStore
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<SecretTemplateStore>();

    /// <inheritdoc/>
    public async Task SaveAsync(Guid occurrenceId, string template, CancellationToken cancellationToken = default)
    {
        try
        {
            var hours = Math.Max(1, secretsOptions.CurrentValue.TemplateRetentionHours);

            await keyValues.SetAsync(Key(occurrenceId), template, TimeSpan.FromHours(hours), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Could not save the job data template of occurrence {OccurrenceId}", occurrenceId);
        }
    }

    /// <inheritdoc/>
    public async Task<string> GetAsync(Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await keyValues.GetAsync(Key(occurrenceId), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Could not read the job data template of occurrence {OccurrenceId}", occurrenceId);

            return null;
        }
    }

    private static string Key(Guid occurrenceId) => $"secret_template:{occurrenceId}";
}
