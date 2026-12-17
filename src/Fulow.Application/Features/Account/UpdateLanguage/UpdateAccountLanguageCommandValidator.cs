using FluentValidation;
using Milvasoft.Core.Abstractions.Localization;

namespace Fulow.Application.Features.Account.UpdateLanguage;

/// <summary>
/// Accepts only the cultures Fulow has translations for.
/// </summary>
public sealed class UpdateAccountLanguageCommandValidator : AbstractValidator<UpdateAccountLanguageCommand>
{
    ///<inheritdoc cref="UpdateAccountLanguageCommandValidator"/>
    public UpdateAccountLanguageCommandValidator(IMilvaLocalizer localizer)
    {
        RuleFor(command => command.Language)
            .Must(SupportedLanguages.IsSupported)
            .WithMessage(_ => localizer[MessageKey.PleaseSendCorrect, localizer[MessageKey.Language]]);
    }
}
