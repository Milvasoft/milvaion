using Microsoft.AspNetCore.Http;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Text;
using System.Text.Json;

namespace Milvaion.Application.Features.Account.Preferences;

/// <summary>
/// Handles <see cref="UpdateAccountPreferencesCommand"/>. Only ever changes the caller's own account, and returns the
/// preferences as they are now stored.
/// </summary>
public record UpdateAccountPreferencesCommandHandler(IMilvaionRepositoryBase<User> UserRepository,
                                                     IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<UpdateAccountPreferencesCommand, Dictionary<string, JsonElement>>
{
    private readonly IMilvaionRepositoryBase<User> _userRepository = UserRepository;
    private readonly IHttpContextAccessor _httpContextAccessor = HttpContextAccessor;

    /// <inheritdoc/>
    public async Task<Response<Dictionary<string, JsonElement>>> Handle(UpdateAccountPreferencesCommand request, CancellationToken cancellationToken)
    {
        var userName = _httpContextAccessor.HttpContext?.User?.Identity?.Name;

        if (string.IsNullOrWhiteSpace(userName))
            return Response<Dictionary<string, JsonElement>>.Error(default, MessageKey.Unauthorized);

        var user = await _userRepository.GetFirstOrDefaultAsync(u => u.UserName == userName, cancellationToken: cancellationToken);

        if (user == null)
            return Response<Dictionary<string, JsonElement>>.Error(default, MessageKey.Unauthorized);

        var merged = AccountPreferences.Merge(AccountPreferences.Read(user.Preferences), request.Changes);
        var json = AccountPreferences.Write(merged);

        if (merged.Count > AccountPreferences.MaxKeys || (json != null && Encoding.UTF8.GetByteCount(json) > AccountPreferences.MaxBytes))
            return Response<Dictionary<string, JsonElement>>.Error(default, MessageKey.PleaseSendCorrect);

        user.Preferences = json;

        await _userRepository.UpdateAsync(user, cancellationToken, u => u.Preferences);

        return Response<Dictionary<string, JsonElement>>.Success(merged);
    }
}
