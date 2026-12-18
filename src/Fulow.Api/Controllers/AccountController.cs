using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Fulow.Api.AppStartup;
using Fulow.Api.Utils;
using Fulow.Application.Dtos.AccountDtos;
using Fulow.Application.Dtos.AccountDtos.InternalNotifications.DeleteNotification;
using Fulow.Application.Dtos.AccountDtos.InternalNotifications.GetAccountNotifications;
using Fulow.Application.Dtos.AccountDtos.InternalNotifications.MarkNotificationsAsSeen;
using Fulow.Application.Features.Account.AccountDetail;
using Fulow.Application.Features.Account.ChangePassword;
using Fulow.Application.Features.Account.UpdateLanguage;
using Fulow.Application.Features.Account.Login;
using Fulow.Application.Features.Account.Logout;
using Fulow.Application.Features.Account.Preferences;
using Fulow.Application.Features.Account.RefreshLogin;
using Fulow.Application.Features.Account.TwoFactor;
using Fulow.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Text.Json;

namespace Fulow.Api.Controllers;

/// <summary>
/// Account endpoints.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[InteractiveOnly]
public class AccountController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// User login operation.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns>Token information</returns>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
    public Task<Response<LoginResponseDto>> LoginAsync(LoginCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// User refresh login operation.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [HttpPost("login/refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
    public Task<Response<LoginResponseDto>> RefreshLoginAsync(RefreshLoginCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// User logout operation.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPost("logout")]
    public Task<Response> LogoutAsync(LogoutCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// User's own password change operation.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPut("password/change")]
    public Task<Response> ChangePasswordAsync(ChangePasswordCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// State of the caller's two-step sign-in.
    /// </summary>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpGet("two-factor")]
    public Task<Response<TwoFactorStatusDto>> GetTwoFactorStatusAsync(CancellationToken cancellation) => _mediator.Send(new GetTwoFactorStatusQuery(), cancellation);

    /// <summary>
    /// Makes a secret for an authenticator app. Sign-in does not change until it is confirmed with a code.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPost("two-factor/setup")]
    [EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
    public Task<Response<TwoFactorSetupDto>> SetupTwoFactorAsync(SetupTwoFactorCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Turns the two-step sign-in on and returns the recovery codes.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPost("two-factor/enable")]
    [EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
    public Task<Response<TwoFactorRecoveryCodesDto>> EnableTwoFactorAsync(EnableTwoFactorCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces the recovery codes.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPost("two-factor/recovery-codes")]
    [EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
    public Task<Response<TwoFactorRecoveryCodesDto>> RenewRecoveryCodesAsync(RenewRecoveryCodesCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Turns the two-step sign-in off.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPost("two-factor/disable")]
    [EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
    public Task<Response> DisableTwoFactorAsync(DisableTwoFactorCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Saves the panel language of the signed-in user (en-US, tr-TR, ja-JP, zh-CN or fr-FR).
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPut("language")]
    public Task<Response> UpdateLanguageAsync(UpdateAccountLanguageCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// The panel preferences of the signed-in user, as a JSON object keyed by preference name.
    /// </summary>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpGet("preferences")]
    public Task<Response<Dictionary<string, JsonElement>>> PreferencesAsync(CancellationToken cancellation) => _mediator.Send(new GetAccountPreferencesQuery(), cancellation);

    /// <summary>
    /// Changes some panel preferences of the signed-in user and keeps the others; a null value removes one. Returns the stored preferences.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPatch("preferences")]
    public Task<Response<Dictionary<string, JsonElement>>> UpdatePreferencesAsync(UpdateAccountPreferencesCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// User can access his/her account information through this endpoint. If the logged in user and the sent id information do not match, the request will fail.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpGet("detail")]
    public Task<Response<AccountDetailDto>> AccountDetailsAsync([FromQuery] AccountDetailQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Gets account notifications.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPatch("notifications")]
    public Task<ListResponse<AccountNotificationDto>> GetAccountNotificationsAsync(GetAccountNotificationsQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Marks notifications as seen.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpPut("notifications/seen")]
    public Task<Response> MarkNotificationsAsSeenAsync(MarkNotificationsAsSeenCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes notifications.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth]
    [HttpDelete("notifications")]
    public Task<Response> DeleteNotificationsAsync(DeleteNotificationsCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}