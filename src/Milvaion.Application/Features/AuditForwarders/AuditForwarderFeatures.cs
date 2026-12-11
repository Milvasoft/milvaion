using FluentValidation;
using Milvaion.Application.Audit;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json;

namespace Milvaion.Application.Features.AuditForwarders;

/// <summary>
/// The forwarders and the state of the audit chain, for the panel.
/// </summary>
public sealed class AuditForwarderListDto
{
    /// <summary>False when no encryption key is configured: forwarders cannot be saved.</summary>
    public bool EncryptionConfigured { get; set; }

    /// <summary>Chain index of the last sealed row: how far the forwarders can deliver.</summary>
    public long LastChainIndex { get; set; }

    /// <summary>The forwarders.</summary>
    public List<AuditForwarderDto> Forwarders { get; set; } = [];
}

/// <summary>
/// A forwarder, without its secret.
/// </summary>
public sealed class AuditForwarderDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Type.</summary>
    public AuditForwarderType Type { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Whether it delivers.</summary>
    public bool Enabled { get; set; }

    /// <summary>Settings; <see cref="AuditForwarderSettings.AuthHeaderValue"/> is always empty. Null when they cannot be decrypted.</summary>
    public AuditForwarderSettings Settings { get; set; }

    /// <summary>Whether a header value is stored.</summary>
    public bool HasAuthHeaderValue { get; set; }

    /// <summary>Chain index of the last row delivered.</summary>
    public long LastForwardedChainIndex { get; set; }

    /// <summary>Rows waiting to be delivered.</summary>
    public long Lag { get; set; }

    /// <summary>Last delivery.</summary>
    public DateTimeOffset? LastSuccessAt { get; set; }

    /// <summary>Last attempt.</summary>
    public DateTimeOffset? LastAttemptAt { get; set; }

    /// <summary>Why the last attempt failed.</summary>
    public string LastError { get; set; }

    /// <summary>Failures in a row.</summary>
    public int ConsecutiveFailures { get; set; }

    /// <summary>When it was added.</summary>
    public DateTime? CreationDate { get; set; }
}

/// <summary>
/// Result of a test.
/// </summary>
public sealed class AuditForwarderTestResultDto
{
    /// <summary>True when the destination accepted the test event.</summary>
    public bool Success { get; set; }

    /// <summary>Why not.</summary>
    public string Error { get; set; }
}

/// <summary>
/// Lists the forwarders.
/// </summary>
public record GetAuditForwarderListQuery : IQuery<AuditForwarderListDto>;

/// <summary>
/// Adds a forwarder.
/// </summary>
public record CreateAuditForwarderCommand : ICommand<Guid>
{
    /// <summary>Type.</summary>
    public AuditForwarderType Type { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Whether it delivers.</summary>
    public bool Enabled { get; set; }

    /// <summary>True to deliver the rows already in the log as well; false to start with the next row.</summary>
    public bool SendExistingLogs { get; set; }

    /// <summary>Settings.</summary>
    public AuditForwarderSettings Settings { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(CreateAuditForwarderCommand)} {{ Type = {Type}, Name = {Name}, Enabled = {Enabled} }}";
}

/// <summary>
/// Changes a forwarder. Its type cannot change. An empty header value keeps the stored one while the destination stays the same.
/// </summary>
public record UpdateAuditForwarderCommand : ICommand<Guid>
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Whether it delivers.</summary>
    public bool Enabled { get; set; }

    /// <summary>Settings.</summary>
    public AuditForwarderSettings Settings { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(UpdateAuditForwarderCommand)} {{ Id = {Id}, Name = {Name}, Enabled = {Enabled} }}";
}

/// <summary>
/// Deletes a forwarder.
/// </summary>
public record DeleteAuditForwarderCommand : ICommand<Guid>
{
    /// <summary>Id.</summary>
    public Guid ForwarderId { get; set; }
}

/// <summary>
/// Sends one test event: through a saved forwarder (<see cref="ForwarderId"/>), or with unsaved settings
/// (<see cref="Type"/> and <see cref="Settings"/>; a blank header value is taken from the saved forwarder when both are given).
/// </summary>
public record TestAuditForwarderCommand : ICommand<AuditForwarderTestResultDto>
{
    /// <summary>Saved forwarder.</summary>
    public Guid? ForwarderId { get; set; }

    /// <summary>Type of unsaved settings.</summary>
    public AuditForwarderType? Type { get; set; }

    /// <summary>Unsaved settings.</summary>
    public AuditForwarderSettings Settings { get; set; }
}

/// <summary>
/// Create validations.
/// </summary>
public sealed class CreateAuditForwarderCommandValidator : AbstractValidator<CreateAuditForwarderCommand>
{
    ///<inheritdoc cref="CreateAuditForwarderCommandValidator"/>
    public CreateAuditForwarderCommandValidator(IMilvaLocalizer localizer)
        => RuleFor(c => c).Custom((command, context) =>
        {
            var error = AuditForwarderRules.ValidateName(command.Name) ?? (command.Settings is null ? MessageKey.AuditForwarderSettingsRequired : null);

            if (error is not null)
                context.AddFailure(localizer[error]);
        });
}

/// <summary>
/// Update validations.
/// </summary>
public sealed class UpdateAuditForwarderCommandValidator : AbstractValidator<UpdateAuditForwarderCommand>
{
    ///<inheritdoc cref="UpdateAuditForwarderCommandValidator"/>
    public UpdateAuditForwarderCommandValidator(IMilvaLocalizer localizer)
        => RuleFor(c => c).Custom((command, context) =>
        {
            var error = AuditForwarderRules.ValidateName(command.Name) ?? (command.Settings is null ? MessageKey.AuditForwarderSettingsRequired : null);

            if (error is not null)
                context.AddFailure(localizer[error]);
        });
}

/// <summary>
/// Handles <see cref="GetAuditForwarderListQuery"/>.
/// </summary>
public class GetAuditForwarderListQueryHandler(IMilvaionRepositoryBase<AuditForwarder> repository, IAuditForwardingService forwarding, ISecretCipher cipher) : IInterceptable, IQueryHandler<GetAuditForwarderListQuery, AuditForwarderListDto>
{
    /// <inheritdoc/>
    public async Task<Response<AuditForwarderListDto>> Handle(GetAuditForwarderListQuery request, CancellationToken cancellationToken)
    {
        var forwarders = await repository.GetAllAsync(cancellationToken: cancellationToken);
        var last = await forwarding.GetLastChainIndexAsync(cancellationToken);

        return Response<AuditForwarderListDto>.Success(new AuditForwarderListDto
        {
            EncryptionConfigured = cipher.IsConfigured,
            LastChainIndex = last,
            Forwarders = [.. forwarders.OrderBy(f => f.Name).Select(f => ToDto(f, last))]
        });
    }

    private AuditForwarderDto ToDto(AuditForwarder forwarder, long last)
    {
        AuditForwarderSettings settings = null;

        try
        {
            settings = AuditForwarderRules.Decrypt(cipher, forwarder);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            // Encrypted with a key that is gone: shown without settings, to be saved again.
        }

        var hasSecret = !string.IsNullOrEmpty(settings?.AuthHeaderValue);

        if (settings is not null)
            settings.AuthHeaderValue = null;

        return new AuditForwarderDto
        {
            Id = forwarder.Id,
            Type = forwarder.Type,
            Name = forwarder.Name,
            Enabled = forwarder.Enabled,
            Settings = settings,
            HasAuthHeaderValue = hasSecret,
            LastForwardedChainIndex = forwarder.LastForwardedChainIndex,
            Lag = Math.Max(0, last - forwarder.LastForwardedChainIndex),
            LastSuccessAt = forwarder.LastSuccessAt,
            LastAttemptAt = forwarder.LastAttemptAt,
            LastError = forwarder.LastError,
            ConsecutiveFailures = forwarder.ConsecutiveFailures,
            CreationDate = forwarder.CreationDate
        };
    }
}

/// <summary>
/// Handles <see cref="CreateAuditForwarderCommand"/>.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request may carry a credential.
/// </remarks>
[UserActivityTrack(UserActivity.CreateAuditForwarder, RecordRequest = false)]
public record CreateAuditForwarderCommandHandler(IMilvaionRepositoryBase<AuditForwarder> Repository,
                                                 IAuditForwardingService Forwarding,
                                                 ISecretCipher Cipher,
                                                 IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<CreateAuditForwarderCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateAuditForwarderCommand request, CancellationToken cancellationToken)
    {
        if (!Cipher.IsConfigured)
            return Response<Guid>.Error(default, Localizer[MessageKey.AuditForwarderEncryptionKeyMissing]);

        if (!Enum.IsDefined(request.Type))
            return Response<Guid>.Error(default, Localizer[MessageKey.AuditForwarderInvalidType]);

        var name = request.Name.Trim();
        var normalizedName = name.ToLowerInvariant();

        if (await Repository.AnyAsync(f => f.NormalizedName == normalizedName, cancellationToken: cancellationToken))
            return Response<Guid>.Error(default, Localizer[MessageKey.AuditForwarderNameTaken]);

        var settings = AuditForwarderRules.Merge(request.Type, request.Settings, stored: null);
        var error = AuditForwarderRules.Validate(request.Type, settings);

        if (error is not null)
            return Response<Guid>.Error(default, Localizer[error]);

        var forwarder = new AuditForwarder
        {
            Id = Guid.CreateVersion7(),
            Type = request.Type,
            Name = name,
            NormalizedName = normalizedName,
            Enabled = request.Enabled,
            LastForwardedChainIndex = request.SendExistingLogs ? 0 : await Forwarding.GetLastChainIndexAsync(cancellationToken)
        };

        AuditForwarderRules.Encrypt(Cipher, forwarder, settings);

        await Repository.AddAsync(forwarder, cancellationToken);

        return Response<Guid>.Success(forwarder.Id);
    }
}

/// <summary>
/// Handles <see cref="UpdateAuditForwarderCommand"/>.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request may carry a credential.
/// </remarks>
[UserActivityTrack(UserActivity.UpdateAuditForwarder, RecordRequest = false)]
public record UpdateAuditForwarderCommandHandler(IMilvaionRepositoryBase<AuditForwarder> Repository,
                                                 ISecretCipher Cipher,
                                                 IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<UpdateAuditForwarderCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateAuditForwarderCommand request, CancellationToken cancellationToken)
    {
        if (!Cipher.IsConfigured)
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.AuditForwarderEncryptionKeyMissing]);

        var forwarder = await Repository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (forwarder is null)
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.AuditForwarderNotFound]);

        var name = request.Name.Trim();
        var normalizedName = name.ToLowerInvariant();

        if (await Repository.AnyAsync(f => f.NormalizedName == normalizedName && f.Id != request.Id, cancellationToken: cancellationToken))
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.AuditForwarderNameTaken]);

        var stored = AuditForwarderStore.TryDecrypt(Cipher, forwarder);
        var settings = AuditForwarderRules.Merge(forwarder.Type, request.Settings, stored);
        var error = AuditForwarderRules.Validate(forwarder.Type, settings);

        if (error is not null)
            return Response<Guid>.Error(request.Id, Localizer[error]);

        forwarder.Name = name;
        forwarder.NormalizedName = normalizedName;
        forwarder.Enabled = request.Enabled;

        AuditForwarderRules.Encrypt(Cipher, forwarder, settings);

        // Only these: the delivery state belongs to the forwarding service, which may be moving it right now.
        await Repository.UpdateAsync(forwarder, cancellationToken, f => f.Name, f => f.NormalizedName, f => f.Enabled, f => f.EncryptedSettings, f => f.KeyId);

        return Response<Guid>.Success(forwarder.Id);
    }
}

/// <summary>
/// Handles <see cref="DeleteAuditForwarderCommand"/>.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteAuditForwarder)]
public record DeleteAuditForwarderCommandHandler(IMilvaionRepositoryBase<AuditForwarder> Repository, IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<DeleteAuditForwarderCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteAuditForwarderCommand request, CancellationToken cancellationToken)
    {
        var forwarder = await Repository.GetByIdAsync(request.ForwarderId, cancellationToken: cancellationToken);

        if (forwarder is null)
            return Response<Guid>.Error(request.ForwarderId, Localizer[MessageKey.AuditForwarderNotFound]);

        await Repository.DeleteAsync(forwarder, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.ForwarderId);
    }
}

/// <summary>
/// Handles <see cref="TestAuditForwarderCommand"/>. The answer says why a test failed: only those who may change the
/// forwarders run it, and they need the reason to fix the settings.
/// </summary>
[UserActivityTrack(UserActivity.TestAuditForwarder, RecordRequest = false)]
public record TestAuditForwarderCommandHandler(IMilvaionRepositoryBase<AuditForwarder> Repository,
                                               IAuditForwardingService Forwarding,
                                               ISecretCipher Cipher,
                                               IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<TestAuditForwarderCommand, AuditForwarderTestResultDto>
{
    /// <inheritdoc/>
    public async Task<Response<AuditForwarderTestResultDto>> Handle(TestAuditForwarderCommand request, CancellationToken cancellationToken)
    {
        AuditForwarder saved = null;

        if (request.ForwarderId is { } id)
        {
            saved = await Repository.GetByIdAsync(id, cancellationToken: cancellationToken);

            if (saved is null)
                return Response<AuditForwarderTestResultDto>.Error(null, Localizer[MessageKey.AuditForwarderNotFound]);
        }

        var stored = saved is null ? null : AuditForwarderStore.TryDecrypt(Cipher, saved);
        var type = saved?.Type ?? request.Type ?? (AuditForwarderType)255;
        var settings = request.Settings is null ? stored : AuditForwarderRules.Merge(type, request.Settings, stored);
        var error = Enum.IsDefined(type) ? AuditForwarderRules.Validate(type, settings) : MessageKey.AuditForwarderInvalidType;

        if (error is not null)
            return Response<AuditForwarderTestResultDto>.Error(null, Localizer[error]);

        var failure = await Forwarding.TestAsync(type, settings, cancellationToken);

        return Response<AuditForwarderTestResultDto>.Success(new AuditForwarderTestResultDto { Success = failure is null, Error = failure });
    }
}

/// <summary>
/// Reading stored settings.
/// </summary>
public static class AuditForwarderStore
{
    /// <summary>
    /// The settings of <paramref name="forwarder"/>, or null when they were encrypted with a key that is gone.
    /// </summary>
    public static AuditForwarderSettings TryDecrypt(ISecretCipher cipher, AuditForwarder forwarder)
    {
        try
        {
            return AuditForwarderRules.Decrypt(cipher, forwarder);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return null;
        }
    }
}
