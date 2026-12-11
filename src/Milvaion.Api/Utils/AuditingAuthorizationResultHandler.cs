using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Authorization.Policy;
using Milvaion.Application.Audit;
using Milvaion.Domain.Enums;

namespace Milvaion.Api.Utils;

/// <summary>
/// Writes a refused request (403) to the audit log, with the permissions it needed, then answers as usual.
/// </summary>
/// <remarks>
/// At most three rows a minute per caller, address and endpoint, so a client retrying in a loop cannot flood the log.
/// Unauthenticated requests (401) are not written: an expired session would write one for every request.
/// </remarks>
public sealed class AuditingAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    /// <inheritdoc/>
    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden)
        {
            var needed = authorizeResult.AuthorizationFailure?.FailedRequirements
                                       .OfType<RolesAuthorizationRequirement>()
                                       .SelectMany(r => r.AllowedRoles)
                                       .Where(r => r != PermissionCatalog.App.SuperAdmin)
                                       .Distinct()
                                       .ToList() ?? [];

            await context.RequestServices.GetRequiredService<IAuditTrail>().RecordAsync(new AuditRecord
            {
                Activity = UserActivity.AccessDenied,
                Outcome = AuditOutcome.Denied,
                TargetType = "Endpoint",
                TargetId = $"{context.Request.Method} {context.Request.Path}",
                Reason = needed.Count > 0 ? $"Needs one of: {string.Join(", ", needed)}" : "Not allowed.",
                ThrottlePerMinute = 3
            }, context.RequestAborted);
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
