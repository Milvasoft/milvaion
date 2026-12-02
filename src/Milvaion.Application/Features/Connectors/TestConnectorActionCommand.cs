using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Connectors;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Features.ScheduledJobs.TriggerScheduledJob;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Connectors;

/// <summary>
/// Runs an action of a saved connection once, through the HTTP worker, as an occurrence of the project's connector test
/// job. It sends the request, so it runs only when a user asks for it. Needs <c>ScheduledJobManagement.Trigger</c> too.
/// </summary>
public record TestConnectorActionCommand : ICommand<Guid>
{
    /// <summary>Id of the connection.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>Name of the action.</summary>
    public string Action { get; set; }

    /// <summary>Input of the action.</summary>
    public JsonObject Input { get; set; }
}

/// <summary>
/// Test validations.
/// </summary>
public sealed class TestConnectorActionCommandValidator : AbstractValidator<TestConnectorActionCommand>
{
    ///<inheritdoc cref="TestConnectorActionCommandValidator"/>
    public TestConnectorActionCommandValidator()
    {
        RuleFor(c => c.ConnectionId).NotEmpty().WithMessage("Connection id is required.");
        RuleFor(c => c.Action).NotEmpty().WithMessage("Action is required.");
    }
}

/// <summary>
/// Handles the test. Returns the occurrence, whose status and result tell how it went.
/// </summary>
[Log]
public record TestConnectorActionCommandHandler(IMilvaionRepositoryBase<ConnectorConnection> ConnectionRepository,
                                                IMilvaionRepositoryBase<Connector> ConnectorRepository,
                                                IMilvaionRepositoryBase<ScheduledJob> JobRepository,
                                                IWorkerStore WorkerStore,
                                                IProjectContext ProjectContext,
                                                IHttpContextAccessor HttpContextAccessor,
                                                IMediator Mediator) : IInterceptable, ICommandHandler<TestConnectorActionCommand, Guid>
{
    /// <summary>Tag of the job that runs the tests of a project.</summary>
    public const string TestJobTag = "connector-test";

    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(TestConnectorActionCommand request, CancellationToken cancellationToken)
    {
        if (!HttpContextAccessor.CallerHolds(PermissionCatalog.ScheduledJobManagement.Trigger))
            return Response<Guid>.Error(default, $"The '{PermissionCatalog.ScheduledJobManagement.Trigger}' permission is required to test an action, since the test runs as a job.");

        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<Guid>.Error(default, "Connection not found.");

        var (connector, isBuiltIn) = await ConnectorRepository.FindNewestAsync(connection.ConnectorKey, cancellationToken);
        var action = connector?.Actions.Find(a => a.Name == request.Action);

        if (action is null)
            return Response<Guid>.Error(default, "The connector has no such action.");

        // The dispatcher checks it again; checked here as well so that a mistake is answered at once.
        try
        {
            // As at dispatch: only the connection decides where the secrets of an imported connector go.
            if (!isBuiltIn)
                connector.BaseUrl = null;

            ConnectorRequestBuilder.Build(connector, action, connection.ToSettings(), request.Input);
        }
        catch (ConnectorException ex)
        {
            return Response<Guid>.Error(default, ex.Message);
        }

        var job = await FindOrCreateTestJobAsync(cancellationToken);

        if (job is null)
            return Response<Guid>.Error(default, $"No active HTTP worker runs '{ConnectorJobData.JobName}'. Start one to test connector actions.");

        return await Mediator.Send(new TriggerScheduledJobCommand
        {
            JobId = job.Id,
            Force = true,
            Reason = $"Connector test: {connection.Name} / {action.Name}",
            JobData = ConnectorJobData.Create(connection.Name, action.Name, connector.Version, request.Input)
        }, cancellationToken);
    }

    private async Task<ScheduledJob> FindOrCreateTestJobAsync(CancellationToken cancellationToken)
    {
        var existing = await JobRepository.GetFirstOrDefaultAsync(j => j.Tags == TestJobTag && j.JobNameInWorker == ConnectorJobData.JobName && j.IsActive, cancellationToken: cancellationToken);

        if (existing is not null)
            return existing;

        var workers = await WorkerStore.GetAllWorkersAsync(cancellationToken);
        var worker = workers.FirstOrDefault(w => w.Status == WorkerStatus.Active && w.JobNames.Contains(ConnectorJobData.JobName) && w.Metadata?.IsExternal != true);

        if (worker is null)
            return null;

        var now = DateTime.UtcNow;

        // A one-time job that has already run: it never runs on its own, only when a test triggers it.
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectContext.ProjectId,
            DisplayName = "Connector tests",
            Description = "Runs the tests of connector actions started on the Connectors page.",
            Tags = TestJobTag,
            JobNameInWorker = ConnectorJobData.JobName,
            JobData = "{}",
            WorkerId = worker.WorkerId,
            RoutingPattern = worker.RoutingPatterns.GetValueOrDefault(ConnectorJobData.JobName),
            ExecuteAt = now,
            CompletedAt = now,
            ConcurrentExecutionPolicy = ConcurrentExecutionPolicy.Queue,
            IsActive = true
        };

        await JobRepository.AddAsync(job, cancellationToken);

        return job;
    }
}
