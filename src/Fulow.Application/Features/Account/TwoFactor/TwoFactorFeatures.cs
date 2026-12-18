using Fulow.Application.Interfaces.Secrets;
using Microsoft.AspNetCore.Http;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Identity.Abstract;
using Milvasoft.Interception.Ef.Transaction;
using Milvasoft.Interception.Interceptors.Logging;

namespace Fulow.Application.Features.Account.TwoFactor;

/// <summary>State of the two-step sign-in of an account.</summary>
public class TwoFactorStatusDto
{
    /// <summary>Whether a code is asked at sign-in.</summary>
    public bool Enabled { get; set; }

    /// <summary>Whether it can be turned on: a local account, and an encryption key on the server.</summary>
    public bool Available { get; set; }

    /// <summary>Recovery codes not used yet.</summary>
    public int RecoveryCodesLeft { get; set; }
}

/// <summary>What an authenticator app needs.</summary>
public class TwoFactorSetupDto
{
    /// <summary>The secret, for typing it into the app.</summary>
    [LogMasked]
    public string Secret { get; set; }

    /// <summary>The address to show as a QR code.</summary>
    [LogMasked]
    public string Uri { get; set; }
}

/// <summary>New recovery codes. They are shown once.</summary>
public class TwoFactorRecoveryCodesDto
{
    /// <summary>The codes.</summary>
    [LogMasked]
    public List<string> RecoveryCodes { get; set; }
}

/// <summary>State of the caller's two-step sign-in.</summary>
public record GetTwoFactorStatusQuery : IQuery<TwoFactorStatusDto>;

/// <summary>Makes a new secret for the caller. Nothing changes at sign-in until it is confirmed with a code.</summary>
public record SetupTwoFactorCommand : ICommand<TwoFactorSetupDto>
{
    /// <summary>The caller's password.</summary>
    [LogMasked]
    public string Password { get; set; }
}

/// <summary>Turns the two-step sign-in on, with a code of the app that was just set up.</summary>
public record EnableTwoFactorCommand : ICommand<TwoFactorRecoveryCodesDto>
{
    /// <summary>The code the app shows.</summary>
    [LogMasked]
    public string Code { get; set; }
}

/// <summary>Replaces the caller's recovery codes.</summary>
public record RenewRecoveryCodesCommand : ICommand<TwoFactorRecoveryCodesDto>
{
    /// <summary>The caller's password.</summary>
    [LogMasked]
    public string Password { get; set; }

    /// <summary>A code of the app, or a recovery code.</summary>
    [LogMasked]
    public string Code { get; set; }
}

/// <summary>Turns the caller's two-step sign-in off.</summary>
public record DisableTwoFactorCommand : ICommand
{
    /// <summary>The caller's password.</summary>
    [LogMasked]
    public string Password { get; set; }

    /// <summary>A code of the app, or a recovery code.</summary>
    [LogMasked]
    public string Code { get; set; }
}

/// <summary>Turns off the two-step sign-in of somebody who lost the app and the recovery codes, and ends their sessions.</summary>
public record ResetTwoFactorCommand : ICommand<int>
{
    /// <summary>Id of the user.</summary>
    public int UserId { get; set; }
}

/// <summary>
/// The caller's own account, for the handlers here.
/// </summary>
internal static class TwoFactorAccount
{
    public static async Task<User> GetCallerAsync(IFulowRepositoryBase<User> users, IHttpContextAccessor accessor, CancellationToken cancellationToken)
    {
        var userName = accessor.HttpContext?.User?.Identity?.Name;

        return string.IsNullOrWhiteSpace(userName)
            ? null
            : await users.GetFirstOrDefaultAsync(u => u.UserName == userName, User.Projections.TwoFactor, cancellationToken: cancellationToken);
    }

    public static Task SaveAsync(IFulowRepositoryBase<User> users, User user, CancellationToken cancellationToken)
        => users.UpdateAsync(user, cancellationToken, u => u.TwoFactorEnabled, u => u.TwoFactorSecret, u => u.TwoFactorKeyId, u => u.TwoFactorRecoveryCodes, u => u.TwoFactorLastStep);

    public static void Clear(User user)
    {
        user.TwoFactorEnabled = false;
        user.TwoFactorSecret = null;
        user.TwoFactorKeyId = null;
        user.TwoFactorRecoveryCodes = null;
        user.TwoFactorLastStep = 0;
    }

    /// <summary>The reason the password and code of the caller do not allow the change, or null.</summary>
    public static string Refuse(User user, string password, string code, IMilvaUserManager<User, int> userManager, ISecretCipher cipher)
    {
        if (user is null)
            return MessageKey.Unauthorized;

        if (!user.TwoFactorEnabled)
            return MessageKey.TwoFactorNotEnabled;

        if (string.IsNullOrEmpty(password) || !userManager.CheckPassword(user, password))
            return MessageKey.TwoFactorWrongPassword;

        return TwoFactorCodes.Use(user, code, cipher, DateTimeOffset.UtcNow) ? null : MessageKey.TwoFactorWrongCode;
    }
}

/// <summary>Handles <see cref="GetTwoFactorStatusQuery"/>.</summary>
public record GetTwoFactorStatusQueryHandler(IFulowRepositoryBase<User> UserRepository,
                                             IHttpContextAccessor HttpContextAccessor,
                                             ISecretCipher Cipher) : IInterceptable, IQueryHandler<GetTwoFactorStatusQuery, TwoFactorStatusDto>
{
    /// <inheritdoc/>
    public async Task<Response<TwoFactorStatusDto>> Handle(GetTwoFactorStatusQuery request, CancellationToken cancellationToken)
    {
        var user = await TwoFactorAccount.GetCallerAsync(UserRepository, HttpContextAccessor, cancellationToken);

        if (user is null)
            return Response<TwoFactorStatusDto>.Error(null, MessageKey.Unauthorized);

        return Response<TwoFactorStatusDto>.Success(new TwoFactorStatusDto
        {
            Enabled = user.TwoFactorEnabled,
            Available = user.Provider == ExternalProvider.Local && Cipher.IsConfigured,
            RecoveryCodesLeft = user.TwoFactorRecoveryCodes?.Count ?? 0
        });
    }
}

/// <summary>Handles <see cref="SetupTwoFactorCommand"/>.</summary>
[Transaction]
public record SetupTwoFactorCommandHandler(IFulowRepositoryBase<User> UserRepository,
                                           IHttpContextAccessor HttpContextAccessor,
                                           IMilvaUserManager<User, int> UserManager,
                                           ISecretCipher Cipher) : IInterceptable, ICommandHandler<SetupTwoFactorCommand, TwoFactorSetupDto>
{
    private const string _issuer = "Fulow";

    /// <inheritdoc/>
    public async Task<Response<TwoFactorSetupDto>> Handle(SetupTwoFactorCommand request, CancellationToken cancellationToken)
    {
        var user = await TwoFactorAccount.GetCallerAsync(UserRepository, HttpContextAccessor, cancellationToken);

        if (user is null)
            return Response<TwoFactorSetupDto>.Error(null, MessageKey.Unauthorized);

        // The provider of an external account asks for the second step itself.
        if (user.Provider != ExternalProvider.Local)
            return Response<TwoFactorSetupDto>.Error(null, MessageKey.ExternalIdentityManaged);

        if (user.TwoFactorEnabled)
            return Response<TwoFactorSetupDto>.Error(null, MessageKey.TwoFactorAlreadyEnabled);

        if (!Cipher.IsConfigured)
            return Response<TwoFactorSetupDto>.Error(null, MessageKey.TwoFactorEncryptionKeyMissing);

        if (string.IsNullOrEmpty(request.Password) || !UserManager.CheckPassword(user, request.Password))
            return Response<TwoFactorSetupDto>.Error(null, MessageKey.TwoFactorWrongPassword);

        var secret = TwoFactorCodes.NewSecret();

        TwoFactorAccount.Clear(user);
        TwoFactorCodes.Encrypt(user, secret, Cipher);

        await TwoFactorAccount.SaveAsync(UserRepository, user, cancellationToken);

        return Response<TwoFactorSetupDto>.Success(new TwoFactorSetupDto { Secret = secret, Uri = TwoFactorCodes.UriFor(secret, _issuer, user.UserName) });
    }
}

/// <summary>Handles <see cref="EnableTwoFactorCommand"/>.</summary>
[Transaction]
[UserActivityTrack(UserActivity.EnableTwoFactor, RecordRequest = false, TargetType = "User")]
public record EnableTwoFactorCommandHandler(IFulowRepositoryBase<User> UserRepository,
                                            IHttpContextAccessor HttpContextAccessor,
                                            ISecretCipher Cipher) : IInterceptable, ICommandHandler<EnableTwoFactorCommand, TwoFactorRecoveryCodesDto>
{
    /// <inheritdoc/>
    public async Task<Response<TwoFactorRecoveryCodesDto>> Handle(EnableTwoFactorCommand request, CancellationToken cancellationToken)
    {
        var user = await TwoFactorAccount.GetCallerAsync(UserRepository, HttpContextAccessor, cancellationToken);

        if (user is null)
            return Response<TwoFactorRecoveryCodesDto>.Error(null, MessageKey.Unauthorized);

        if (user.TwoFactorEnabled)
            return Response<TwoFactorRecoveryCodesDto>.Error(null, MessageKey.TwoFactorAlreadyEnabled);

        if (string.IsNullOrEmpty(user.TwoFactorSecret))
            return Response<TwoFactorRecoveryCodesDto>.Error(null, MessageKey.TwoFactorNotEnabled);

        if (!TwoFactorCodes.Use(user, request.Code, Cipher, DateTimeOffset.UtcNow))
            return Response<TwoFactorRecoveryCodesDto>.Error(null, MessageKey.TwoFactorWrongCode);

        var codes = TwoFactorCodes.NewRecoveryCodes();

        user.TwoFactorEnabled = true;
        user.TwoFactorRecoveryCodes = [.. codes.Select(TwoFactorCodes.HashOf)];

        await TwoFactorAccount.SaveAsync(UserRepository, user, cancellationToken);

        return Response<TwoFactorRecoveryCodesDto>.Success(new TwoFactorRecoveryCodesDto { RecoveryCodes = codes });
    }
}

/// <summary>Handles <see cref="RenewRecoveryCodesCommand"/>.</summary>
[Transaction]
[UserActivityTrack(UserActivity.RenewRecoveryCodes, RecordRequest = false, TargetType = "User")]
public record RenewRecoveryCodesCommandHandler(IFulowRepositoryBase<User> UserRepository,
                                               IHttpContextAccessor HttpContextAccessor,
                                               IMilvaUserManager<User, int> UserManager,
                                               ISecretCipher Cipher) : IInterceptable, ICommandHandler<RenewRecoveryCodesCommand, TwoFactorRecoveryCodesDto>
{
    /// <inheritdoc/>
    public async Task<Response<TwoFactorRecoveryCodesDto>> Handle(RenewRecoveryCodesCommand request, CancellationToken cancellationToken)
    {
        var user = await TwoFactorAccount.GetCallerAsync(UserRepository, HttpContextAccessor, cancellationToken);

        if (TwoFactorAccount.Refuse(user, request.Password, request.Code, UserManager, Cipher) is { } problem)
            return Response<TwoFactorRecoveryCodesDto>.Error(null, problem);

        var codes = TwoFactorCodes.NewRecoveryCodes();

        user.TwoFactorRecoveryCodes = [.. codes.Select(TwoFactorCodes.HashOf)];

        await TwoFactorAccount.SaveAsync(UserRepository, user, cancellationToken);

        return Response<TwoFactorRecoveryCodesDto>.Success(new TwoFactorRecoveryCodesDto { RecoveryCodes = codes });
    }
}

/// <summary>Handles <see cref="DisableTwoFactorCommand"/>.</summary>
[Transaction]
[UserActivityTrack(UserActivity.DisableTwoFactor, RecordRequest = false, TargetType = "User")]
public record DisableTwoFactorCommandHandler(IFulowRepositoryBase<User> UserRepository,
                                             IHttpContextAccessor HttpContextAccessor,
                                             IMilvaUserManager<User, int> UserManager,
                                             ISecretCipher Cipher) : IInterceptable, ICommandHandler<DisableTwoFactorCommand>
{
    /// <inheritdoc/>
    public async Task<Response> Handle(DisableTwoFactorCommand request, CancellationToken cancellationToken)
    {
        var user = await TwoFactorAccount.GetCallerAsync(UserRepository, HttpContextAccessor, cancellationToken);

        if (TwoFactorAccount.Refuse(user, request.Password, request.Code, UserManager, Cipher) is { } problem)
            return Response.Error(problem);

        TwoFactorAccount.Clear(user);

        await TwoFactorAccount.SaveAsync(UserRepository, user, cancellationToken);

        return Response.Success();
    }
}

/// <summary>Handles <see cref="ResetTwoFactorCommand"/>.</summary>
[Transaction]
[UserActivityTrack(UserActivity.ResetTwoFactor, TargetType = "User")]
public record ResetTwoFactorCommandHandler(IFulowRepositoryBase<User> UserRepository,
                                           IFulowRepositoryBase<UserSession> UserSessionRepository,
                                           IFulowRepositoryBase<UserSessionHistory> UserSessionHistoryRepository,
                                           IPrivilegeGuard PrivilegeGuard) : IInterceptable, ICommandHandler<ResetTwoFactorCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(ResetTwoFactorCommand request, CancellationToken cancellationToken)
    {
        var user = await UserRepository.GetByIdAsync(request.UserId, projection: User.Projections.UpdateUserWithSessions, cancellationToken: cancellationToken);

        if (user is null)
            return Response<int>.Error(default, MessageKey.UserNotFound);

        // Taking the second step away from a super admin is half of a takeover.
        await PrivilegeGuard.EnsureCanManageUserAsync(request.UserId, cancellationToken);

        var history = user.Sessions?.Select(s => new UserSessionHistory(s)).ToList() ?? [];

        TwoFactorAccount.Clear(user);

        await TwoFactorAccount.SaveAsync(UserRepository, user, cancellationToken);

        // The lost phone may still be signed in.
        await UserSessionRepository.ExecuteDeleteAsync(UserSession.Conditions.DeleteAllSessions(user.UserName), cancellationToken: cancellationToken);
        await UserSessionHistoryRepository.BulkAddAsync(history, cancellationToken: cancellationToken);

        return Response<int>.Success(request.UserId);
    }
}
