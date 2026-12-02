using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Infrastructure.Persistence.Context;

namespace Milvaion.Infrastructure.Services.Approvals;

/// <inheritdoc cref="IApproverRoleChecker"/>
/// <remarks>
/// Reads the stored roles rather than the claims of the request: claims hold permissions only. The stored roles of external
/// users are refreshed from the provider when they sign in.
/// </remarks>
public sealed class ApproverRoleChecker(MilvaionDbContext dbContext, IOptionsMonitor<ProjectsOptions> projectsOptions) : IApproverRoleChecker
{
    /// <inheritdoc/>
    public async Task<bool> HoldsAnyAsync(int userId, IReadOnlyCollection<string> roleNames, int? projectId, CancellationToken cancellationToken = default)
    {
        var names = (roleNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();

        if (names.Count == 0)
            return false;

        var now = DateTimeOffset.UtcNow;

        var isActive = await dbContext.Users.AnyAsync(u => u.Id == userId && !u.IsDeleted && (u.LockoutEnd == null || u.LockoutEnd <= now), cancellationToken);

        if (!isActive)
            return false;

        if (await dbContext.UserRoleRelations.AnyAsync(r => r.UserId == userId && !r.Role.IsDeleted && names.Contains(r.Role.Name), cancellationToken))
            return true;

        if (projectId is null || !projectsOptions.CurrentValue.Enabled)
            return false;

        return await dbContext.ProjectMemberships.AnyAsync(m => m.UserId == userId
                                                                && m.ProjectId == projectId
                                                                && m.Role.Scope == RoleScope.Project
                                                                && !m.Role.IsDeleted
                                                                && names.Contains(m.Role.Name), cancellationToken);
    }
}
