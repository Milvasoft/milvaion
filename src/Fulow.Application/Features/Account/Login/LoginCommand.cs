using Fulow.Application.Dtos.AccountDtos;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Interception.Interceptors.Logging;

namespace Fulow.Application.Features.Account.Login;

/// <summary>
/// Data transfer object for login operation.
/// </summary>
public record LoginCommand : ICommand<LoginResponseDto>
{
    /// <summary>
    /// Username to log in.
    /// </summary>
    public string UserName { get; set; }

    /// <summary>
    /// Password to log in.
    /// </summary>
    [LogMasked]
    public string Password { get; set; }

    /// <summary>
    /// Code of the authenticator app, or a recovery code. Needed for accounts with two-step sign-in: a login without one
    /// answers with <see cref="LoginResponseDto.TwoFactorRequired"/> and no token.
    /// </summary>
    [LogMasked]
    public string TwoFactorCode { get; set; }

    /// <summary>
    /// Unique Id of the device being logged in. Can be MacAddress or something.
    /// </summary>
    public string DeviceId { get; set; }
}