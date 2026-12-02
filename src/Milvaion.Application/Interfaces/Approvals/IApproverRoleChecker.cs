namespace Milvaion.Application.Interfaces.Approvals;

/// <summary>
/// Checks whether a user may answer an approval.
/// </summary>
public interface IApproverRoleChecker
{
    /// <summary>
    /// True when the user is active and holds one of <paramref name="roleNames"/>, for the whole installation or in the
    /// project of the approval. There is no exemption for super admins, and false when there are no roles.
    /// </summary>
    Task<bool> HoldsAnyAsync(int userId, IReadOnlyCollection<string> roleNames, int? projectId, CancellationToken cancellationToken = default);
}
