using FluentValidation;
using Fulow.Application.Behaviours;
using Milvasoft.Core.Abstractions.Localization;

namespace Fulow.Application.Dtos.AccountDtos.InternalNotifications.MarkNotificationsAsSeen;

/// <summary>
/// Query validations. 
/// </summary>
public sealed class MarkNotificationsAsSeenCommandValidator : AbstractValidator<MarkNotificationsAsSeenCommand>
{
    ///<inheritdoc cref="MarkNotificationsAsSeenCommandValidator"/>
    public MarkNotificationsAsSeenCommandValidator(IMilvaLocalizer localizer)
    {
        RuleForEach(query => query.NotificationIdList)
            .GreaterThan(0)
            .WithMessage(localizer[MessageKey.PleaseSendCorrect, localizer[MessageKey.InternalNotification]]);
    }
}