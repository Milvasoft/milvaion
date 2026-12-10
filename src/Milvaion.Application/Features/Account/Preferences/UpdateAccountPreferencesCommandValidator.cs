using FluentValidation;
using Milvasoft.Core.Abstractions.Localization;

namespace Milvaion.Application.Features.Account.Preferences;

/// <summary>
/// Keeps the changes small and their names simple; the size of the merged object is checked by the handler.
/// </summary>
public sealed class UpdateAccountPreferencesCommandValidator : AbstractValidator<UpdateAccountPreferencesCommand>
{
    ///<inheritdoc cref="UpdateAccountPreferencesCommandValidator"/>
    public UpdateAccountPreferencesCommandValidator(IMilvaLocalizer localizer)
    {
        RuleFor(command => command.Changes)
            .NotNull()
            .Must(changes => changes.Count <= AccountPreferences.MaxKeys && changes.Keys.All(AccountPreferences.IsValidKey))
            .WithMessage(_ => localizer[MessageKey.PleaseSendCorrect, "preferences"]);
    }
}
