using FluentValidation;
using Milvasoft.Core.Abstractions.Localization;

namespace Fulow.Application.Features.InternalNotifications.UpdateInternalNotification;

/// <summary>
/// Account detail query validations. 
/// </summary>
public sealed class UpdateInternalNotificationCommandValidator : AbstractValidator<UpdateInternalNotificationCommand>
{
    ///<inheritdoc cref="UpdateInternalNotificationCommandValidator"/>
    public UpdateInternalNotificationCommandValidator(IMilvaLocalizer localizer)
    {
        RuleFor(query => query.Type)
            .IsInEnum()
            .WithMessage(localizer[MessageKey.PleaseSendCorrect, localizer[nameof(AlertType)]]);

        RuleFor(query => query.RelatedEntity)
            .IsInEnum()
            .WithMessage(localizer[MessageKey.PleaseSendCorrect, localizer[nameof(NotificationEntity)]]);
    }
}