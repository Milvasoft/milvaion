namespace Milvaion.Application.Interfaces.Approvals;

/// <summary>
/// The approvals, as the approval links see them. Implemented by the workflow engine, which owns the records.
/// </summary>
public interface IApprovalRecordStore
{
    /// <summary>
    /// Reads an approval without changing anything. Null when there is none.
    /// </summary>
    /// <param name="approvalId">Id of the approval.</param>
    /// <param name="tokenId">Id of the link, to report whether it was used.</param>
    /// <param name="cancellationToken"></param>
    Task<ApprovalRecord> FindAsync(Guid approvalId, Guid tokenId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a decision and uses up its link, in one transaction. Returns false, and changes nothing, when the approval is
    /// no longer pending, has expired, or <see cref="ApprovalDecision.TokenId"/> was used before. Of two calls with the same
    /// token, at most one may return true, also across instances.
    /// </summary>
    Task<bool> TryRespondAsync(ApprovalDecision decision, CancellationToken cancellationToken = default);
}

/// <summary>
/// An approval that can be answered through a link.
/// </summary>
public sealed record ApprovalRecord
{
    /// <summary>Title.</summary>
    public string Title { get; init; }

    /// <summary>Message.</summary>
    public string Message { get; init; }

    /// <summary>True while it waits for an answer.</summary>
    public bool IsPending { get; init; }

    /// <summary>When it expires, UTC. Null when it does not.</summary>
    public DateTime? ExpiresAt { get; init; }

    /// <summary>True when the link was used before.</summary>
    public bool TokenUsed { get; init; }

    /// <summary>True when an answer needs a form.</summary>
    public bool RequiresForm { get; init; }
}

/// <summary>
/// An answer given through a link.
/// </summary>
public sealed record ApprovalDecision
{
    /// <summary>Id of the approval.</summary>
    public Guid ApprovalId { get; init; }

    /// <summary>Id of the link.</summary>
    public Guid TokenId { get; init; }

    /// <summary>Whom the link was made for. Not a sign-in: whoever holds the link can use it.</summary>
    public string Responder { get; init; }

    /// <summary>The answer.</summary>
    public bool Approved { get; init; }

    /// <summary>Comment.</summary>
    public string Comment { get; init; }

    /// <summary>Client address, for the audit record.</summary>
    public string IpAddress { get; init; }
}
