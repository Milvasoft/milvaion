namespace Milvaion.Application.Audit;

/// <summary>
/// Writes rows of the audit log (the activity log). The caller, its address, user agent, project and the trace id of the
/// request are filled in from the current request.
/// </summary>
/// <remarks>
/// A row is written in a scope of its own, so it is kept even when the transaction of the request is rolled back, and a
/// failure to write it never fails the request.
/// </remarks>
public interface IAuditTrail
{
    /// <summary>
    /// Writes <paramref name="record"/>. Never throws, except for cancellation.
    /// </summary>
    Task RecordAsync(AuditRecord record, CancellationToken cancellationToken = default);
}

/// <summary>
/// What to write to the audit log. Everything not given is taken from the current request.
/// </summary>
public sealed record AuditRecord
{
    /// <summary>The activity.</summary>
    public UserActivity Activity { get; init; }

    /// <summary>Whether it succeeded, was refused or failed.</summary>
    public AuditOutcome Outcome { get; init; } = AuditOutcome.Success;

    /// <summary>Name of the caller. Null for the signed-in principal of the request.</summary>
    public string UserName { get; init; }

    /// <summary>Kind of caller. Null to tell it from the request.</summary>
    public AuditActorType? ActorType { get; init; }

    /// <summary>Kind of the record the activity was about. Null to guess it from <see cref="Activity"/>.</summary>
    public string TargetType { get; init; }

    /// <summary>Id of the record the activity was about.</summary>
    public string TargetId { get; init; }

    /// <summary>The request, written to the details with its secrets masked. Null to leave it out.</summary>
    public object Request { get; init; }

    /// <summary>Why it was refused or failed.</summary>
    public string Reason { get; init; }

    /// <summary>Project of the activity. Null for the project of the request.</summary>
    public int? ProjectId { get; init; }

    /// <summary>
    /// Writes at most this many rows a minute per activity, caller, address and target; 0 for no limit. For events an
    /// anonymous caller can cause at will (failed logins, rejected keys, refused requests), so they cannot flood the log.
    /// </summary>
    public int ThrottlePerMinute { get; init; }
}

/// <summary>
/// Marks the code that runs inside it as done by a given kind of caller, such as the AI assistant calling tools for a user.
/// </summary>
public static class AuditActorScope
{
    private static readonly AsyncLocal<AuditActorType?> _current = new();

    /// <summary>The kind of caller of the code running now, or null when no scope is open.</summary>
    public static AuditActorType? Current => _current.Value;

    /// <summary>Opens a scope until the returned value is disposed.</summary>
    public static IDisposable Enter(AuditActorType actorType)
    {
        var previous = _current.Value;

        _current.Value = actorType;

        return new Restore(previous);
    }

    private sealed class Restore(AuditActorType? previous) : IDisposable
    {
        public void Dispose() => _current.Value = previous;
    }
}
