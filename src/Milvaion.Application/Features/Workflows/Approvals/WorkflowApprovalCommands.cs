using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Utils.Projects;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.Approvals;

/// <summary>
/// The approvals of the current project that wait for the caller: those it holds an approver role of.
/// </summary>
public record GetWorkflowApprovalsQuery : IQuery<List<WorkflowApprovalDto>>
{
    /// <summary>Only those of this workflow.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>Only those of this run.</summary>
    public Guid? RunId { get; set; }
}

/// <summary>
/// An approval that waits for an answer.
/// </summary>
public class WorkflowApprovalDto
{
    /// <summary>Id of the approval.</summary>
    public Guid ApprovalId { get; set; }

    /// <summary>The run.</summary>
    public Guid RunId { get; set; }

    /// <summary>The workflow.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>Name of the workflow.</summary>
    public string WorkflowName { get; set; }

    /// <summary>Key of the Approval step.</summary>
    public string StepKey { get; set; }

    /// <summary>Title.</summary>
    public string Title { get; set; }

    /// <summary>Message.</summary>
    public string Message { get; set; }

    /// <summary>JSON Schema of the form to fill in, or null.</summary>
    public JsonObject Form { get; set; }

    /// <summary>Roles that may answer.</summary>
    public List<string> ApproverRoles { get; set; } = [];

    /// <summary>Since when it waits.</summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>When it times out, or null.</summary>
    public DateTime? ExpiresAt { get; set; }
}

/// <summary>
/// Answers an approval as the signed-in user, who must hold one of its approver roles.
/// </summary>
public record RespondToWorkflowApprovalCommand : ICommand<bool>
{
    /// <summary>Id of the approval.</summary>
    public Guid ApprovalId { get; set; }

    /// <summary>Approve or reject.</summary>
    public bool? Approved { get; set; }

    /// <summary>Comment.</summary>
    public string Comment { get; set; }

    /// <summary>The form, when the approval has one. Needed to approve.</summary>
    [LogMasked]
    public JsonNode Form { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(RespondToWorkflowApprovalCommand)} {{ ApprovalId = {ApprovalId}, Approved = {Approved} }}";
}

/// <summary>
/// Validator for <see cref="RespondToWorkflowApprovalCommand"/>.
/// </summary>
public sealed class RespondToWorkflowApprovalCommandValidator : AbstractValidator<RespondToWorkflowApprovalCommand>
{
    /// <inheritdoc cref="RespondToWorkflowApprovalCommandValidator"/>
    public RespondToWorkflowApprovalCommandValidator()
    {
        RuleFor(x => x.ApprovalId).NotEmpty();
        RuleFor(x => x.Approved).NotNull();
        RuleFor(x => x.Comment).MaximumLength(2000);
        RuleFor(x => x.Form).Must(f => f == null || f.ToJsonString().Length <= 64 * 1024).WithMessage("Form: It must be at most 64 KB.");
    }
}

/// <summary>
/// Handles the list.
/// </summary>
public class GetWorkflowApprovalsQueryHandler(IMilvaionRepositoryBase<WorkflowStepRun> stepRunRepository, IApproverRoleChecker roleChecker, IHttpContextAccessor httpContextAccessor) : IInterceptable, IQueryHandler<GetWorkflowApprovalsQuery, List<WorkflowApprovalDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<WorkflowApprovalDto>>> Handle(GetWorkflowApprovalsQuery request, CancellationToken cancellationToken)
    {
        // Only approvals of runs that are still active.
        var approvals = await stepRunRepository.GetAllAsync(s => s.NodeType == WorkflowNodeType.Approval && s.Status == WorkflowStepStatus.Running
                                                                 && (s.Run.Status == WorkflowStatus.Pending || s.Run.Status == WorkflowStatus.Running)
                                                                 && (request.RunId == null || s.RunId == request.RunId)
                                                                 && (request.WorkflowId == null || s.Run.WorkflowId == request.WorkflowId),
                                                            projection: s => new WorkflowStepRun
                                                            {
                                                                Id = s.Id,
                                                                ProjectId = s.ProjectId,
                                                                RunId = s.RunId,
                                                                StepKey = s.StepKey,
                                                                Input = s.Input,
                                                                StartedAt = s.StartedAt,
                                                                WakeAt = s.WakeAt,
                                                                Run = new WorkflowRun { WorkflowId = s.Run.WorkflowId, Workflow = new Workflow { Name = s.Run.Workflow.Name } },
                                                            },
                                                            cancellationToken: cancellationToken);

        var userId = WorkflowApprovalCaller.UserIdOf(httpContextAccessor);
        var result = new List<WorkflowApprovalDto>();

        foreach (var approval in approvals.OrderBy(a => a.StartedAt))
        {
            var asked = WorkflowApprovals.Read(approval.Input);

            if (asked == null || userId is not int id || !await roleChecker.HoldsAnyAsync(id, asked.ApproverRoles, approval.ProjectId, cancellationToken))
                continue;

            result.Add(new WorkflowApprovalDto
            {
                ApprovalId = approval.Id,
                RunId = approval.RunId,
                WorkflowId = approval.Run.WorkflowId,
                WorkflowName = approval.Run.Workflow?.Name,
                StepKey = approval.StepKey,
                Title = asked.Title,
                Message = asked.Message,
                Form = asked.Form,
                ApproverRoles = asked.ApproverRoles,
                StartedAt = approval.StartedAt,
                ExpiresAt = approval.WakeAt,
            });
        }

        return Response<List<WorkflowApprovalDto>>.Success(result);
    }
}

/// <summary>
/// Handles answers.
/// </summary>
[Log]
public record RespondToWorkflowApprovalCommandHandler(IMilvaionRepositoryBase<WorkflowStepRun> StepRunRepository,
                                                      IApproverRoleChecker RoleChecker,
                                                      IWorkflowApprovalResponder Responder,
                                                      IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<RespondToWorkflowApprovalCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(RespondToWorkflowApprovalCommand request, CancellationToken cancellationToken)
    {
        // Read through the repository, which keeps to the project of the request.
        var approval = await StepRunRepository.GetFirstOrDefaultAsync(s => s.Id == request.ApprovalId && s.NodeType == WorkflowNodeType.Approval,
                                                                      projection: s => new WorkflowStepRun { Id = s.Id, ProjectId = s.ProjectId, Status = s.Status, Input = s.Input, Run = new WorkflowRun { Status = s.Run.Status } },
                                                                      cancellationToken: cancellationToken);

        var asked = WorkflowApprovals.Read(approval?.Input);

        if (approval == null || asked == null || approval.Status != WorkflowStepStatus.Running || approval.Run?.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
            return Response<bool>.Error(false, "The approval does not wait for an answer.");

        if (WorkflowApprovalCaller.UserIdOf(HttpContextAccessor) is not int userId || !await RoleChecker.HoldsAnyAsync(userId, asked.ApproverRoles, approval.ProjectId, cancellationToken))
            return Response<bool>.Error(false, "You do not hold an approver role of this approval.");

        if (request.Approved == true && asked.Form != null && WorkflowInputSchema.Validate(asked.Form, request.Form ?? new JsonObject(), "form") is { Count: > 0 } errors)
            return Response<bool>.Error(false, $"The form is not valid. {string.Join(' ', errors)}");

        var answered = await Responder.TryRespondAsync(new ApprovalDecision
        {
            ApprovalId = approval.Id,
            TokenId = Guid.CreateVersion7(),
            RespondedBy = ApprovalResponderKind.User,
            UserId = userId,
            UserName = HttpContextAccessor.HttpContext?.User.Identity?.Name,
            Approved = request.Approved == true,
            Comment = request.Comment,
            IpAddress = HttpContextAccessor.HttpContext?.GetIpAddress(),
        }, request.Approved == true ? request.Form : null, cancellationToken);

        return answered ? Response<bool>.Success(true) : Response<bool>.Error(false, "The approval does not wait for an answer.");
    }
}

internal static class WorkflowApprovalCaller
{
    /// <summary>Id of the signed-in user. Null for an api key, which is not a person.</summary>
    public static int? UserIdOf(IHttpContextAccessor accessor)
        => int.TryParse(accessor.HttpContext?.User.FindFirstValue(MilvaionClaimTypes.UserId), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
}
