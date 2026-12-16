using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.Secrets;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvaion.Application.Interfaces.Workflows;
using Milvasoft.Types.Structs;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers;

/// <summary>
/// Lists the triggers of a workflow.
/// </summary>
public record GetWorkflowTriggersQuery : IQuery<List<WorkflowTriggerDto>>
{
    /// <summary>
    /// Workflow id.
    /// </summary>
    public Guid WorkflowId { get; set; }
}

/// <summary>
/// Creates a trigger: a webhook, or an event trigger of another kind with its settings.
/// </summary>
public record CreateWorkflowTriggerCommand : ICommand<WorkflowTriggerTokenDto>
{
    /// <summary>
    /// The workflow it triggers.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// What starts its runs. Default: a webhook.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public WorkflowTriggerKind Kind { get; set; } = WorkflowTriggerKind.Webhook;

    /// <summary>
    /// Settings of an event trigger (see the settings of its kind). Not for a webhook.
    /// </summary>
    public JsonObject Config { get; set; }

    /// <summary>
    /// Secret of the project requests are signed with. Null for requests that are not signed. Webhooks only.
    /// </summary>
    public string SecretName { get; set; }

    /// <summary>
    /// How long a request waits for the run to finish, in seconds (1 to 60). Null answers right away. Webhooks only.
    /// </summary>
    public int? ResponseTimeoutSeconds { get; set; }

    /// <summary>
    /// Requests accepted per minute, by each API instance, for a webhook; runs started per minute for other kinds.
    /// </summary>
    public int RateLimitPerMinute { get; set; } = 60;

    /// <summary>
    /// Whether it is on.
    /// </summary>
    public bool IsEnabled { get; set; } = true;
}

/// <summary>
/// Changes a trigger. Fields that are not sent stay as they are. The kind cannot change.
/// </summary>
public record UpdateWorkflowTriggerCommand : ICommand<bool>
{
    /// <summary>
    /// Trigger id.
    /// </summary>
    public Guid TriggerId { get; set; }

    /// <summary>
    /// Name.
    /// </summary>
    public UpdateProperty<string> Name { get; set; }

    /// <summary>
    /// A disabled webhook answers like one that does not exist; a disabled event trigger does not look for events.
    /// </summary>
    public UpdateProperty<bool> IsEnabled { get; set; }

    /// <summary>
    /// Settings of an event trigger.
    /// </summary>
    public UpdateProperty<JsonObject> Config { get; set; }

    /// <summary>
    /// Secret of the project requests are signed with. Null for requests that are not signed. Webhooks only.
    /// </summary>
    public UpdateProperty<string> SecretName { get; set; }

    /// <summary>
    /// How long a request waits for the run to finish, in seconds (1 to 60). Null answers right away. Webhooks only.
    /// </summary>
    public UpdateProperty<int?> ResponseTimeoutSeconds { get; set; }

    /// <summary>
    /// Requests accepted per minute for a webhook; runs started per minute for other kinds.
    /// </summary>
    public UpdateProperty<int> RateLimitPerMinute { get; set; }

    /// <summary>
    /// Forgets what an event trigger has seen: its watermark, its state, its last error and the events it handled, so
    /// files and values it already fired for fire again.
    /// </summary>
    public bool ResetState { get; set; }
}

/// <summary>
/// Gives a webhook trigger a new token. The old one stops working right away.
/// </summary>
public record RotateWorkflowTriggerTokenCommand : ICommand<WorkflowTriggerTokenDto>
{
    /// <summary>
    /// Trigger id.
    /// </summary>
    public Guid TriggerId { get; set; }
}

/// <summary>
/// Deletes a trigger.
/// </summary>
public record DeleteWorkflowTriggerCommand : ICommand<bool>
{
    /// <summary>
    /// Trigger id.
    /// </summary>
    public Guid TriggerId { get; set; }
}

/// <summary>
/// Tries the settings of an event trigger once: reaches the source, reads a few events and evaluates the condition and
/// the input template on them. Starts no run, and acknowledges, marks, moves or deletes nothing. A flow trigger is tried
/// on the last end of its job or workflow; a polling trigger that runs a job is only checked, since the job would run.
/// </summary>
public record TestWorkflowTriggerCommand : ICommand<WorkflowTriggerTestDto>
{
    /// <summary>
    /// The workflow of the trigger.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// A saved trigger whose settings are tried when <see cref="Config"/> is not sent.
    /// </summary>
    public Guid? TriggerId { get; set; }

    /// <summary>
    /// Kind of the settings.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public WorkflowTriggerKind Kind { get; set; }

    /// <summary>
    /// The settings to try, for example before they are saved.
    /// </summary>
    public JsonObject Config { get; set; }
}

/// <summary>
/// Validator for <see cref="CreateWorkflowTriggerCommand"/>.
/// </summary>
public sealed class CreateWorkflowTriggerCommandValidator : AbstractValidator<CreateWorkflowTriggerCommand>
{
    /// <inheritdoc cref="CreateWorkflowTriggerCommandValidator"/>
    public CreateWorkflowTriggerCommandValidator()
    {
        RuleFor(x => x.WorkflowId).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.ResponseTimeoutSeconds).InclusiveBetween(1, 60);
        RuleFor(x => x.RateLimitPerMinute).InclusiveBetween(1, 10_000);
        RuleFor(x => x.Config).NotNull().When(x => !WorkflowTriggerPage.IsPage(x.Kind) && x.Kind != WorkflowTriggerKind.Webhook).WithMessage("An event trigger needs its settings.");
    }
}

/// <summary>
/// Validator for <see cref="UpdateWorkflowTriggerCommand"/>.
/// </summary>
public sealed class UpdateWorkflowTriggerCommandValidator : AbstractValidator<UpdateWorkflowTriggerCommand>
{
    /// <inheritdoc cref="UpdateWorkflowTriggerCommandValidator"/>
    public UpdateWorkflowTriggerCommandValidator()
    {
        RuleFor(x => x.TriggerId).NotEmpty();
        RuleFor(x => x.Name.Value).NotEmpty().MaximumLength(100).When(x => x.Name.IsUpdated);
        RuleFor(x => x.ResponseTimeoutSeconds.Value).InclusiveBetween(1, 60).When(x => x.ResponseTimeoutSeconds.IsUpdated);
        RuleFor(x => x.RateLimitPerMinute.Value).InclusiveBetween(1, 10_000).When(x => x.RateLimitPerMinute.IsUpdated);
    }
}

/// <summary>
/// Validator for <see cref="TestWorkflowTriggerCommand"/>.
/// </summary>
public sealed class TestWorkflowTriggerCommandValidator : AbstractValidator<TestWorkflowTriggerCommand>
{
    /// <inheritdoc cref="TestWorkflowTriggerCommandValidator"/>
    public TestWorkflowTriggerCommandValidator()
    {
        RuleFor(x => x.WorkflowId).NotEmpty();
        RuleFor(x => x.Kind).IsInEnum().Must(k => !WorkflowTriggerPage.HasToken(k) && k != WorkflowTriggerKind.Endpoint).WithMessage("A webhook, a form, a chat and an endpoint are tried by calling them.");
        RuleFor(x => x.Config).NotNull().When(x => x.TriggerId == null).WithMessage("Send the settings, or the id of a saved trigger.");
    }
}

/// <summary>
/// Handles the list.
/// </summary>
public class GetWorkflowTriggersQueryHandler(IMilvaionRepositoryBase<WorkflowTrigger> triggerRepository) : IInterceptable, IQueryHandler<GetWorkflowTriggersQuery, List<WorkflowTriggerDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<WorkflowTriggerDto>>> Handle(GetWorkflowTriggersQuery request, CancellationToken cancellationToken)
        => Response<List<WorkflowTriggerDto>>.Success([.. (await triggerRepository.GetAllAsync(t => t.WorkflowId == request.WorkflowId, projection: WorkflowTriggerDto.Projection, cancellationToken: cancellationToken)).OrderBy(t => t.Id)]);
}

/// <summary>
/// Handles creation. Without the [Log] interceptor, because the response carries the token.
/// </summary>
[UserActivityTrack(UserActivity.CreateWorkflowTrigger, RecordRequest = false)]
public record CreateWorkflowTriggerCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository,
                                                  IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                                  IMilvaionRepositoryBase<ProjectSecret> SecretRepository,
                                                  IMilvaionRepositoryBase<ScheduledJob> JobRepository,
                                                  IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<CreateWorkflowTriggerCommand, WorkflowTriggerTokenDto>
{
    /// <inheritdoc/>
    public async Task<Response<WorkflowTriggerTokenDto>> Handle(CreateWorkflowTriggerCommand request, CancellationToken cancellationToken)
    {
        var workflow = await WorkflowRepository.GetByIdAsync(request.WorkflowId, projection: w => new Workflow { Id = w.Id, ProjectId = w.ProjectId }, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<WorkflowTriggerTokenDto>.Error(default, "Workflow not found.");

        var trigger = new WorkflowTrigger
        {
            Id = Guid.CreateVersion7(),
            ProjectId = workflow.ProjectId,
            WorkflowId = workflow.Id,
            Name = request.Name.Trim(),
            Kind = request.Kind,
            IsEnabled = request.IsEnabled,
            RateLimitPerMinute = request.RateLimitPerMinute,
        };

        if (WorkflowTriggerPage.IsPage(request.Kind))
        {
            var page = WorkflowTriggerPage.Parse(request.Kind, request.Config, out var pageErrors);

            if (pageErrors.Count > 0)
                return Response<WorkflowTriggerTokenDto>.Error(default, string.Join(' ', pageErrors));

            var pageToken = WorkflowTriggerToken.Create();

            trigger.Config = page.ToJson();
            trigger.TokenHash = WorkflowTriggerToken.Hash(pageToken);
            trigger.ResponseTimeoutSeconds = request.ResponseTimeoutSeconds ?? (request.Kind == WorkflowTriggerKind.Chat ? WorkflowTriggerPage.DefaultChatTimeoutSeconds : null);

            await TriggerRepository.AddAsync(trigger, cancellationToken: cancellationToken);

            return Response<WorkflowTriggerTokenDto>.Success(new WorkflowTriggerTokenDto { Id = trigger.Id, Token = pageToken, Path = WorkflowTriggerPage.GetPath(request.Kind, pageToken) });
        }

        if (request.Kind == WorkflowTriggerKind.Endpoint)
        {
            var endpoint = WorkflowEndpoint.Parse(request.Config, out var endpointErrors);

            if (endpointErrors.Count > 0)
                return Response<WorkflowTriggerTokenDto>.Error(default, string.Join(' ', endpointErrors));

            if (await WorkflowEndpointRules.FindClashAsync(TriggerRepository, endpoint, null, cancellationToken) is { } clash)
                return Response<WorkflowTriggerTokenDto>.Error(default, clash);

            var endpointSecret = WorkflowTriggerSecret.Normalize(request.SecretName);

            if (endpointSecret != null)
            {
                if (!HttpContextAccessor.CanChooseSecretTarget())
                    return Response<WorkflowTriggerTokenDto>.Error(default, WorkflowTriggerSecret.MissingPermissionMessage);

                if (!await SecretRepository.ExistsAsync(endpointSecret, cancellationToken))
                    return Response<WorkflowTriggerTokenDto>.Error(default, WorkflowTriggerSecret.NotFoundMessage);
            }

            trigger.Config = endpoint.ToJson();
            trigger.SecretName = endpointSecret;
            trigger.ResponseTimeoutSeconds = request.ResponseTimeoutSeconds ?? WorkflowEndpoint.DefaultTimeoutSeconds;

            await TriggerRepository.AddAsync(trigger, cancellationToken: cancellationToken);

            return Response<WorkflowTriggerTokenDto>.Success(new WorkflowTriggerTokenDto { Id = trigger.Id });
        }

        if (request.Kind != WorkflowTriggerKind.Webhook)
        {
            var (config, error) = await EventTriggerRules.CheckAsync(request.Kind, request.Config, workflow.Id, null, this, cancellationToken);

            if (error != null)
                return Response<WorkflowTriggerTokenDto>.Error(default, error);

            EventTriggerRules.Apply(trigger, config);

            await TriggerRepository.AddAsync(trigger, cancellationToken: cancellationToken);

            return Response<WorkflowTriggerTokenDto>.Success(new WorkflowTriggerTokenDto { Id = trigger.Id });
        }

        var secretName = WorkflowTriggerSecret.Normalize(request.SecretName);
        var preset = WebhookPresetConfig.Parse(request.Config, out var presetErrors);

        if (presetErrors.Count > 0)
            return Response<WorkflowTriggerTokenDto>.Error(default, string.Join(' ', presetErrors));

        if (preset != null && secretName == null)
            return Response<WorkflowTriggerTokenDto>.Error(default, WorkflowTriggerSecret.PresetNeedsSecretMessage);

        // Before the secret is looked up, so the answer does not tell which secrets exist.
        if ((secretName != null || preset != null) && !HttpContextAccessor.CanChooseSecretTarget())
            return Response<WorkflowTriggerTokenDto>.Error(default, WorkflowTriggerSecret.MissingPermissionMessage);

        foreach (var name in (preset?.SecretNames ?? []).Prepend(secretName))
        {
            if (!await SecretRepository.ExistsAsync(name, cancellationToken))
                return Response<WorkflowTriggerTokenDto>.Error(default, WorkflowTriggerSecret.NotFoundMessage);
        }

        trigger.Config = preset?.ToJson();

        var token = WorkflowTriggerToken.Create();

        trigger.TokenHash = WorkflowTriggerToken.Hash(token);
        trigger.SecretName = secretName;
        trigger.ResponseTimeoutSeconds = request.ResponseTimeoutSeconds;

        await TriggerRepository.AddAsync(trigger, cancellationToken: cancellationToken);

        return Response<WorkflowTriggerTokenDto>.Success(new WorkflowTriggerTokenDto { Id = trigger.Id, Token = token, Path = WorkflowTriggerToken.GetPath(token) });
    }
}

/// <summary>
/// Handles updates.
/// </summary>
[UserActivityTrack(UserActivity.UpdateWorkflowTrigger, RecordRequest = false)]
public record UpdateWorkflowTriggerCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository,
                                                  IMilvaionRepositoryBase<ProjectSecret> SecretRepository,
                                                  IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                                  IMilvaionRepositoryBase<ScheduledJob> JobRepository,
                                                  IHttpContextAccessor HttpContextAccessor,
                                                  IEventTriggerStore TriggerStore = null) : IInterceptable, ICommandHandler<UpdateWorkflowTriggerCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(UpdateWorkflowTriggerCommand request, CancellationToken cancellationToken)
    {
        var trigger = await TriggerRepository.GetByIdAsync(request.TriggerId, cancellationToken: cancellationToken);

        if (trigger == null)
            return Response<bool>.Error(false, "Trigger not found.");

        var isWebhook = trigger.Kind == WorkflowTriggerKind.Webhook;
        var isPage = WorkflowTriggerPage.IsPage(trigger.Kind);
        var isEndpoint = trigger.Kind == WorkflowTriggerKind.Endpoint;

        if (!isWebhook && !isEndpoint && request.SecretName.IsUpdated)
            return Response<bool>.Error(false, "Only a webhook and an endpoint have a secret.");

        if (!isWebhook && !isPage && !isEndpoint && request.ResponseTimeoutSeconds.IsUpdated)
            return Response<bool>.Error(false, "Only a webhook, a form, a chat and an endpoint have a response timeout.");

        if ((isWebhook || isPage || isEndpoint) && request.ResetState)
            return Response<bool>.Error(false, "A webhook, a form, a chat and an endpoint have no state.");

        if (isEndpoint && request.Config.IsUpdated)
        {
            var endpoint = WorkflowEndpoint.Parse(request.Config.Value, out var endpointErrors);

            if (endpointErrors.Count > 0)
                return Response<bool>.Error(false, string.Join(' ', endpointErrors));

            if (await WorkflowEndpointRules.FindClashAsync(TriggerRepository, endpoint, trigger.Id, cancellationToken) is { } clash)
                return Response<bool>.Error(false, clash);

            trigger.Config = endpoint.ToJson();
        }

        if (isPage && request.Config.IsUpdated)
        {
            var page = WorkflowTriggerPage.Parse(trigger.Kind, request.Config.Value, out var pageErrors);

            if (pageErrors.Count > 0)
                return Response<bool>.Error(false, string.Join(' ', pageErrors));

            trigger.Config = page.ToJson();
        }

        if (request.SecretName.IsUpdated)
        {
            var secretName = WorkflowTriggerSecret.Normalize(request.SecretName.Value);

            // Removing the signature check is a change of the secret too. Checked before anything is changed on the
            // tracked row and before the secret is looked up.
            if (secretName != trigger.SecretName && !HttpContextAccessor.CanChooseSecretTarget())
                return Response<bool>.Error(false, WorkflowTriggerSecret.MissingPermissionMessage);

            if (!await SecretRepository.ExistsAsync(secretName, cancellationToken))
                return Response<bool>.Error(false, WorkflowTriggerSecret.NotFoundMessage);

            trigger.SecretName = secretName;
        }

        if (isWebhook && request.Config.IsUpdated)
        {
            var preset = WebhookPresetConfig.Parse(request.Config.Value, out var presetErrors);

            if (presetErrors.Count > 0)
                return Response<bool>.Error(false, string.Join(' ', presetErrors));

            var json = preset?.ToJson();

            // The service a webhook trusts, and the secrets it checks, are chosen like its secret.
            if (json != trigger.Config && !HttpContextAccessor.CanChooseSecretTarget())
                return Response<bool>.Error(false, WorkflowTriggerSecret.MissingPermissionMessage);

            foreach (var name in preset?.SecretNames ?? [])
            {
                if (!await SecretRepository.ExistsAsync(name, cancellationToken))
                    return Response<bool>.Error(false, WorkflowTriggerSecret.NotFoundMessage);
            }

            trigger.Config = json;
        }

        if (isWebhook && trigger.Config != null && trigger.SecretName == null)
            return Response<bool>.Error(false, WorkflowTriggerSecret.PresetNeedsSecretMessage);

        if (!isWebhook && !isPage && !isEndpoint && request.Config.IsUpdated)
        {
            var (config, error) = await EventTriggerRules.CheckAsync(trigger.Kind, request.Config.Value, trigger.WorkflowId, trigger, this, cancellationToken);

            if (error != null)
                return Response<bool>.Error(false, error);

            EventTriggerRules.Apply(trigger, config);
        }

        if (request.Name.IsUpdated)
            trigger.Name = request.Name.Value.Trim();

        if (request.IsEnabled.IsUpdated)
        {
            // Turned on again: it looks right away.
            if (request.IsEnabled.Value && !trigger.IsEnabled)
                trigger.NextCheckAt = null;

            trigger.IsEnabled = request.IsEnabled.Value;
        }

        if (request.ResponseTimeoutSeconds.IsUpdated)
            trigger.ResponseTimeoutSeconds = request.ResponseTimeoutSeconds.Value;

        if (request.RateLimitPerMinute.IsUpdated)
            trigger.RateLimitPerMinute = request.RateLimitPerMinute.Value;

        if (request.ResetState)
        {
            trigger.Watermark = null;
            trigger.RuntimeState = null;
            trigger.LastError = null;
            trigger.LastErrorAt = null;
            trigger.NextCheckAt = null;
        }

        await TriggerRepository.UpdateAsync(trigger, cancellationToken: cancellationToken);

        if (request.ResetState && TriggerStore != null)
            await TriggerStore.ForgetEventsAsync(trigger.Id, cancellationToken);

        return Response<bool>.Success(true);
    }
}

/// <summary>
/// Handles rotation. Without the [Log] interceptor, because the response carries the token.
/// </summary>
[UserActivityTrack(UserActivity.RotateWorkflowTriggerToken)]
public record RotateWorkflowTriggerTokenCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository) : IInterceptable, ICommandHandler<RotateWorkflowTriggerTokenCommand, WorkflowTriggerTokenDto>
{
    /// <inheritdoc/>
    public async Task<Response<WorkflowTriggerTokenDto>> Handle(RotateWorkflowTriggerTokenCommand request, CancellationToken cancellationToken)
    {
        var trigger = await TriggerRepository.GetByIdAsync(request.TriggerId, cancellationToken: cancellationToken);

        if (trigger == null)
            return Response<WorkflowTriggerTokenDto>.Error(default, "Trigger not found.");

        if (!WorkflowTriggerPage.HasToken(trigger.Kind))
            return Response<WorkflowTriggerTokenDto>.Error(default, "Only a webhook, a form and a chat have an address.");

        var token = WorkflowTriggerToken.Create();

        trigger.TokenHash = WorkflowTriggerToken.Hash(token);

        await TriggerRepository.UpdateAsync(trigger, cancellationToken: cancellationToken);

        return Response<WorkflowTriggerTokenDto>.Success(new WorkflowTriggerTokenDto { Id = trigger.Id, Token = token, Path = trigger.Kind == WorkflowTriggerKind.Webhook ? WorkflowTriggerToken.GetPath(token) : WorkflowTriggerPage.GetPath(trigger.Kind, token) });
    }
}

/// <summary>
/// Handles deletion.
/// </summary>
[UserActivityTrack(UserActivity.DeleteWorkflowTrigger)]
public record DeleteWorkflowTriggerCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository,
                                                  Milvaion.Application.Interfaces.Workflows.IEventTriggerResources Resources = null) : IInterceptable, ICommandHandler<DeleteWorkflowTriggerCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(DeleteWorkflowTriggerCommand request, CancellationToken cancellationToken)
    {
        var trigger = await TriggerRepository.GetByIdAsync(request.TriggerId, cancellationToken: cancellationToken);

        if (trigger == null)
            return Response<bool>.Error(false, "Trigger not found.");

        await TriggerRepository.DeleteAsync(trigger, cancellationToken: cancellationToken);

        // A database trigger's slot keeps WAL on the database until it is dropped. The trigger is gone either way; what
        // could not be dropped is told.
        var problem = Resources == null ? null : await Resources.ReleaseAsync(trigger, cancellationToken);

        return problem == null ? Response<bool>.Success(true) : Response<bool>.Success(true, problem);
    }
}

/// <summary>
/// Handles tests. Without the [Log] interceptor: the settings and what the test read are not for logs.
/// </summary>
[UserActivityTrack(UserActivity.TestWorkflowTrigger)]
public record TestWorkflowTriggerCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository,
                                                IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                                IMilvaionRepositoryBase<ProjectSecret> SecretRepository,
                                                IMilvaionRepositoryBase<ScheduledJob> JobRepository,
                                                IHttpContextAccessor HttpContextAccessor,
                                                IEventTriggerTester Tester = null) : IInterceptable, ICommandHandler<TestWorkflowTriggerCommand, WorkflowTriggerTestDto>
{
    /// <inheritdoc/>
    public async Task<Response<WorkflowTriggerTestDto>> Handle(TestWorkflowTriggerCommand request, CancellationToken cancellationToken)
    {
        if (Tester == null)
            return Response<WorkflowTriggerTestDto>.Error(default, "Event triggers are not available on this server.");

        var workflow = await WorkflowRepository.GetByIdAsync(request.WorkflowId, projection: w => new Workflow { Id = w.Id, ProjectId = w.ProjectId }, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<WorkflowTriggerTestDto>.Error(default, "Workflow not found.");

        WorkflowTrigger saved = null;

        if (request.TriggerId is Guid triggerId)
        {
            saved = await TriggerRepository.GetFirstOrDefaultAsync(t => t.Id == triggerId && t.WorkflowId == workflow.Id, cancellationToken: cancellationToken);

            if (saved == null)
                return Response<WorkflowTriggerTestDto>.Error(default, "Trigger not found.");

            if (saved.Kind != request.Kind)
                return Response<WorkflowTriggerTestDto>.Error(default, "The kind of a trigger cannot change.");
        }

        var json = request.Config ?? (JsonNode.Parse(saved.Config ?? "{}") as JsonObject);

        // A test sends the secrets where the settings say, as the saved trigger would.
        var (config, error) = await EventTriggerRules.CheckAsync(request.Kind, json, workflow.Id, saved, new EventTriggerRules.Context(SecretRepository, WorkflowRepository, JobRepository, HttpContextAccessor), cancellationToken);

        if (error != null)
            return Response<WorkflowTriggerTestDto>.Error(default, error);

        var trigger = new WorkflowTrigger
        {
            Id = saved?.Id ?? Guid.Empty,
            ProjectId = workflow.ProjectId,
            WorkflowId = workflow.Id,
            Name = saved?.Name ?? "Test",
            Kind = request.Kind,
            Watermark = saved?.Watermark,
        };

        EventTriggerRules.Apply(trigger, config);

        return Response<WorkflowTriggerTestDto>.Success(await Tester.TestAsync(trigger, config, cancellationToken));
    }
}

/// <summary>
/// The rules of the settings of event triggers that need the database.
/// </summary>
public static class EventTriggerRules
{
    /// <summary>
    /// What the rules read.
    /// </summary>
    public sealed record Context(IMilvaionRepositoryBase<ProjectSecret> SecretRepository,
                                 IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                 IMilvaionRepositoryBase<ScheduledJob> JobRepository,
                                 IHttpContextAccessor HttpContextAccessor);

    internal static Task<(EventTriggerConfig Config, string Error)> CheckAsync(WorkflowTriggerKind kind, JsonObject json, Guid workflowId, WorkflowTrigger existing, CreateWorkflowTriggerCommandHandler handler, CancellationToken cancellationToken)
        => CheckAsync(kind, json, workflowId, existing, new Context(handler.SecretRepository, handler.WorkflowRepository, handler.JobRepository, handler.HttpContextAccessor), cancellationToken);

    internal static Task<(EventTriggerConfig Config, string Error)> CheckAsync(WorkflowTriggerKind kind, JsonObject json, Guid workflowId, WorkflowTrigger existing, UpdateWorkflowTriggerCommandHandler handler, CancellationToken cancellationToken)
        => CheckAsync(kind, json, workflowId, existing, new Context(handler.SecretRepository, handler.WorkflowRepository, handler.JobRepository, handler.HttpContextAccessor), cancellationToken);

    /// <summary>
    /// Reads and checks the settings: their form, the secrets they name (which need the permission to choose where a
    /// secret goes), and the job or workflow they name, which must be in the project.
    /// </summary>
    /// <returns>The settings, or why they cannot be used.</returns>
    public static async Task<(EventTriggerConfig Config, string Error)> CheckAsync(WorkflowTriggerKind kind, JsonObject json, Guid workflowId, WorkflowTrigger existing, Context context, CancellationToken cancellationToken)
    {
        var config = EventTriggerConfig.Parse(kind, json, out var errors);

        if (errors.Count > 0)
            return (null, string.Join(' ', errors));

        var secrets = config.SecretNames.Distinct().ToList();

        // Settings with a secret decide where it is sent; checked before the secrets are looked up, so the answer does
        // not tell which secrets exist.
        if (secrets.Count > 0 && !context.HttpContextAccessor.CanChooseSecretTarget())
            return (null, WorkflowTriggerSecret.MissingPermissionMessage);

        foreach (var secret in secrets)
        {
            if (!await context.SecretRepository.ExistsAsync(secret, cancellationToken))
                return (null, $"{WorkflowTriggerSecret.NotFoundMessage} ({secret})");
        }

        switch (config)
        {
            case FlowTriggerConfig flow when flow.SourceType == "workflow":
                if (flow.SourceId == workflowId)
                    return (null, "A workflow cannot be started by its own end.");

                if (await context.WorkflowRepository.GetByIdAsync(flow.SourceId, projection: w => new Workflow { Id = w.Id }, cancellationToken: cancellationToken) == null)
                    return (null, "The workflow to watch does not exist in this project.");
                break;

            case FlowTriggerConfig flow:
                if (await context.JobRepository.GetByIdAsync(flow.SourceId, projection: j => new ScheduledJob { Id = j.Id }, cancellationToken: cancellationToken) == null)
                    return (null, "The job to watch does not exist in this project.");
                break;

            case PollingTriggerConfig { Source: "job" } polling:
                var job = await context.JobRepository.GetByIdAsync(polling.JobId.Value, projection: j => new ScheduledJob { Id = j.Id, IsExternal = j.IsExternal }, cancellationToken: cancellationToken);

                if (job == null)
                    return (null, "The job to run does not exist in this project.");

                if (job.IsExternal)
                    return (null, "An external job cannot be run by Milvaion.");
                break;
        }

        return (config, null);
    }

    /// <summary>
    /// Puts settings on a trigger. It looks again right away, and an instance that runs it picks the new settings up.
    /// </summary>
    public static void Apply(WorkflowTrigger trigger, EventTriggerConfig config)
    {
        var json = config.ToJson();

        // Compared as JSON: Postgres hands jsonb back with its own spacing and key order.
        if (!SameJson(json, trigger.Config))
        {
            trigger.Config = json;
            trigger.NextCheckAt = null;

            // What a polling trigger waited for belongs to the old settings.
            if (trigger.Kind == WorkflowTriggerKind.Polling)
                trigger.RuntimeState = null;

            // A connector trigger notes again what is there, so the items of the old settings do not start runs.
            if (config is PollingTriggerConfig { Source: "connector" })
                trigger.Watermark = null;
        }

        trigger.SourceId = config is FlowTriggerConfig flow ? flow.SourceId : null;
    }

    private static bool SameJson(string left, string right)
    {
        if (left == right)
            return true;

        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        try
        {
            return System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(left), System.Text.Json.Nodes.JsonNode.Parse(right));
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}

/// <summary>
/// The secret requests are signed with.
/// </summary>
internal static class WorkflowTriggerSecret
{
    public const string NotFoundMessage = "The project has no secret with that name.";

    /// <summary>
    /// A webhook for a service checks the service's signature with its signing secret.
    /// </summary>
    public const string PresetNeedsSecretMessage = "A webhook for a service needs its signing secret: the app secret for Meta, the endpoint's signing secret (whsec_…) for Stripe, the webhook secret for GitHub.";

    /// <summary>
    /// A trigger's secret decides who can start the workflow, as a connection's decides where a secret goes.
    /// </summary>
    public const string MissingPermissionMessage = $"The '{AiConnectionSecretAccess.RequiredPermission}' permission is required to choose, change or remove the secret of a trigger.";

    /// <summary>
    /// Secret names are stored in lower case.
    /// </summary>
    public static string Normalize(string name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim().ToLowerInvariant();

    /// <summary>
    /// Whether the current project has the secret. True when there is no name.
    /// </summary>
    public static async Task<bool> ExistsAsync(this IMilvaionRepositoryBase<ProjectSecret> repository, string name, CancellationToken cancellationToken)
        => name == null || (SecretRules.NamePattern().IsMatch(name) && await repository.GetFirstOrDefaultAsync(s => s.Name == name, projection: s => new ProjectSecret { Id = s.Id }, cancellationToken: cancellationToken) != null);
}

/// <summary>
/// Rules of endpoint triggers.
/// </summary>
public static class WorkflowEndpointRules
{
    /// <summary>
    /// Why the endpoint cannot be saved because another one of the project answers the same requests; null when none does.
    /// </summary>
    public static async Task<string> FindClashAsync(IMilvaionRepositoryBase<WorkflowTrigger> repository, WorkflowEndpoint endpoint, Guid? exceptId, CancellationToken cancellationToken)
    {
        var others = await repository.GetAllAsync(t => t.Kind == WorkflowTriggerKind.Endpoint && t.Id != exceptId, projection: t => new WorkflowTrigger { Id = t.Id, Name = t.Name, Config = t.Config }, cancellationToken: cancellationToken);

        var clash = others.FirstOrDefault(t => WorkflowEndpoint.Read(t.Config)?.Shape == endpoint.Shape);

        return clash == null ? null : $"The endpoint '{clash.Name}' already answers {endpoint.Method} /{endpoint.Path}.";
    }
}
