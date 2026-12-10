using Microsoft.AspNetCore.Http;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Text.Json;

namespace Milvaion.Application.Features.Account.Preferences;

/// <summary>
/// Handles <see cref="GetAccountPreferencesQuery"/>. Only ever reads the caller's own account.
/// </summary>
public record GetAccountPreferencesQueryHandler(IMilvaionRepositoryBase<User> UserRepository,
                                                IHttpContextAccessor HttpContextAccessor) : IInterceptable, IQueryHandler<GetAccountPreferencesQuery, Dictionary<string, JsonElement>>
{
    private readonly IMilvaionRepositoryBase<User> _userRepository = UserRepository;
    private readonly IHttpContextAccessor _httpContextAccessor = HttpContextAccessor;

    /// <inheritdoc/>
    public async Task<Response<Dictionary<string, JsonElement>>> Handle(GetAccountPreferencesQuery request, CancellationToken cancellationToken)
    {
        var userName = _httpContextAccessor.HttpContext?.User?.Identity?.Name;

        if (string.IsNullOrWhiteSpace(userName))
            return Response<Dictionary<string, JsonElement>>.Error(default, MessageKey.Unauthorized);

        var user = await _userRepository.GetFirstOrDefaultAsync(u => u.UserName == userName,
                                                                projection: u => new User { Id = u.Id, Preferences = u.Preferences },
                                                                cancellationToken: cancellationToken);

        if (user == null)
            return Response<Dictionary<string, JsonElement>>.Error(default, MessageKey.Unauthorized);

        return Response<Dictionary<string, JsonElement>>.Success(AccountPreferences.Read(user.Preferences));
    }
}
