using Microsoft.AspNetCore.Http;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Account.UpdateLanguage;

/// <summary>
/// Handles <see cref="UpdateAccountLanguageCommand"/>. Only ever changes the caller's own account.
/// </summary>
public record UpdateAccountLanguageCommandHandler(IMilvaionRepositoryBase<User> UserRepository,
                                                  IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<UpdateAccountLanguageCommand>
{
    private readonly IMilvaionRepositoryBase<User> _userRepository = UserRepository;
    private readonly IHttpContextAccessor _httpContextAccessor = HttpContextAccessor;

    /// <inheritdoc/>
    public async Task<Response> Handle(UpdateAccountLanguageCommand request, CancellationToken cancellationToken)
    {
        var userName = _httpContextAccessor.HttpContext?.User?.Identity?.Name;

        if (string.IsNullOrWhiteSpace(userName))
            return Response.Error(MessageKey.Unauthorized);

        var user = await _userRepository.GetFirstOrDefaultAsync(u => u.UserName == userName, cancellationToken: cancellationToken);

        if (user == null)
            return Response.Error(MessageKey.Unauthorized);

        user.PreferredLanguage = SupportedLanguages.Normalize(request.Language);

        await _userRepository.UpdateAsync(user, cancellationToken, u => u.PreferredLanguage);

        return Response.Success();
    }
}
