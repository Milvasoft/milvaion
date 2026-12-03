using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Api.Services.Webhooks;

/// <summary>
/// Answers webhook requests. Tokens, bodies and signatures are never logged.
/// </summary>
public sealed class WebhookService(MilvaionDbContext dbContext,
                                   IProjectContext projectContext,
                                   IMediator mediator,
                                   ISecretResolver secretResolver,
                                   WebhookLimiter limiter,
                                   IOptions<WebhookOptions> options,
                                   TimeProvider timeProvider,
                                   ILogger<WebhookService> logger)
{
    /// <summary>
    /// Path of the webhooks, followed by the token.
    /// </summary>
    public const string Path = "/hooks";

    private const string _signatureHeader = "X-Milvaion-Signature";
    private const string _timestampHeader = "X-Milvaion-Timestamp";
    private const int _tokenLength = 43;
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Triggers the workflow of the token.
    /// </summary>
    public async Task<IResult> HandleAsync(string token, HttpRequest request, CancellationToken cancellationToken)
    {
        // The request names no project: the token decides it.
        var trigger = await FindAsync(token, cancellationToken);

        if (trigger == null)
            return Error(StatusCodes.Status404NotFound, "Not found.");

        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (!limiter.TryAcquire(trigger))
            return Error(StatusCodes.Status429TooManyRequests, "Too many requests.");

        var body = await ReadBodyAsync(request, cancellationToken);

        if (body == null)
            return Error(StatusCodes.Status413PayloadTooLarge, $"The body is larger than {options.Value.MaxBodyBytes} bytes.");

        string signatureHash = null;

        if (trigger.SecretName != null)
        {
            var secret = await GetSecretAsync(trigger, cancellationToken);

            if (secret == null)
                return Error(StatusCodes.Status503ServiceUnavailable, "The signature cannot be checked.");

            var signature = request.Headers[_signatureHeader].ToString();

            if (!WorkflowTriggerToken.IsValidSignature(secret, request.Headers[_timestampHeader].ToString(), signature, body, timeProvider.GetUtcNow()))
                return Error(StatusCodes.Status401Unauthorized, "The signature is not valid.");

            // Hex digits may come in either case; the same signature must give the same receipt.
            signatureHash = WorkflowTriggerToken.Hash(signature.ToLowerInvariant());
        }

        if (body.Length > 0 && !request.HasJsonContentType())
            return Error(StatusCodes.Status415UnsupportedMediaType, "The body must be JSON.");

        JsonNode input;

        try
        {
            input = body.Length == 0 ? new JsonObject() : JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return Error(StatusCodes.Status400BadRequest, "The body is not valid JSON.");
        }

        if (signatureHash != null && !await AddReceiptAsync(trigger.Id, signatureHash, cancellationToken))
            return Error(StatusCodes.Status409Conflict, "The request was already received.");

        var accepted = false;

        try
        {
            var response = await mediator.Send(new TriggerWorkflowCommand
            {
                WorkflowId = trigger.WorkflowId,
                Reason = $"Webhook '{trigger.Name}'",
                Input = input,
                ShouldLogActivity = false
            }, cancellationToken);

            if (!response.IsSuccess)
                return Error(StatusCodes.Status422UnprocessableEntity, response.Messages?.FirstOrDefault()?.Message ?? "The workflow could not be triggered.");

            accepted = true;

            await dbContext.WorkflowTriggers.Where(t => t.Id == trigger.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastTriggeredAt, timeProvider.GetUtcNow().UtcDateTime), CancellationToken.None);

            return trigger.ResponseTimeoutSeconds.HasValue
                ? await WaitAsync(response.Data.Id, trigger, cancellationToken)
                : Accepted(response.Data.Id, WorkflowStatus.Pending);
        }
        finally
        {
            // Nothing was started, so the sender may try again with the same request.
            if (!accepted && signatureHash != null)
                await dbContext.WorkflowTriggerReceipts.Where(r => r.TriggerId == trigger.Id && r.SignatureHash == signatureHash).ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    private async Task<WorkflowTrigger> FindAsync(string token, CancellationToken cancellationToken)
    {
        if (token?.Length != _tokenLength)
            return null;

        using var scope = projectContext.EnterSystemScope();

        var hash = WorkflowTriggerToken.Hash(token);
        var trigger = await dbContext.WorkflowTriggers.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash && t.IsEnabled, cancellationToken);

        return trigger != null && await dbContext.Projects.AnyAsync(p => p.Id == trigger.ProjectId && p.ArchivedAt == null, cancellationToken) ? trigger : null;
    }

    /// <returns>null when the body is too large.</returns>
    private async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var max = options.Value.MaxBodyBytes;

        if (request.ContentLength > max)
            return null;

        using var buffer = new MemoryStream();

        var chunk = new byte[8192];
        int read;

        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > max)
                return null;

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private async Task<string> GetSecretAsync(WorkflowTrigger trigger, CancellationToken cancellationToken)
    {
        var reference = $"{{{{secret:db:{trigger.SecretName}}}}}";

        try
        {
            var value = await secretResolver.ResolveAsync(reference, trigger.ProjectId, cancellationToken);

            // With secrets turned off the reference comes back as it is, and anyone knows that text.
            if (value != reference)
                return JsonSerializer.Deserialize<string>($"\"{value}\"");

            logger.LogWarning("Webhook trigger {TriggerId} cannot check signatures: secrets are disabled.", trigger.Id);
        }
        catch (SecretResolutionException)
        {
            logger.LogWarning("Webhook trigger {TriggerId} cannot check signatures: its secret cannot be read.", trigger.Id);
        }

        return null;
    }

    private async Task<bool> AddReceiptAsync(Guid triggerId, string signatureHash, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        // A timestamp may be in the future as far as in the past, so a signature can be valid for twice the tolerance.
        var expired = now - (2 * WorkflowTriggerToken.TimestampTolerance) - TimeSpan.FromMinutes(1);

        await dbContext.WorkflowTriggerReceipts.Where(r => r.TriggerId == triggerId && r.ReceivedAt < expired).ExecuteDeleteAsync(cancellationToken);

        return await dbContext.Database.ExecuteSqlAsync($"""INSERT INTO "WorkflowTriggerReceipts" ("TriggerId", "SignatureHash", "ReceivedAt") VALUES ({triggerId}, {signatureHash}, {now}) ON CONFLICT DO NOTHING""", cancellationToken) == 1;
    }

    private async Task<IResult> WaitAsync(Guid runId, WorkflowTrigger trigger, CancellationToken cancellationToken)
    {
        if (!await limiter.Waiting.WaitAsync(TimeSpan.Zero, cancellationToken))
            return Accepted(runId, WorkflowStatus.Pending);

        try
        {
            var until = timeProvider.GetUtcNow().AddSeconds(trigger.ResponseTimeoutSeconds.Value);

            while (true)
            {
                var status = await dbContext.WorkflowRuns.AsNoTracking().Where(r => r.Id == runId).Select(r => r.Status).FirstAsync(cancellationToken);

                if (status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
                    return Results.Json(new { runId, status = status.ToString(), results = await GetResultsAsync(runId, cancellationToken) });

                if (timeProvider.GetUtcNow() >= until)
                    return Accepted(runId, status);

                await Task.Delay(_pollInterval, timeProvider, cancellationToken);
            }
        }
        finally
        {
            limiter.Waiting.Release();
        }
    }

    /// <summary>
    /// Results of the completed Task steps no other step follows, by step key.
    /// </summary>
    private async Task<JsonObject> GetResultsAsync(Guid runId, CancellationToken cancellationToken)
    {
        var run = await dbContext.WorkflowRuns.AsNoTracking().Include(r => r.Workflow).Include(r => r.StepOccurrences).FirstAsync(r => r.Id == runId, cancellationToken);
        var definition = WorkflowVersioning.GetRunDefinition(run.Workflow, run.WorkflowVersion);
        var sources = definition.Edges.Select(e => e.SourceStepId).ToHashSet();
        var results = new JsonObject();

        foreach (var step in definition.Steps.Where(s => !sources.Contains(s.Id)))
        {
            var occurrence = run.StepOccurrences.Find(o => o.WorkflowStepId == step.Id && o.StepStatus == WorkflowStepStatus.Completed);

            if (occurrence != null)
                results[step.Key] = ToNode(occurrence.Result);
        }

        return results;
    }

    private static JsonNode ToNode(string result)
    {
        try
        {
            return result == null ? null : JsonNode.Parse(result);
        }
        catch (JsonException)
        {
            return JsonValue.Create(result);
        }
    }

    private static IResult Accepted(Guid runId, WorkflowStatus status) => Results.Json(new { runId, status = status.ToString() }, statusCode: StatusCodes.Status202Accepted);

    private static IResult Error(int statusCode, string message) => Results.Json(new { error = message }, statusCode: statusCode);
}
