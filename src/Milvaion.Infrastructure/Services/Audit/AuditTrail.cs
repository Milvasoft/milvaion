using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Audit;
using Milvaion.Application.Interfaces;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Milvaion.Infrastructure.Services.Audit;

/// <summary>
/// Writes audit rows in a scope of their own, filled in from the current request.
/// </summary>
public sealed class AuditTrail(IHttpContextAccessor httpContextAccessor,
                               IServiceScopeFactory scopeFactory,
                               IProjectContext projectContext,
                               ILogger<AuditTrail> logger) : IAuditTrail
{
    /// <summary>Authentication scheme of API keys (ApiKeyAuthenticationDefaults in the API).</summary>
    public const string ApiKeyScheme = "ApiKey";

    private const string _apiKeyPrefix = "apikey:";
    private static readonly ConcurrentDictionary<string, (long Minute, int Count)> _throttle = new();

    /// <inheritdoc/>
    public async Task RecordAsync(AuditRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            var log = Build(record);

            if (record.ThrottlePerMinute > 0 && !Allow(log, record.ThrottlePerMinute))
                return;

            await using var scope = scopeFactory.CreateAsyncScope();

            using var system = scope.ServiceProvider.GetRequiredService<IProjectContext>().EnterSystemScope();

            var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

            dbContext.ActivityLogs.Add(log);

            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to write the audit log row of {Activity}.", record.Activity);
        }
    }

    /// <summary>
    /// The row for <paramref name="record"/>, with the caller, address and project of the current request.
    /// </summary>
    public ActivityLog Build(AuditRecord record)
    {
        var httpContext = httpContextAccessor.HttpContext;
        var principalName = httpContext?.User?.Identity?.IsAuthenticated == true ? httpContext.User.Identity.Name : null;

        return new ActivityLog
        {
            Activity = record.Activity,
            ActivityDate = DateTimeOffset.UtcNow,
            UserName = Cut(record.UserName ?? principalName ?? (httpContext is null ? "System" : "Anonymous"), 100),
            ActorType = record.ActorType ?? ActorOf(httpContext),
            IpAddress = AddressOf(httpContext),
            UserAgent = Cut(httpContext?.Request.Headers.UserAgent.ToString(), 256),
            TargetType = Cut(record.TargetType ?? AuditTargets.TypeOf(record.Activity), 64),
            TargetId = Cut(record.TargetId, 128),
            Outcome = record.Outcome,
            Details = AuditDetails.Build(record.Request, record.Reason),
            CorrelationId = Cut(Activity.Current?.TraceId.ToHexString() ?? httpContext?.TraceIdentifier, 64),
            ProjectId = record.ProjectId ?? ProjectOf()
        };
    }

    /// <summary>
    /// The kind of caller of a request.
    /// </summary>
    public static AuditActorType ActorOf(HttpContext httpContext)
    {
        if (AuditActorScope.Current is { } scoped)
            return scoped;

        if (httpContext is null)
            return AuditActorType.System;

        var identity = httpContext.User?.Identity;

        if (identity?.IsAuthenticated != true)
            return AuditActorType.Anonymous;

        if (httpContext.Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase))
            return AuditActorType.Mcp;

        if (string.Equals(identity.AuthenticationType, ApiKeyScheme, StringComparison.Ordinal) || identity.Name?.StartsWith(_apiKeyPrefix, StringComparison.OrdinalIgnoreCase) == true)
            return AuditActorType.ApiKey;

        return AuditActorType.User;
    }

    private int? ProjectOf()
    {
        try
        {
            return projectContext.Kind == ProjectScopeKind.Resolved ? projectContext.ProjectId : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string AddressOf(HttpContext httpContext)
    {
        var address = httpContext?.Connection.RemoteIpAddress;

        if (address is null)
            return null;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        return address.ToString();
    }

    private static bool Allow(ActivityLog log, int perMinute)
    {
        var minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
        var key = $"{log.Activity}|{log.UserName}|{log.IpAddress}|{log.TargetId}";

        // Old minutes are dropped now and then, so the map stays small under a flood of distinct callers.
        if (_throttle.Count > 10_000)
            foreach (var stale in _throttle.Where(e => e.Value.Minute != minute).Select(e => e.Key).ToList())
                _throttle.TryRemove(stale, out _);

        var entry = _throttle.AddOrUpdate(key, _ => (minute, 1), (_, current) => current.Minute == minute ? (minute, current.Count + 1) : (minute, 1));

        return entry.Count <= perMinute;
    }

    private static string Cut(string value, int max) => string.IsNullOrEmpty(value) ? null : value.Length <= max ? value : value[..max];
}
