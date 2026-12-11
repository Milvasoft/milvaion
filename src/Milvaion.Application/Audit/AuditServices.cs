namespace Milvaion.Application.Audit;

/// <summary>
/// The tamper-evident chain of the audit log: sealing new rows and checking the chain.
/// </summary>
public interface IAuditChainService
{
    /// <summary>
    /// Seals the rows written since the last pass, oldest first. Returns how many were sealed; 0 when another instance holds the sealer lock.
    /// </summary>
    Task<int> SealAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Recomputes the chain from its first row to its last and reports the first break.
    /// </summary>
    Task<AuditChainReport> VerifyAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Result of a chain check.
/// </summary>
public sealed record AuditChainReport
{
    /// <summary>True when every sealed row is intact and follows the one before it.</summary>
    public bool Valid { get; init; }

    /// <summary>Sealed rows checked.</summary>
    public long CheckedRows { get; init; }

    /// <summary>Chain index of the first row (rows before it were removed by retention).</summary>
    public long? FirstChainIndex { get; init; }

    /// <summary>Chain index of the last row.</summary>
    public long? LastChainIndex { get; init; }

    /// <summary>Rows written but not sealed yet; they are sealed within seconds.</summary>
    public long UnsealedRows { get; init; }

    /// <summary>Chain index of the first broken row.</summary>
    public long? BrokenAtChainIndex { get; init; }

    /// <summary>Id of the first broken row.</summary>
    public int? BrokenRowId { get; init; }

    /// <summary>What is wrong with it.</summary>
    public string Problem { get; init; }

    /// <summary>When the check ran.</summary>
    public DateTimeOffset CheckedAt { get; init; }
}

/// <summary>
/// Delivery of the audit log to the forwarders.
/// </summary>
public interface IAuditForwardingService
{
    /// <summary>
    /// Delivers the sealed rows each enabled forwarder has not accepted yet. Forwarders in back-off are skipped. Returns the rows delivered.
    /// </summary>
    Task<int> ForwardAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends one test event with the given settings. Returns null when it was accepted, otherwise why not.
    /// </summary>
    Task<string> TestAsync(AuditForwarderType type, AuditForwarderSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chain index of the last sealed row: where a new forwarder that skips the history starts.
    /// </summary>
    Task<long> GetLastChainIndexAsync(CancellationToken cancellationToken = default);
}
