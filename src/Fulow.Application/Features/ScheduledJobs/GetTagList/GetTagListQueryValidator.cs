using FluentValidation;

namespace Fulow.Application.Features.ScheduledJobs.GetTagList;

/// <summary>
/// Account detail query validations.
/// </summary>
public sealed class GetTagListQueryValidator : AbstractValidator<GetTagListQuery>
{
    ///<inheritdoc cref="GetTagListQueryValidator"/>
    public GetTagListQueryValidator()
    {
    }
}