using FluentValidation;

namespace Fulow.Application.Features.InternalNotifications.GetInternalNotificationList;

/// <summary>
/// Account detail query validations. 
/// </summary>
public sealed class GetInternalNotificationListQueryValidator : AbstractValidator<GetInternalNotificationListQuery>
{
    ///<inheritdoc cref="GetInternalNotificationListQueryValidator"/>
    public GetInternalNotificationListQueryValidator()
    {
    }
}