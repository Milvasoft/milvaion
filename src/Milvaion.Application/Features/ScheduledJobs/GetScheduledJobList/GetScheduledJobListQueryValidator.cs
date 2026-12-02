using FluentValidation;

namespace Milvaion.Application.Features.ScheduledJobs.GetScheduledJobList;

/// <summary>
/// Account detail query validations. 
/// </summary>
public sealed class GetScheduledJobListQueryValidator : AbstractValidator<GetScheduledJobListQuery>
{
    ///<inheritdoc cref="GetScheduledJobListQueryValidator"/>
    public GetScheduledJobListQueryValidator()
    {
        // Every word of the search adds a condition to the query.
        RuleFor(query => query.SearchTerm)
            .MaximumLength(200);

        RuleFor(query => query.LastStatus)
            .IsInEnum();
    }
}