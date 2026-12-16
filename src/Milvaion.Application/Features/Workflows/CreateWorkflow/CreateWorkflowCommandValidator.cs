using FluentValidation;
using Milvaion.Application.Workflows;

namespace Milvaion.Application.Features.Workflows.CreateWorkflow;

/// <summary>
/// Validator for <see cref="CreateWorkflowCommand"/>.
/// </summary>
public sealed class CreateWorkflowCommandValidator : AbstractValidator<CreateWorkflowCommand>
{
    /// <inheritdoc cref="CreateWorkflowCommandValidator"/>
    public CreateWorkflowCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Steps).NotEmpty().WithMessage("Workflow must have at least one step.");
        RuleFor(x => x.Steps)
            .Must(steps => steps == null || steps.Where(s => !string.IsNullOrWhiteSpace(s.TempId)).GroupBy(s => s.TempId).All(g => g.Count() == 1))
            .WithMessage("Each step must have a unique TempId.");
        RuleFor(x => x.TimeoutSeconds).GreaterThan(0).When(x => x.TimeoutSeconds.HasValue).WithMessage("TimeoutSeconds must be positive.");
        RuleFor(x => x.MaxStepRetries).GreaterThanOrEqualTo(0).WithMessage("MaxStepRetries cannot be negative.");
        RuleFor(x => x.MaxRetryAfter).GreaterThanOrEqualTo(0).WithMessage("MaxRetryAfter cannot be negative.");
        RuleFor(x => x.CronExpression)
            .Must(BeValidCronExpression)
            .When(x => !string.IsNullOrWhiteSpace(x.CronExpression))
            .WithMessage("CronExpression must be a valid 6-part cron format (second minute hour day month dayOfWeek).");
        RuleFor(x => x.Edges)
            .Must(edges => edges == null || edges.All(e => !string.IsNullOrWhiteSpace(e.SourceTempId) && !string.IsNullOrWhiteSpace(e.TargetTempId)))
            .WithMessage("Each edge must define source and target temp ids.");
        RuleForEach(x => x.Steps).ChildRules(step =>
        {
            step.RuleFor(s => s.StepName).NotEmpty().MaximumLength(200);
            step.RuleFor(s => s.TempId).NotEmpty().WithMessage("Each step must have a TempId for dependency referencing.");
            step.RuleFor(s => s.DelaySeconds)
                .InclusiveBetween(0, WorkflowDefinitionRules.MaxWaitSeconds)
                .WithMessage($"DelaySeconds must be from 0 to {WorkflowDefinitionRules.MaxWaitSeconds}.");
            step.RuleFor(s => s.JobId)
                .NotEmpty()
                .When(s => s.NodeType == WorkflowNodeType.Task && !WorkflowInlineTasks.IsInline(s.Config))
                .WithMessage("Task nodes must have a Job.");
        });
        RuleFor(x => x.TimeZoneId)
            .Must(ZonedCron.IsValidTimeZoneId)
            .When(x => !string.IsNullOrWhiteSpace(x.TimeZoneId))
            .WithMessage(x => SchedulingValidation.InvalidTimeZoneMessage(x.TimeZoneId));
        RuleFor(x => x.OverlapPolicy).IsInEnum();
        RuleFor(x => x.MaxConcurrentRuns)
            .Must((x, max) => WorkflowOverlap.IsValid(x.OverlapPolicy, max))
            .WithMessage("MaxConcurrentRuns must be at least 1, and needs an overlap policy other than Allow.");
        RuleFor(x => x)
            .Must(x => Execution.ExecutionControlValidation.CheckConcurrency(x.ConcurrencyKey, null, x.ConcurrencyGroup) is null)
            .WithMessage(x => Execution.ExecutionControlValidation.CheckConcurrency(x.ConcurrencyKey, null, x.ConcurrencyGroup));
        RuleFor(x => x.DeadlineSeconds).GreaterThan(0).When(x => x.DeadlineSeconds.HasValue).WithMessage("DeadlineSeconds must be positive.");
        RuleFor(x => x.InputSchema).Custom((schema, context) =>
        {
            var errors = WorkflowInputSchema.CheckSchema(schema);

            // A schema that is not valid cannot check anything.
            if (errors.Count == 0 && (context.InstanceToValidate.ScheduleInput != null || !string.IsNullOrWhiteSpace(context.InstanceToValidate.CronExpression)))
                errors.AddRange(WorkflowInputSchema.Validate(schema, context.InstanceToValidate.ScheduleInput).Select(e => $"ScheduleInput: {e}"));

            errors.ForEach(context.AddFailure);
        });
        RuleFor(x => x.Steps).Custom((steps, context) =>
        {
            foreach (var error in WorkflowDefinitionRules.Validate(steps, context.InstanceToValidate.Edges))
                context.AddFailure(error);
        });
    }

    private static bool BeValidCronExpression(string cronExpression)
    {
        try
        {
            Cronos.CronExpression.Parse(cronExpression, Cronos.CronFormat.IncludeSeconds);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
