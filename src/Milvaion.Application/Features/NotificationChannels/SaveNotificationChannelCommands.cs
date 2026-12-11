using FluentValidation;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using System.Text.Json;

namespace Milvaion.Application.Features.NotificationChannels;

/// <summary>
/// Creates a notification channel.
/// </summary>
public record CreateNotificationChannelCommand : ICommand<Guid>
{
    /// <summary>Type.</summary>
    public NotificationChannelType Type { get; set; }

    /// <summary>Name that alert rules and approvals refer to.</summary>
    public string Name { get; set; }

    /// <summary>Whether messages are sent through it.</summary>
    public bool Enabled { get; set; }

    /// <summary>Project whose messages it carries. Null for all.</summary>
    public int? ProjectId { get; set; }

    /// <summary>Settings of the type.</summary>
    public NotificationChannelSettings Settings { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(CreateNotificationChannelCommand)} {{ Type = {Type}, Name = {Name}, Enabled = {Enabled} }}";
}

/// <summary>
/// Replaces the settings of a notification channel. Its type and project cannot change. An empty secret keeps the stored one.
/// </summary>
public record UpdateNotificationChannelCommand : ICommand<Guid>
{
    /// <summary>Id of the channel.</summary>
    public Guid Id { get; set; }

    /// <summary>Name that alert rules and approvals refer to.</summary>
    public string Name { get; set; }

    /// <summary>Whether messages are sent through it.</summary>
    public bool Enabled { get; set; }

    /// <summary>Settings of the type.</summary>
    public NotificationChannelSettings Settings { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(UpdateNotificationChannelCommand)} {{ Id = {Id}, Name = {Name}, Enabled = {Enabled} }}";
}

/// <summary>
/// Channel creation validations. The settings are validated in the handler.
/// </summary>
public sealed class CreateNotificationChannelCommandValidator : AbstractValidator<CreateNotificationChannelCommand>
{
    ///<inheritdoc cref="CreateNotificationChannelCommandValidator"/>
    public CreateNotificationChannelCommandValidator(IMilvaLocalizer localizer)
        => RuleFor(c => c).Custom((command, context) =>
        {
            var error = NotificationChannelRules.ValidateName(command.Name);

            if (error is null && command.Settings is null)
                error = MessageKey.NotificationChannelSettingsRequired;

            if (error is not null)
                context.AddFailure(localizer[error]);
        });
}

/// <summary>
/// Channel update validations. The settings are validated in the handler, which knows the type.
/// </summary>
public sealed class UpdateNotificationChannelCommandValidator : AbstractValidator<UpdateNotificationChannelCommand>
{
    ///<inheritdoc cref="UpdateNotificationChannelCommandValidator"/>
    public UpdateNotificationChannelCommandValidator(IMilvaLocalizer localizer)
        => RuleFor(c => c).Custom((command, context) =>
        {
            var error = NotificationChannelRules.ValidateName(command.Name);

            if (error is null && command.Settings is null)
                error = MessageKey.NotificationChannelSettingsRequired;

            if (error is not null)
                context.AddFailure(localizer[error]);
        });
}

/// <summary>
/// Handles channel creation.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request carries secrets.
/// </remarks>
[UserActivityTrack(UserActivity.CreateNotificationChannel, RecordRequest = false)]
public record CreateNotificationChannelCommandHandler(IMilvaionRepositoryBase<NotificationChannel> ChannelRepository,
                                                      IProjectDirectory ProjectDirectory,
                                                      NotificationChannelAccess Access,
                                                      ISecretCipher Cipher,
                                                      INotificationChannelRegistry Registry,
                                                      IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<CreateNotificationChannelCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateNotificationChannelCommand request, CancellationToken cancellationToken)
    {
        if (!Cipher.IsConfigured)
            return Response<Guid>.Error(default, Localizer[MessageKey.NotificationChannelEncryptionKeyMissing]);

        using var scope = Access.EnterScope();

        if (!Access.Allows(request.ProjectId))
            return Response<Guid>.Error(default, Localizer[MessageKey.NotificationChannelProjectNotAllowed]);

        var name = request.Name.Trim();
        var normalizedName = name.ToLowerInvariant();

        if (await ChannelRepository.AnyAsync(c => c.ProjectId == request.ProjectId && c.NormalizedName == normalizedName, cancellationToken: cancellationToken))
            return Response<Guid>.Error(default, Localizer[MessageKey.NotificationChannelNameTaken]);

        if (request.ProjectId is not null && await ProjectDirectory.FindByIdAsync(request.ProjectId.Value, cancellationToken) is null)
            return Response<Guid>.Error(default, Localizer[MessageKey.NotificationChannelProjectNotFound]);

        var settings = NotificationChannelRules.Merge(request.Type, request.Settings, stored: null);
        var error = NotificationChannelRules.Validate(request.Type, settings);

        if (error is not null)
            return Response<Guid>.Error(default, Localizer[error]);

        var channel = new NotificationChannel
        {
            Id = Guid.CreateVersion7(),
            ProjectId = request.ProjectId,
            Type = request.Type,
            Name = name,
            NormalizedName = normalizedName,
            Enabled = request.Enabled
        };

        NotificationChannelRules.Encrypt(Cipher, channel, settings);

        await ChannelRepository.AddAsync(channel, cancellationToken);

        await Registry.InvalidateAsync(cancellationToken);

        return Response<Guid>.Success(channel.Id);
    }
}

/// <summary>
/// Handles channel updates.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request may carry secrets.
/// </remarks>
[UserActivityTrack(UserActivity.UpdateNotificationChannel, RecordRequest = false)]
public record UpdateNotificationChannelCommandHandler(IMilvaionRepositoryBase<NotificationChannel> ChannelRepository,
                                                      NotificationChannelAccess Access,
                                                      ISecretCipher Cipher,
                                                      INotificationChannelRegistry Registry,
                                                      IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<UpdateNotificationChannelCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateNotificationChannelCommand request, CancellationToken cancellationToken)
    {
        if (!Cipher.IsConfigured)
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.NotificationChannelEncryptionKeyMissing]);

        using var scope = Access.EnterScope();

        var channel = await ChannelRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (channel is null || !Access.Allows(channel.ProjectId))
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.NotificationChannelNotFound]);

        var name = request.Name.Trim();
        var normalizedName = name.ToLowerInvariant();

        if (await ChannelRepository.AnyAsync(c => c.ProjectId == channel.ProjectId && c.NormalizedName == normalizedName && c.Id != request.Id, cancellationToken: cancellationToken))
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.NotificationChannelNameTaken]);

        var stored = TryDecrypt(channel);
        var settings = NotificationChannelRules.Merge(channel.Type, request.Settings, stored);

        if (NotificationChannelRules.LosesPassword(settings, stored))
            return Response<Guid>.Error(request.Id, Localizer[MessageKey.NotificationChannelPasswordRequired]);

        var error = NotificationChannelRules.Validate(channel.Type, settings);

        if (error is not null)
            return Response<Guid>.Error(request.Id, Localizer[error]);

        channel.Name = name;
        channel.NormalizedName = normalizedName;
        channel.Enabled = request.Enabled;

        NotificationChannelRules.Encrypt(Cipher, channel, settings);

        await ChannelRepository.UpdateAsync(channel, cancellationToken);

        await Registry.InvalidateAsync(cancellationToken);

        return Response<Guid>.Success(channel.Id);
    }

    // Settings encrypted with a key that is gone can only be replaced.
    private NotificationChannelSettings TryDecrypt(NotificationChannel channel)
    {
        try
        {
            return NotificationChannelRules.Decrypt(Cipher, channel);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return null;
        }
    }
}
