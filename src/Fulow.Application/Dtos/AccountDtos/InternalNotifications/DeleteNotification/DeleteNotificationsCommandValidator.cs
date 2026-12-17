using FluentValidation;
using Fulow.Application.Behaviours;
using Milvasoft.Core.Abstractions.Localization;

namespace Fulow.Application.Dtos.AccountDtos.InternalNotifications.DeleteNotification;

/// <summary>
/// Query validations. 
/// </summary>
public sealed class DeleteNotificationsCommandValidator : AbstractValidator<DeleteNotificationsCommand>
{
    ///<inheritdoc cref="DeleteNotificationsCommandValidator"/>
    public DeleteNotificationsCommandValidator(IMilvaLocalizer localizer)
    {
        RuleForEach(query => query.NotificationIdList)
            .GreaterThan(0)
            .WithMessage(localizer[MessageKey.PleaseSendCorrect, localizer[MessageKey.InternalNotification]]);
    }
}