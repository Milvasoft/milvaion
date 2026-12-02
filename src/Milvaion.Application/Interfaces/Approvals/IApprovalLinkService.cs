namespace Milvaion.Application.Interfaces.Approvals;

/// <summary>
/// Signed, expiring, single-use links to an approval. Opening a link, or fetching it for a preview, never answers anything
/// and never uses it up. Answering needs a signed-in user with one of the approver roles, unless the approval lets whoever
/// holds the link answer.
/// </summary>
public interface IApprovalLinkService
{
    /// <summary>
    /// Creates a link for one message. Null when <c>MilvaionAppUrl</c> is not configured, because a relative link leads nowhere.
    /// </summary>
    /// <param name="approvalId">Id of the approval.</param>
    /// <param name="channel">Name of the channel the message goes through.</param>
    /// <param name="address">
    /// Whom it goes to: an e-mail address, a chat name. The holder of the link can read it, so never a webhook address.
    /// </param>
    /// <param name="expiresAt">When it expires, UTC: the expiry of the approval.</param>
    string CreateUrl(Guid approvalId, string channel, string address, DateTime expiresAt);

    /// <summary>
    /// What a visitor who is not signed in sees, or null when the link cannot be used (any more). Without
    /// <see cref="ApprovalRecord.AllowWithoutSignIn"/> that is only that a sign-in is needed. Changes nothing.
    /// </summary>
    Task<ApprovalLinkView> ViewAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// What a signed-in user sees. The view is null unless the outcome is <see cref="ApprovalLinkOutcome.Accepted"/>. Changes nothing.
    /// </summary>
    Task<(ApprovalLinkOutcome Outcome, ApprovalLinkView View)> OpenAsync(string token, int userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Answers as a signed-in user. The role is checked again.
    /// </summary>
    Task<ApprovalLinkOutcome> RespondAsUserAsync(string token, int userId, string userName, ApprovalAnswer answer, CancellationToken cancellationToken = default);

    /// <summary>
    /// Answers without a sign-in. Refused unless the approval allows it.
    /// </summary>
    Task<ApprovalLinkOutcome> RespondAsLinkAsync(string token, ApprovalAnswer answer, CancellationToken cancellationToken = default);
}

/// <summary>
/// An answer.
/// </summary>
/// <param name="Approved">Approved or rejected.</param>
/// <param name="Comment">Comment.</param>
/// <param name="IpAddress">Client address, for the audit record.</param>
public sealed record ApprovalAnswer(bool Approved, string Comment, string IpAddress);

/// <summary>
/// What came of using a link.
/// </summary>
public enum ApprovalLinkOutcome
{
    /// <summary>Accepted.</summary>
    Accepted = 0,

    /// <summary>The link cannot be used (any more).</summary>
    Unusable = 1,

    /// <summary>The user holds none of the approver roles.</summary>
    NotAllowed = 2,

    /// <summary>The approval needs a signed-in user.</summary>
    SignInRequired = 3
}

/// <summary>
/// What the page of a link shows.
/// </summary>
public sealed record ApprovalLinkView
{
    /// <summary>True when the visitor has to sign in first. Nothing else is filled then.</summary>
    public bool SignInRequired { get; init; }

    /// <summary>Title.</summary>
    public string Title { get; init; }

    /// <summary>Message.</summary>
    public string Message { get; init; }

    /// <summary>When it expires, UTC.</summary>
    public DateTime? ExpiresAt { get; init; }

    /// <summary>True when approving needs a form, which the page does not have. Rejecting still works.</summary>
    public bool RequiresForm { get; init; }
}
