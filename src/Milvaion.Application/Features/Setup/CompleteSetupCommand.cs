using FluentValidation;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Identity.Abstract;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Setup;

/// <summary>
/// Finishes the first-run setup.
/// </summary>
public record CompleteSetupCommand : ICommand<bool>
{
    /// <summary>Token that was printed to the console of the API.</summary>
    [LogMasked]
    public string Token { get; set; }

    /// <summary>Password of the administrator.</summary>
    [LogMasked]
    public string Password { get; set; }

    /// <summary>Application title. Blank keeps the default.</summary>
    public string Title { get; set; }

    /// <summary>Application subtitle. Blank keeps the default.</summary>
    public string Subtitle { get; set; }

    /// <inheritdoc/>
    public override string ToString() => nameof(CompleteSetupCommand);
}

/// <summary>
/// Setup validations. The password rules are checked in the handler.
/// </summary>
public sealed class CompleteSetupCommandValidator : AbstractValidator<CompleteSetupCommand>
{
    ///<inheritdoc cref="CompleteSetupCommandValidator"/>
    public CompleteSetupCommandValidator(IMilvaLocalizer localizer)
    {
        RuleFor(c => c.Token).NotEmpty().WithMessage(localizer[MessageKey.SetupTokenInvalid]);
        RuleFor(c => c.Password).NotEmpty().WithMessage(localizer[MessageKey.CannotBeEmpty, localizer[MessageKey.GlobalPassword]]);
        RuleFor(c => c.Title).MaximumLength(100);
        RuleFor(c => c.Subtitle).MaximumLength(200);
    }
}

/// <summary>
/// Handles the setup.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request carries secrets.
/// </remarks>
public record CompleteSetupCommandHandler(ISetupService SetupService,
                                          ISettingsProvider SettingsProvider,
                                          IMilvaUserManager<User, int> UserManager,
                                          IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<CompleteSetupCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(CompleteSetupCommand request, CancellationToken cancellationToken)
    {
        // Before the token: a password that is not accepted must not use it up.
        var passwordError = UserManager.ValidatePassword(request.Password);

        if (passwordError is not null)
            return Response<bool>.Error(false, passwordError);

        if (!await SetupService.CompleteAsync(request.Token.Trim(), request.Password, cancellationToken))
            return Response<bool>.Error(false, Localizer[MessageKey.SetupTokenInvalid]);

        var title = request.Title?.Trim();
        var subtitle = request.Subtitle?.Trim();

        if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(subtitle))
            return Response<bool>.Success(true);

        var current = await SettingsProvider.GetAsync(cancellationToken);

        await SettingsProvider.UpdateAsync(new AppSettingsDocument
        {
            Branding = new BrandingSettings
            {
                Title = string.IsNullOrEmpty(title) ? current.Branding?.Title : title,
                Subtitle = string.IsNullOrEmpty(subtitle) ? current.Branding?.Subtitle : subtitle
            },
            Notifications = current.Notifications,
            Projects = current.Projects
        }, cancellationToken);

        return Response<bool>.Success(true);
    }
}
