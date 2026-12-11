using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Audit;
using Milvaion.Application.Features.AuditForwarders;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Audit;

/// <summary>
/// Delivers the sealed audit rows to the forwarders, in chain order.
/// </summary>
/// <remarks>
/// Each forwarder has a cursor, the chain index of the last row its destination accepted. A batch that is not accepted
/// leaves the cursor where it was and the forwarder backs off (5 seconds, doubling, at most 10 minutes), so nothing is
/// lost while the destination is down and nothing is sent twice after it accepted. A forwarder is delivered by one API
/// instance at a time, under a named lock.
/// </remarks>
public sealed class AuditForwardingService(MilvaionDbContext dbContext,
                                           IProjectContext projectContext,
                                           ISecretCipher cipher,
                                           ILockService lockService,
                                           IHttpClientFactory httpClientFactory,
                                           ILogger<AuditForwardingService> logger) : IAuditForwardingService
{
    /// <summary>Rows sent in one batch.</summary>
    public const int BatchSize = 200;

    private const int _maxBatchesPerPass = 25;
    private static readonly string _instanceId = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    /// <summary>
    /// How long a forwarder waits after <paramref name="failures"/> failures in a row.
    /// </summary>
    public static TimeSpan BackOff(int failures)
        => failures <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(600, 5 * Math.Pow(2, Math.Min(failures - 1, 10))));

    /// <inheritdoc/>
    public async Task<int> ForwardAsync(CancellationToken cancellationToken = default)
    {
        using var system = projectContext.EnterSystemScope();

        var now = DateTimeOffset.UtcNow;
        var forwarders = await dbContext.AuditForwarders.AsNoTracking().Where(f => f.Enabled).ToListAsync(cancellationToken);
        var delivered = 0;

        foreach (var forwarder in forwarders)
        {
            if (forwarder.LastAttemptAt is { } attempted && attempted + BackOff(forwarder.ConsecutiveFailures) > now)
                continue;

            var lockName = $"audit-forwarder:{forwarder.Id:N}";

            if (!await lockService.TryAcquireNamedLockAsync(lockName, _instanceId, TimeSpan.FromMinutes(5), cancellationToken))
                continue;

            try
            {
                delivered += await ForwardOneAsync(forwarder.Id, cancellationToken);
            }
            finally
            {
                await lockService.ReleaseNamedLockAsync(lockName, _instanceId, CancellationToken.None);
            }
        }

        return delivered;
    }

    /// <inheritdoc/>
    public async Task<string> TestAsync(AuditForwarderType type, AuditForwarderSettings settings, CancellationToken cancellationToken = default)
    {
        var test = new AuditEvent
        {
            Id = 0,
            ChainIndex = 0,
            Time = DateTimeOffset.UtcNow,
            Activity = UserActivity.TestAuditForwarder,
            UserName = "milvaion",
            ActorType = AuditActorType.System,
            Outcome = AuditOutcome.Success,
            TargetType = "AuditForwarder",
            Details = """{"reason":"Test event sent from the Milvaion panel. It is not part of the audit log."}"""
        };

        try
        {
            await AuditSenders.Create(type, settings, httpClientFactory).SendAsync([test], cancellationToken);

            return null;
        }
        catch (AuditDeliveryException ex)
        {
            return ex.Message;
        }
    }

    /// <inheritdoc/>
    public async Task<long> GetLastChainIndexAsync(CancellationToken cancellationToken = default)
    {
        using var system = projectContext.EnterSystemScope();

        return await dbContext.ActivityLogs.IgnoreQueryFilters().MaxAsync(l => l.ChainIndex, cancellationToken) ?? 0;
    }

    private async Task<int> ForwardOneAsync(Guid forwarderId, CancellationToken cancellationToken)
    {
        // Read again under the lock: another instance may have moved the cursor.
        var forwarder = await dbContext.AuditForwarders.AsNoTracking().FirstOrDefaultAsync(f => f.Id == forwarderId && f.Enabled, cancellationToken);

        if (forwarder is null)
            return 0;

        AuditForwarderSettings settings;

        try
        {
            settings = AuditForwarderRules.Decrypt(cipher, forwarder);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            await RecordFailureAsync(forwarder, "The settings cannot be decrypted: the encryption key changed. Save the forwarder again.", cancellationToken);
            return 0;
        }

        var sender = AuditSenders.Create(forwarder.Type, settings, httpClientFactory);
        var cursor = forwarder.LastForwardedChainIndex;
        var delivered = 0;

        for (var batch = 0; batch < _maxBatchesPerPass && !cancellationToken.IsCancellationRequested; batch++)
        {
            var rows = await dbContext.ActivityLogs.IgnoreQueryFilters()
                                                  .AsNoTracking()
                                                  .Where(l => l.ChainIndex != null && l.ChainIndex > cursor)
                                                  .OrderBy(l => l.ChainIndex)
                                                  .Take(BatchSize)
                                                  .ToListAsync(cancellationToken);

            if (rows.Count == 0)
                break;

            var events = rows.Select(AuditEvent.From).Where(settings.Accepts).ToList();

            if (events.Count > 0)
            {
                try
                {
                    await sender.SendAsync(events, cancellationToken);
                }
                catch (AuditDeliveryException ex)
                {
                    logger.LogWarning("Audit forwarder {Name} could not deliver: {Reason}", forwarder.Name, ex.Message);
                    await RecordFailureAsync(forwarder, ex.Message, cancellationToken);
                    return delivered;
                }
            }

            // Rows the filter skips move the cursor as well.
            cursor = rows[^1].ChainIndex!.Value;
            delivered += events.Count;

            await dbContext.AuditForwarders.Where(f => f.Id == forwarder.Id)
                                           .ExecuteUpdateAsync(s => s.SetProperty(f => f.LastForwardedChainIndex, cursor)
                                                                     .SetProperty(f => f.LastSuccessAt, DateTimeOffset.UtcNow)
                                                                     .SetProperty(f => f.LastAttemptAt, DateTimeOffset.UtcNow)
                                                                     .SetProperty(f => f.LastError, (string)null)
                                                                     .SetProperty(f => f.ConsecutiveFailures, 0), cancellationToken);

            if (rows.Count < BatchSize)
                break;
        }

        return delivered;
    }

    private Task RecordFailureAsync(AuditForwarder forwarder, string reason, CancellationToken cancellationToken)
    {
        var message = reason.Length <= 500 ? reason : reason[..500];

        return dbContext.AuditForwarders.Where(f => f.Id == forwarder.Id)
                                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LastAttemptAt, DateTimeOffset.UtcNow)
                                                                  .SetProperty(f => f.LastError, message)
                                                                  .SetProperty(f => f.ConsecutiveFailures, f => f.ConsecutiveFailures + 1), cancellationToken);
    }
}
