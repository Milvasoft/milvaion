using Milvaion.Application.Interfaces.Approvals;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Interfaces.Workflows;

/// <summary>
/// Records answers to Approval nodes. Implemented by the workflow engine, which owns the approvals.
/// </summary>
public interface IWorkflowApprovalResponder
{
    /// <summary>
    /// Records an answer and uses up its token, like <see cref="IApprovalRecordStore.TryRespondAsync"/>, with the form the
    /// approver filled in.
    /// </summary>
    Task<bool> TryRespondAsync(ApprovalDecision decision, JsonNode form, CancellationToken cancellationToken = default);
}
