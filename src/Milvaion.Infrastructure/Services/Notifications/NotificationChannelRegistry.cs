using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Features.NotificationChannels;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <inheritdoc cref="INotificationChannelRegistry"/>
public sealed class NotificationChannelRegistry(IServiceScopeFactory scopeFactory,
                                                ISecretCipher cipher,
                                                NotificationChannelFactory factory,
                                                IEnumerable<IAlertChannel> configuredChannels,
                                                ISignalBus signals,
                                                ILogger<NotificationChannelRegistry> logger)
    : InvalidatedCache<IReadOnlyList<ResolvedNotificationChannel>>("milvaion:notification-channels:invalidated", signals, logger), INotificationChannelRegistry
{
    /// <inheritdoc/>
    public Task<IReadOnlyList<ResolvedNotificationChannel>> GetAllAsync(CancellationToken cancellationToken = default) => GetAsync(cancellationToken);

    /// <inheritdoc/>
    public async Task<INotificationChannel> FindAsync(string name, int? projectId, CancellationToken cancellationToken = default)
    {
        // First, so that they work while the database does not. A panel channel cannot take one of these names.
        var configured = configuredChannels.FirstOrDefault(c => string.Equals(c.ChannelName, name, StringComparison.OrdinalIgnoreCase));

        if (configured is not null)
            return configured.CanSend() ? new AlertChannelAdapter(configured.ChannelName, configured, (configured as Alerting.Channels.EmailAlertChannel)?.Recipients) : null;

        return Pick(await GetAsync(cancellationToken), name, projectId);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<INotificationChannel>> GetForAlertAsync(IReadOnlyCollection<string> names, int? projectId, CancellationToken cancellationToken = default)
    {
        var channels = await GetAsync(cancellationToken);

        var named = names.Select(name => Pick(channels, name, projectId)).Where(channel => channel is not null);
        var ofProject = channels.Where(c => projectId is not null && c.ProjectId == projectId && c.Carries(projectId)).Select(c => c.Channel);

        return [.. named.Concat(ofProject).Distinct()];
    }

    private static INotificationChannel Pick(IReadOnlyList<ResolvedNotificationChannel> channels, string name, int? projectId)
    {
        // The global channel first: a project must not be able to take over messages meant for it by using its name.
        return channels.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) && c.Carries(projectId))
                       .OrderBy(c => c.ProjectId is not null)
                       .FirstOrDefault()?.Channel;
    }

    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<ResolvedNotificationChannel>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        // Loaded by whichever request comes first, but for every project.
        var rows = await dbContext.NotificationChannels.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken);

        return [.. rows.Select(Resolve)];
    }

    private ResolvedNotificationChannel Resolve(NotificationChannel row)
    {
        NotificationChannelSettings settings = null;
        INotificationChannel channel = null;

        try
        {
            settings = NotificationChannelRules.Decrypt(cipher, row);
            channel = factory.Create(row.Type, row.Name, settings, row.ProjectId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            // JSON errors can quote the document, which holds secrets.
            Logger.LogWarning("The settings of notification channel {Name} could not be read, so it cannot be used: {Reason}", row.Name, ex is JsonException ? "invalid format" : ex.Message);
        }

        return new ResolvedNotificationChannel
        {
            Id = row.Id,
            ProjectId = row.ProjectId,
            Type = row.Type,
            Name = row.Name,
            Enabled = row.Enabled,
            Settings = settings,
            Channel = channel
        };
    }
}
