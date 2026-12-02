namespace Milvaion.Application.Interfaces.Approvals;

/// <summary>
/// Signed, expiring, single-use links that answer an approval without a sign-in. A link only opens a confirmation page;
/// opening it, or fetching it for a preview, never answers anything.
/// </summary>
public interface IApprovalLinkService
{
    /// <summary>
    /// Creates a link for one recipient. Null when <c>MilvaionAppUrl</c> is not configured, because a relative link leads nowhere.
    /// </summary>
    /// <param name="approvalId">Id of the approval.</param>
    /// <param name="responder">Whom it is for, at most 100 characters.</param>
    /// <param name="expiresAt">When it expires, UTC: the expiry of the approval.</param>
    string CreateUrl(Guid approvalId, string responder, DateTime expiresAt);

    /// <summary>
    /// Returns what the confirmation page shows, or null when the link cannot be used (any more). Changes nothing.
    /// </summary>
    Task<ApprovalLinkView> ViewAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Answers the approval. False when the link cannot be used (any more).
    /// </summary>
    Task<bool> RespondAsync(string token, bool approved, string comment, string ipAddress, CancellationToken cancellationToken = default);
}

/// <summary>
/// What the confirmation page shows.
/// </summary>
public sealed record ApprovalLinkView
{
    /// <summary>Title.</summary>
    public string Title { get; init; }

    /// <summary>Message.</summary>
    public string Message { get; init; }

    /// <summary>Whom the link was made for.</summary>
    public string Responder { get; init; }

    /// <summary>When it expires, UTC.</summary>
    public DateTime ExpiresAt { get; init; }

    /// <summary>True when approving needs a form, which the confirmation page does not have. Rejecting still works.</summary>
    public bool RequiresForm { get; init; }
}
