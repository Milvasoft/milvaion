using Milvaion.Application.Audit;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.ActivityLogs;

/// <summary>
/// Checks the tamper-evident chain of the audit log, across every project.
/// </summary>
public record VerifyAuditChainQuery : IQuery<AuditChainReport>;

/// <summary>
/// Handles <see cref="VerifyAuditChainQuery"/>.
/// </summary>
public class VerifyAuditChainQueryHandler(IAuditChainService chain) : IInterceptable, IQueryHandler<VerifyAuditChainQuery, AuditChainReport>
{
    /// <inheritdoc/>
    public async Task<Response<AuditChainReport>> Handle(VerifyAuditChainQuery request, CancellationToken cancellationToken)
        => Response<AuditChainReport>.Success(await chain.VerifyAsync(cancellationToken));
}
