using FluentValidation;
using Milvasoft.Core.Abstractions.Localization;

namespace Milvaion.Application.Features.ScheduledJobs.SetScheduledJobsActive;

/// <summary>
/// The filter must say which jobs: selected ids, a tag, a worker, or all.
/// </summary>
public sealed class SetScheduledJobsActiveCommandValidator : AbstractValidator<SetScheduledJobsActiveCommand>
{
    /// <inheritdoc cref="SetScheduledJobsActiveCommandValidator"/>
    public SetScheduledJobsActiveCommandValidator(IMilvaLocalizer localizer)
    {
        RuleFor(c => c)
            .Must(c => c.All || (c.JobIds?.Count > 0) || !string.IsNullOrWhiteSpace(c.Tag) || !string.IsNullOrWhiteSpace(c.WorkerId))
            .WithMessage(localizer[MessageKey.BulkJobFilterRequired]);

        RuleFor(c => c)
            .Must(c => !c.All || ((c.JobIds == null || c.JobIds.Count == 0) && string.IsNullOrWhiteSpace(c.Tag) && string.IsNullOrWhiteSpace(c.WorkerId)))
            .WithMessage(localizer[MessageKey.BulkJobAllWithFilter]);

        RuleFor(c => c.JobIds)
            .Must(ids => ids == null || ids.Count <= 10_000)
            .WithMessage(localizer[MessageKey.BulkJobTooManyIds]);
    }
}
