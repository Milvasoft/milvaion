using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Milvaion.Api.Utils;
using Milvaion.Application.Utils.Attributes;
using Milvaion.Infrastructure.Services.Postgres;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Models;
using System.Globalization;
using System.Text.Json;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Gateway for workers that connect over HTTP with an API key. Available when the transport is PostgreSQL.
/// </summary>
[ApiController]
[Route($"{GlobalConstant.RouteBase}/worker-gateway")]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth(PermissionCatalog.WorkerGateway.Connect, AuthenticationSchemes = ApiKeyAuthenticationDefaults.AuthenticationScheme)]
public class WorkerGatewayController(IServiceProvider serviceProvider) : ControllerBase, IAsyncActionFilter
{
    private const int _maxLogs = 1000;
    private const int _maxIds = 1000;
    private const int _maxStatuses = 1000;
    private const int _maxExternalEvents = 500;

    // The PostgreSQL transport's gateway, or the one bridged to RabbitMQ (with WorkerGateway:RabbitMQ:AllowHttp).
    private readonly IWorkerGatewayOperations _gateway = serviceProvider.GetService<IWorkerGatewayOperations>() ?? serviceProvider.GetService<WorkerGatewayService>();
    private GatewayCaller _caller;

    /// <summary>
    /// Accepts API keys only, and only while the gateway is available.
    /// </summary>
    [NonAction]
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!int.TryParse(User.FindFirst(ApiKeyAuthenticationDefaults.ApiKeyIdClaimName)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var apiKeyId)
            || !int.TryParse(User.FindFirst(ApiKeyAuthenticationDefaults.ApiKeyProjectIdClaimName)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var projectId))
        {
            context.Result = Error(StatusCodes.Status403Forbidden, "The worker gateway accepts API keys only.");
            return;
        }

        if (_gateway == null)
        {
            context.Result = Error(StatusCodes.Status503ServiceUnavailable, "The worker gateway needs MilvaionConfig:Transport:Type=Postgres or RabbitMQ.");
            return;
        }

        // On RabbitMQ the messages a worker holds stay on the replica that delivered them, which HTTP requests may not reach.
        if (_gateway is Milvaion.Infrastructure.Services.RabbitMQ.Gateway.RabbitMQWorkerGatewayService { AllowsHttp: false })
        {
            context.Result = Error(StatusCodes.Status503ServiceUnavailable, "On RabbitMQ the HTTP worker gateway is off. Use gRPC workers, or set WorkerGateway:RabbitMQ:AllowHttp=true with one API replica or sticky sessions.");
            return;
        }

        _caller = new GatewayCaller(apiKeyId, projectId);

        await next();
    }

    /// <summary>
    /// Checks the key and the gateway.
    /// </summary>
    [HttpGet("ping")]
    public IActionResult Ping() => Json(new GatewayAcceptedResponse());

    /// <summary>
    /// Registers a worker instance and declares its queue.
    /// </summary>
    [HttpPost("register")]
    public async Task<IActionResult> RegisterAsync([FromBody] WorkerDiscoveryRequest request, CancellationToken cancellationToken)
        => await _gateway.RegisterAsync(_caller, request, cancellationToken) switch
        {
            GatewayRegistration.Registered => Json(new GatewayAcceptedResponse { Accepted = 1 }),
            GatewayRegistration.TakenByAnotherProject => Error(StatusCodes.Status409Conflict, "The worker id is used by another project."),
            _ => Error(StatusCodes.Status400BadRequest, "WorkerId must be 1 to 100 letters, digits, '.', '_' or '-', start with a letter or digit and not end with '.dead'. InstanceId is required.")
        };

    /// <summary>
    /// Receives a heartbeat.
    /// </summary>
    [HttpPost("heartbeat")]
    public async Task<IActionResult> HeartbeatAsync([FromBody] WorkerHeartbeatMessage request, CancellationToken cancellationToken)
    {
        if (await RefuseAsync(request.WorkerId, cancellationToken) is { } refusal)
            return refusal;

        await _gateway.HeartbeatAsync(request, cancellationToken);

        return Json(new GatewayAcceptedResponse { Accepted = 1 });
    }

    /// <summary>
    /// Hands out jobs of the worker's queue, waiting up to 30 seconds for one.
    /// </summary>
    [HttpPost("lease")]
    public async Task<IActionResult> LeaseAsync([FromBody] GatewayLeaseRequest request, CancellationToken cancellationToken)
        => await RefuseAsync(request.WorkerId, cancellationToken) ?? Json(await _gateway.LeaseAsync(_caller, request, cancellationToken));

    /// <summary>
    /// Renews leases of running jobs.
    /// </summary>
    [HttpPost("renew")]
    public async Task<IActionResult> RenewAsync([FromBody] GatewayRenewRequest request, CancellationToken cancellationToken)
    {
        if (request.Leases is null || request.Leases.Count > _maxIds)
            return Error(StatusCodes.Status400BadRequest, $"Between 0 and {_maxIds} leases are allowed.");

        return await RefuseAsync(request.WorkerId, cancellationToken)
               ?? Json(await _gateway.RenewAsync(_caller, request, cancellationToken));
    }

    /// <summary>
    /// Settles a leased job: ack, requeue, retry or dead letter.
    /// </summary>
    [HttpPost("settle")]
    public async Task<IActionResult> SettleAsync([FromBody] GatewaySettleRequest request, CancellationToken cancellationToken)
    {
        if (await RefuseAsync(request.WorkerId, cancellationToken) is { } refusal)
            return refusal;

        return await _gateway.SettleAsync(_caller, request, cancellationToken)
            ? Json(new GatewayAcceptedResponse { Accepted = 1 })
            : Error(StatusCodes.Status409Conflict, "The lease is not held. The job has been or will be delivered again.");
    }

    /// <summary>
    /// Receives a status update.
    /// </summary>
    [HttpPost("status")]
    public async Task<IActionResult> StatusAsync([FromBody] JobStatusUpdateMessage request, CancellationToken cancellationToken)
        => await RefuseAsync(request.WorkerId, cancellationToken)
           ?? Json(new GatewayAcceptedResponse
           {
               Accepted = _gateway is WorkerGatewayService postgres
                   ? await postgres.StatusAsync(_caller, request, cancellationToken)
                   : await _gateway.StatusesAsync(_caller, request.WorkerId, [request], cancellationToken)
           });

    /// <summary>
    /// Receives several status updates of one worker.
    /// </summary>
    [HttpPost("status/batch")]
    public async Task<IActionResult> StatusBatchAsync([FromBody] List<JobStatusUpdateMessage> request, CancellationToken cancellationToken)
    {
        if (request is null || request.Count is 0 or > _maxStatuses || request.Any(m => m is null))
            return Error(StatusCodes.Status400BadRequest, $"Between 1 and {_maxStatuses} status updates are allowed.");

        var workerIds = request.Select(m => m.WorkerId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (workerIds.Count != 1)
            return Error(StatusCodes.Status400BadRequest, "The status updates of one request must be of one worker.");

        return await RefuseAsync(workerIds[0], cancellationToken)
               ?? Json(new GatewayAcceptedResponse { Accepted = await _gateway.StatusesAsync(_caller, workerIds[0], request, cancellationToken) });
    }

    /// <summary>
    /// Receives occurrence logs.
    /// </summary>
    [HttpPost("logs")]
    public async Task<IActionResult> LogsAsync([FromQuery] string workerId, [FromBody] WorkerLogBatchMessage request, CancellationToken cancellationToken)
    {
        if (request.Logs is null || request.Logs.Count > _maxLogs)
            return Error(StatusCodes.Status400BadRequest, $"Between 0 and {_maxLogs} log entries are allowed.");

        return await RefuseAsync(workerId, cancellationToken)
               ?? Json(new GatewayAcceptedResponse { Accepted = await _gateway.LogsAsync(_caller, workerId, request.Logs, cancellationToken) });
    }

    /// <summary>
    /// Returns cancelled occurrences of the worker, waiting up to 30 seconds for one.
    /// </summary>
    [HttpPost("cancellations")]
    public async Task<IActionResult> CancellationsAsync([FromBody] GatewayCancellationRequest request, CancellationToken cancellationToken)
    {
        if (request.OccurrenceIds?.Count > _maxIds)
            return Error(StatusCodes.Status400BadRequest, $"At most {_maxIds} occurrences are allowed.");

        return await RefuseAsync(request.WorkerId, cancellationToken) ?? Json(await _gateway.CancellationsAsync(_caller, request, cancellationToken));
    }

    /// <summary>
    /// Receives job registrations of an external scheduler (Quartz, Hangfire). External schedulers do not register as
    /// workers, so the key alone admits them. On PostgreSQL new jobs go into the key's project, and jobs whose id belongs to
    /// another project are refused.
    /// </summary>
    [HttpPost("external/registrations")]
    public async Task<IActionResult> ExternalRegistrationsAsync([FromBody] List<ExternalJobRegistrationMessage> request, CancellationToken cancellationToken)
    {
        if (ExternalRefusal(request, m => m.ExternalJobId) is { } refusal)
            return refusal;

        return Json(new GatewayAcceptedResponse { Accepted = await _gateway.ExternalRegistrationsAsync(_caller, request, cancellationToken) });
    }

    /// <summary>
    /// Receives occurrence events of an external scheduler.
    /// </summary>
    [HttpPost("external/occurrences")]
    public async Task<IActionResult> ExternalOccurrencesAsync([FromBody] List<ExternalJobOccurrenceMessage> request, CancellationToken cancellationToken)
    {
        if (ExternalRefusal(request, m => m.ExternalJobId) is { } refusal)
            return refusal;

        return Json(new GatewayAcceptedResponse { Accepted = await _gateway.ExternalOccurrencesAsync(_caller, request, cancellationToken) });
    }

    private ContentResult ExternalRefusal<T>(List<T> request, Func<T, string> externalJobId)
    {
        if (request is null || request.Count is 0 or > _maxExternalEvents || request.Any(m => m is null))
            return Error(StatusCodes.Status400BadRequest, $"Between 1 and {_maxExternalEvents} events are allowed.");

        if (request.Any(m => externalJobId(m) is not { Length: > 0 and <= 500 }))
            return Error(StatusCodes.Status400BadRequest, "ExternalJobId is required and at most 500 characters.");

        return null;
    }

    private async Task<IActionResult> RefuseAsync(string workerId, CancellationToken cancellationToken)
        => await _gateway.IsRegisteredAsync(_caller, workerId, cancellationToken)
            ? null
            : Error(StatusCodes.Status403Forbidden, "This API key has not registered this worker.");

    // Its own JSON settings: the workers of every language read this, so it must not follow the dashboard's.
    private static ContentResult Json<T>(T value) => new() { Content = JsonSerializer.Serialize(value, GatewayJson.Options), ContentType = "application/json" };

    private static ContentResult Error(int statusCode, string message)
        => new() { StatusCode = statusCode, Content = JsonSerializer.Serialize(new { message }, GatewayJson.Options), ContentType = "application/json" };
}
