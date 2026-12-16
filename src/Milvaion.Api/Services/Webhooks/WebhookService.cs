using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Application.Dtos.FileDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Security.Cryptography;
using System.Text;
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
                                   ILogger<WebhookService> logger,
                                   Milvaion.Application.Interfaces.Workflows.IWorkflowPayloadStore payloadStore)
{
    /// <summary>
    /// Path of the webhooks, followed by the token.
    /// </summary>
    public const string Path = "/hooks";

    private const string _signatureHeader = "X-Milvaion-Signature";
    private const string _timestampHeader = "X-Milvaion-Timestamp";
    private const int _tokenLength = 43;
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan _fastPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Triggers the workflow of the token.
    /// </summary>
    public async Task<IResult> HandleAsync(string token, HttpRequest request, CancellationToken cancellationToken)
    {
        // The request names no project: the token decides it.
        var trigger = await FindAsync(token, WorkflowTriggerKind.Webhook, cancellationToken);

        if (trigger == null)
            return Error(StatusCodes.Status404NotFound, "Not found.");

        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (!limiter.TryAcquire(trigger))
            return Error(StatusCodes.Status429TooManyRequests, "Too many requests.");

        var body = await ReadBodyAsync(request, cancellationToken);

        if (body == null)
            return Error(StatusCodes.Status413PayloadTooLarge, $"The body is larger than {options.Value.MaxBodyBytes} bytes.");

        if (WebhookPresetConfig.Read(trigger.Config) is { } preset)
            return await HandlePresetAsync(trigger, preset, request, body, cancellationToken);

        string signatureHash = null;

        if (trigger.SecretName != null)
        {
            var secret = await GetSecretAsync(trigger, trigger.SecretName, cancellationToken);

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
                TriggerId = trigger.Id,
                ShouldLogActivity = false
            }, cancellationToken);

            if (!response.IsSuccess)
                return Error(StatusCodes.Status422UnprocessableEntity, response.Messages?.FirstOrDefault()?.Message ?? "The workflow could not be triggered.");

            accepted = true;

            await dbContext.WorkflowTriggers.Where(t => t.Id == trigger.Id)
                           .ExecuteUpdateAsync(s => s.SetProperty(t => t.FireCount, t => t.FireCount + 1)
                                                     .SetProperty(t => t.LastTriggeredAt, timeProvider.GetUtcNow().UtcDateTime), CancellationToken.None);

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

    /// <summary>
    /// Answers the check Meta makes when the webhook's address is saved in an app: a GET with <c>hub.mode=subscribe</c>,
    /// <c>hub.verify_token</c> and <c>hub.challenge</c>. The challenge is sent back when the token is the one in the secret.
    /// </summary>
    public async Task<IResult> VerifyAsync(string token, HttpRequest request, CancellationToken cancellationToken)
    {
        var trigger = await FindAsync(token, WorkflowTriggerKind.Webhook, cancellationToken);

        if (trigger == null || WebhookPresetConfig.Read(trigger.Config) is not { Preset: WebhookPresets.Meta, VerifyTokenSecret: { } secretName })
            return Error(StatusCodes.Status404NotFound, "Not found.");

        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (!limiter.TryAcquire(trigger))
            return Error(StatusCodes.Status429TooManyRequests, "Too many requests.");

        var challenge = request.Query["hub.challenge"].ToString();

        if (request.Query["hub.mode"].ToString() != "subscribe" || string.IsNullOrEmpty(challenge) || challenge.Length > 200)
            return Error(StatusCodes.Status400BadRequest, "This address answers Meta's subscription check only.");

        var expected = await GetSecretAsync(trigger, secretName, cancellationToken);

        if (expected == null)
            return Error(StatusCodes.Status503ServiceUnavailable, "The verify token cannot be read.");

        var sent = request.Query["hub.verify_token"].ToString();

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent), Encoding.UTF8.GetBytes(expected)))
            return Error(StatusCodes.Status403Forbidden, "The verify token is not right.");

        return Results.Text(challenge, "text/plain");
    }

    /// <summary>
    /// A request of a service: its own signature, then one run per event it carries that the webhook wants. Answers 200
    /// once the events are handled, which services expect quickly; it does not wait for the runs.
    /// </summary>
    private async Task<IResult> HandlePresetAsync(WorkflowTrigger trigger, WebhookPresetConfig preset, HttpRequest request, byte[] body, CancellationToken cancellationToken)
    {
        var secret = trigger.SecretName == null ? null : await GetSecretAsync(trigger, trigger.SecretName, cancellationToken);

        if (secret == null)
            return Error(StatusCodes.Status503ServiceUnavailable, "The signature cannot be checked.");

        var valid = preset.Preset == WebhookPresets.Stripe
            ? WebhookPresets.IsValidStripeSignature(secret, request.Headers["Stripe-Signature"].ToString(), body, timeProvider.GetUtcNow())
            : WebhookPresets.IsValidHubSignature(secret, request.Headers[WebhookPresets.HubSignatureHeader(preset.Preset)].ToString(), body);

        if (!valid)
            return Error(StatusCodes.Status401Unauthorized, "The signature is not valid.");

        // GitHub checks a new webhook with a ping.
        if (preset.Preset == WebhookPresets.GitHub && request.Headers["X-GitHub-Event"].ToString() == "ping")
            return Results.Json(new { ok = true });

        List<WebhookPresets.WebhookEvent> events;

        try
        {
            events = WebhookPresets.EventsOf(preset.Preset, body.Length == 0 ? null : JsonNode.Parse(body), name => request.Headers[name].ToString());
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return Error(StatusCodes.Status400BadRequest, ex.Message);
        }

        var runs = new List<Guid>();
        var ignored = 0;
        var duplicates = 0;

        foreach (var item in events)
        {
            if (!preset.Wants(item.Name))
            {
                ignored++;
                continue;
            }

            // Services send an event again when they did not get an answer in time; it starts one run.
            if (!await AddEventAsync(trigger.Id, item.Key, cancellationToken))
            {
                duplicates++;
                continue;
            }

            var started = false;

            try
            {
                var response = await mediator.Send(new TriggerWorkflowCommand
                {
                    WorkflowId = trigger.WorkflowId,
                    Reason = $"Webhook '{trigger.Name}' ({preset.Preset}{(item.Name == null ? string.Empty : $": {item.Name}")})",
                    Input = item.Input,
                    TriggerId = trigger.Id,
                    ShouldLogActivity = false
                }, cancellationToken);

                if (!response.IsSuccess)
                    return Error(StatusCodes.Status422UnprocessableEntity, response.Messages?.FirstOrDefault()?.Message ?? "The workflow could not be triggered.");

                started = true;
                runs.Add(response.Data.Id);
            }
            finally
            {
                // Nothing was started, so the service may send it again.
                if (!started)
                    await dbContext.WorkflowTriggerFirings.Where(f => f.TriggerId == trigger.Id && f.Key == item.Key).ExecuteDeleteAsync(CancellationToken.None);
            }
        }

        if (runs.Count > 0)
            await dbContext.WorkflowTriggers.Where(t => t.Id == trigger.Id)
                           .ExecuteUpdateAsync(s => s.SetProperty(t => t.FireCount, t => t.FireCount + runs.Count)
                                                     .SetProperty(t => t.LastTriggeredAt, timeProvider.GetUtcNow().UtcDateTime), CancellationToken.None);

        return Results.Json(new { runs, ignored, duplicates });
    }

    private async Task<bool> AddEventAsync(Guid triggerId, string key, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        return await dbContext.Database.ExecuteSqlAsync($"""INSERT INTO "WorkflowTriggerFirings" ("TriggerId", "Key", "FiredAt", "SeenAt") VALUES ({triggerId}, {key}, {now}, {now}) ON CONFLICT DO NOTHING""", cancellationToken) == 1;
    }

    private async Task<WorkflowTrigger> FindAsync(string token, WorkflowTriggerKind kind, CancellationToken cancellationToken)
    {
        if (token?.Length != _tokenLength)
            return null;

        using var scope = projectContext.EnterSystemScope();

        var hash = WorkflowTriggerToken.Hash(token);
        var trigger = await dbContext.WorkflowTriggers.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash && t.IsEnabled && t.Kind == kind, cancellationToken);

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

    private async Task<string> GetSecretAsync(WorkflowTrigger trigger, string secretName, CancellationToken cancellationToken)
    {
        var reference = $"{{{{secret:db:{secretName}}}}}";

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
    /// Results of the completed steps no other step follows, by step key: Task steps, and steps the engine runs itself,
    /// such as agents.
    /// </summary>
    internal async Task<JsonObject> GetResultsAsync(Guid runId, CancellationToken cancellationToken)
    {
        var run = await dbContext.WorkflowRuns.AsNoTracking().Include(r => r.Workflow).Include(r => r.StepOccurrences).FirstAsync(r => r.Id == runId, cancellationToken);
        var definition = WorkflowVersioning.GetRunDefinition(run.Workflow, run);
        var sources = definition.Edges.Select(e => e.SourceStepId).ToHashSet();
        var results = new JsonObject();

        foreach (var step in definition.Steps.Where(s => !sources.Contains(s.Id)))
        {
            var occurrence = run.StepOccurrences.Find(o => o.WorkflowStepId == step.Id && o.StepStatus == WorkflowStepStatus.Completed);

            if (occurrence != null)
                results[step.Key] = ToNode(occurrence.Result);
        }

        var leaves = definition.Steps.Where(s => !sources.Contains(s.Id) && !results.ContainsKey(s.Key)).Select(s => s.Id).ToList();

        if (leaves.Count > 0)
        {
            var stepRuns = await dbContext.WorkflowStepRuns.AsNoTracking()
                                          .Where(s => s.RunId == runId && s.Iteration == 0 && s.OccurrenceId == null && s.Status == WorkflowStepStatus.Completed && leaves.Contains(s.StepId))
                                          .Select(s => new { s.StepId, s.Output, s.PayloadRef })
                                          .ToListAsync(cancellationToken);

            var stored = stepRuns.Exists(s => s.PayloadRef != null)
                ? await payloadStore.LoadAsync(stepRuns.Where(s => s.PayloadRef != null).Select(s => s.PayloadRef), cancellationToken)
                : [];

            foreach (var stepRun in stepRuns)
            {
                var key = definition.Steps.Find(s => s.Id == stepRun.StepId)?.Key;

                if (key != null)
                    results[key] = ToNode(stepRun.PayloadRef != null ? stored.GetValueOrDefault(stepRun.PayloadRef) : stepRun.Output);
            }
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

    #region Endpoints

    /// <summary>
    /// Answers a request to an endpoint of a project: the request is the input of a run of the endpoint's workflow, and
    /// the result of the run is the response.
    /// </summary>
    public async Task<IResult> HandleEndpointAsync(string projectSlug, string path, HttpRequest request, CancellationToken cancellationToken)
    {
        var segments = (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length == 0 || string.IsNullOrWhiteSpace(projectSlug))
            return Error(StatusCodes.Status404NotFound, "Not found.");

        WorkflowTrigger trigger = null;
        WorkflowEndpoint endpoint = null;
        Dictionary<string, string> parameters = null;

        using (projectContext.EnterSystemScope())
        {
            var projectId = await dbContext.Projects.AsNoTracking().Where(p => p.Slug == projectSlug && p.ArchivedAt == null).Select(p => (int?)p.Id).FirstOrDefaultAsync(cancellationToken);

            if (projectId == null)
                return Error(StatusCodes.Status404NotFound, "Not found.");

            var candidates = await dbContext.WorkflowTriggers.IgnoreQueryFilters().AsNoTracking()
                                            .Where(t => t.ProjectId == projectId && t.Kind == WorkflowTriggerKind.Endpoint && t.IsEnabled)
                                            .ToListAsync(cancellationToken);

            foreach (var candidate in candidates)
            {
                var settings = WorkflowEndpoint.Read(candidate.Config);

                if (settings != null && settings.TryMatch(request.Method, segments, out parameters))
                {
                    (trigger, endpoint) = (candidate, settings);
                    break;
                }
            }

            if (trigger == null)
            {
                // The path is known but not the method.
                var known = candidates.Select(c => WorkflowEndpoint.Read(c.Config)).Where(c => c != null).Any(c => c.TryMatch(c.Method, segments, out _));

                return known ? Error(StatusCodes.Status405MethodNotAllowed, "Method not allowed.") : Error(StatusCodes.Status404NotFound, "Not found.");
            }
        }

        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (trigger.SecretName != null)
        {
            var secret = await GetSecretAsync(trigger, trigger.SecretName, cancellationToken);

            if (secret == null)
                return Error(StatusCodes.Status503ServiceUnavailable, "The key cannot be checked.");

            var authorization = request.Headers.Authorization.ToString();
            var given = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? authorization[7..].Trim() : request.Headers["X-Api-Key"].ToString();

            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(secret)))
            {
                request.HttpContext.Response.Headers.WWWAuthenticate = "Bearer";
                return Error(StatusCodes.Status401Unauthorized, "The key is missing or not valid.");
            }
        }

        var input = new JsonObject();

        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsDelete(request.Method))
        {
            var body = await ReadBodyAsync(request, cancellationToken);

            if (body == null)
                return Error(StatusCodes.Status413PayloadTooLarge, $"The body is larger than {options.Value.MaxBodyBytes} bytes.");

            if (body.Length > 0)
            {
                if (!request.HasJsonContentType())
                    return Error(StatusCodes.Status415UnsupportedMediaType, "The body must be JSON.");

                try
                {
                    if (JsonNode.Parse(body) is not JsonObject obj)
                        return Error(StatusCodes.Status400BadRequest, "The body must be a JSON object.");

                    input = obj;
                }
                catch (JsonException)
                {
                    return Error(StatusCodes.Status400BadRequest, "The body is not valid JSON.");
                }
            }
        }

        foreach (var (key, values) in request.Query)
            input[key] = values.Count == 1 ? JsonValue.Create(values[0]) : new JsonArray([.. values.Select(v => (JsonNode)JsonValue.Create(v))]);

        foreach (var (key, value) in parameters)
            input[key] = value;

        var (runId, startError) = await StartAsync(trigger, input, $"Endpoint {endpoint.Method} /{endpoint.Path}", cancellationToken);

        if (runId == null)
            return startError;

        request.HttpContext.Response.Headers["X-Milvaion-Run"] = runId.Value.ToString();

        if (!await limiter.Waiting.WaitAsync(TimeSpan.Zero, cancellationToken))
            return Accepted(runId.Value, WorkflowStatus.Pending);

        try
        {
            var until = timeProvider.GetUtcNow().AddSeconds(trigger.ResponseTimeoutSeconds ?? WorkflowEndpoint.DefaultTimeoutSeconds);

            while (true)
            {
                var run = await dbContext.WorkflowRuns.AsNoTracking().Where(r => r.Id == runId).Select(r => new { r.Status, r.Error }).FirstAsync(cancellationToken);

                switch (run.Status)
                {
                    case WorkflowStatus.Completed:
                        return Results.Json(endpoint.ReadResponse(await GetResultsAsync(runId.Value, cancellationToken)));
                    case WorkflowStatus.Pending or WorkflowStatus.Running:
                        break;
                    default:
                        return Error(StatusCodes.Status500InternalServerError, $"The workflow ended {run.Status.ToString().ToLowerInvariant()}.");
                }

                if (timeProvider.GetUtcNow() >= until)
                    return Accepted(runId.Value, run.Status);

                await Task.Delay(_fastPollInterval, timeProvider, cancellationToken);
            }
        }
        finally
        {
            limiter.Waiting.Release();
        }
    }

    /// <summary>
    /// The OpenAPI document of the endpoints of the current project.
    /// </summary>
    public async Task<IResult> GetOpenApiAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (projectContext.Kind != ProjectScopeKind.Resolved)
            return Error(StatusCodes.Status400BadRequest, "Select a project.");

        var triggers = await dbContext.WorkflowTriggers.AsNoTracking().Where(t => t.Kind == WorkflowTriggerKind.Endpoint).ToListAsync(cancellationToken);
        var workflowIds = triggers.Select(t => t.WorkflowId).Distinct().ToList();
        var workflows = await dbContext.Workflows.AsNoTracking().Where(w => workflowIds.Contains(w.Id)).Select(w => new { w.Id, w.Name, w.Definition }).ToDictionaryAsync(w => w.Id, cancellationToken);

        var paths = new JsonObject();
        var anySecured = false;

        foreach (var trigger in triggers.OrderBy(t => WorkflowEndpoint.Read(t.Config)?.Path))
        {
            var endpoint = WorkflowEndpoint.Read(trigger.Config);

            if (endpoint == null)
                continue;

            var workflow = workflows.GetValueOrDefault(trigger.WorkflowId);
            var schema = workflow?.Definition?.InputSchema?.DeepClone() as JsonObject;
            var parameters = new JsonArray();

            foreach (var name in endpoint.Segments.Where(s => s.StartsWith('{')).Select(s => s[1..^1]))
                parameters.Add(new JsonObject { ["name"] = name, ["in"] = "path", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" } });

            var withBody = endpoint.Method is not ("GET" or "DELETE");

            if (!withBody && schema?["properties"] is JsonObject properties)
            {
                var required = (schema["required"] as JsonArray)?.Select(r => r?.ToString()).ToHashSet() ?? [];

                foreach (var (name, property) in properties.Where(p => !endpoint.Segments.Contains($"{{{p.Key}}}")))
                    parameters.Add(new JsonObject { ["name"] = name, ["in"] = "query", ["required"] = required.Contains(name), ["schema"] = property?.DeepClone() ?? new JsonObject() });
            }

            var operation = new JsonObject
            {
                ["operationId"] = $"{endpoint.Method.ToLowerInvariant()}_{string.Join('_', endpoint.Segments.Select(s => s.Trim('{', '}')))}",
                ["summary"] = endpoint.Summary ?? trigger.Name,
                ["description"] = $"Runs the workflow '{workflow?.Name}'.",
                ["parameters"] = parameters,
                ["responses"] = new JsonObject
                {
                    ["200"] = new JsonObject { ["description"] = "The result of the run." },
                    ["202"] = new JsonObject { ["description"] = "The run did not end in time; its id is in the body and in the X-Milvaion-Run header." },
                    ["401"] = new JsonObject { ["description"] = "The key is missing or not valid." },
                    ["422"] = new JsonObject { ["description"] = "The input does not match the workflow's input schema." },
                    ["429"] = new JsonObject { ["description"] = "Too many requests." },
                    ["500"] = new JsonObject { ["description"] = "The run failed." },
                },
            };

            if (withBody)
                operation["requestBody"] = new JsonObject { ["required"] = schema?["required"] is JsonArray { Count: > 0 }, ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = schema ?? new JsonObject { ["type"] = "object" } } } };

            if (trigger.SecretName != null)
            {
                anySecured = true;
                operation["security"] = new JsonArray(new JsonObject { ["bearer"] = new JsonArray() });
            }

            var key = "/" + endpoint.Path;

            if (paths[key] is not JsonObject item)
                paths[key] = item = new JsonObject();

            item[endpoint.Method.ToLowerInvariant()] = operation;
        }

        var document = new JsonObject
        {
            ["openapi"] = "3.0.3",
            ["info"] = new JsonObject { ["title"] = $"{projectContext.ProjectSlug} endpoints", ["version"] = "1" },
            ["servers"] = new JsonArray(new JsonObject { ["url"] = $"{request.Scheme}://{request.Host}{request.PathBase}{WorkflowEndpoint.BasePath}/{projectContext.ProjectSlug}" }),
            ["paths"] = paths,
        };

        if (anySecured)
            document["components"] = new JsonObject { ["securitySchemes"] = new JsonObject { ["bearer"] = new JsonObject { ["type"] = "http", ["scheme"] = "bearer" } } };

        return Results.Json(document);
    }

    #endregion

    #region Public pages

    /// <summary>Path of the public form and chat endpoints. The token comes in <see cref="PageTokenHeader"/>, so it is not logged with the path.</summary>
    public const string PagesPath = "/api/v1/public/pages";

    /// <summary>Header that carries the token of a form or chat.</summary>
    public const string PageTokenHeader = "X-Milvaion-Page";

    private const int _maxMessageLength = 4000;

    /// <summary>
    /// What a form or chat page shows: its texts and, for a form, the input schema of the workflow.
    /// </summary>
    public async Task<IResult> DescribePageAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (trigger, error) = await FindPageAsync(request, null, cancellationToken);

        if (trigger == null)
            return error;

        var page = WorkflowTriggerPage.Read(trigger.Config);

        JsonObject schema = null;

        if (trigger.Kind == WorkflowTriggerKind.Form)
        {
            using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

            var definition = await dbContext.Workflows.AsNoTracking().Where(w => w.Id == trigger.WorkflowId).Select(w => w.Definition).FirstOrDefaultAsync(cancellationToken);

            schema = definition?.InputSchema?.DeepClone() as JsonObject;
        }

        return Results.Json(new
        {
            kind = trigger.Kind == WorkflowTriggerKind.Chat ? "chat" : "form",
            title = page.Title ?? trigger.Name,
            description = page.Description,
            submitLabel = page.SubmitLabel,
            successMessage = page.SuccessMessage,
            welcome = page.Welcome,
            placeholder = page.Placeholder,
            layout = page.Layout,
            waitForResult = page.WaitForResult == true,
            filesEnabled = trigger.Kind == WorkflowTriggerKind.Form && page.Layout?.AllFields().Any(f => f.IsFile) == true && request.HttpContext.RequestServices.GetService<IFileService>()?.Enabled == true,
            schema,
        });
    }

    /// <summary>
    /// Sends a form: its answers are the input of a new run.
    /// </summary>
    public async Task<IResult> SubmitFormAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (trigger, error) = await FindPageAsync(request, WorkflowTriggerKind.Form, cancellationToken);

        if (trigger == null)
            return error;

        var (input, inputError) = await ReadObjectAsync(request, cancellationToken);

        if (input == null)
            return inputError;

        var page = WorkflowTriggerPage.Read(trigger.Config);
        var (fileRefs, answerError) = page.PrepareAnswers(input);

        if (fileRefs == null)
            return Error(StatusCodes.Status400BadRequest, answerError);

        List<Guid> fileIds;

        using (projectContext.EnterProjectScope(trigger.ProjectId))
        {
            // Only files this form uploaded and no run has used yet: a visitor cannot hand a run another file of the project.
            var since = timeProvider.GetUtcNow().UtcDateTime.AddDays(-1);
            var files = fileRefs.Count == 0 ? [] : await dbContext.StoredFiles.AsNoTracking()
                                                                    .Where(f => fileRefs.Contains(f.Ref) && f.Scope == MilvaionFileRef.UploadScope && f.CreatorUserName == null && f.WorkerId == null && f.WorkflowRunId == null && f.OccurrenceId == null && f.CreationDate >= since)
                                                                    .Select(f => f.Id)
                                                                    .ToListAsync(cancellationToken);

            if (files.Count != fileRefs.Distinct().Count())
                return Error(StatusCodes.Status400BadRequest, "A file of the form was not found. Upload it again.");

            fileIds = files;
        }

        var (runId, startError) = await StartAsync(trigger, input, $"Form '{trigger.Name}'", cancellationToken);

        if (runId == null)
            return startError;

        if (fileIds.Count > 0)
        {
            using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

            await dbContext.StoredFiles.Where(f => fileIds.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.WorkflowRunId, runId), CancellationToken.None);
        }

        if (page.WaitForResult == true)
            return await FormResultAsync(trigger, page, runId.Value, trigger.ResponseTimeoutSeconds ?? WorkflowTriggerPage.DefaultFormTimeoutSeconds, cancellationToken);

        return Results.Json(new { ok = true, message = page.SuccessMessage });
    }

    /// <summary>
    /// The result of a form's run that did not end while the form was sent. Waits a little for it.
    /// </summary>
    public async Task<IResult> FormResultAsync(Guid runId, HttpRequest request, CancellationToken cancellationToken)
    {
        var (trigger, error) = await FindPageAsync(request, WorkflowTriggerKind.Form, cancellationToken);

        if (trigger == null)
            return error;

        var page = WorkflowTriggerPage.Read(trigger.Config);

        if (page.WaitForResult != true)
            return Error(StatusCodes.Status404NotFound, "Not found.");

        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (!await dbContext.WorkflowRuns.AsNoTracking().AnyAsync(r => r.Id == runId && r.TriggerId == trigger.Id, cancellationToken))
            return Error(StatusCodes.Status404NotFound, "Not found.");

        return await FormResultAsync(trigger, page, runId, 20, cancellationToken);
    }

    /// <summary>
    /// Uploads a file for a file field of a form (multipart, field <c>file</c>, and <c>field</c> with the field's name).
    /// Answers its ref, which the form sends as the field's value.
    /// </summary>
    public async Task<IResult> UploadFormFileAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (trigger, error) = await FindPageAsync(request, WorkflowTriggerKind.Form, cancellationToken);

        if (trigger == null)
            return error;

        var files = request.HttpContext.RequestServices.GetService<IFileService>();

        if (files?.Enabled != true)
            return Error(StatusCodes.Status503ServiceUnavailable, "Files cannot be uploaded on this server.");

        if (!request.HasFormContentType)
            return Error(StatusCodes.Status415UnsupportedMediaType, "Send the file as multipart/form-data.");

        var page = WorkflowTriggerPage.Read(trigger.Config);
        var largest = page.Layout?.AllFields().Where(f => f.IsFile).Select(f => f.MaxFileBytes).DefaultIfEmpty(0).Max() ?? 0;

        if (largest == 0)
            return Error(StatusCodes.Status400BadRequest, "This form takes no files.");

        // The form's own limit, with room for the multipart framing; the server's default would allow far more.
        if (request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = largest + 64 * 1024;

        if (request.ContentLength > largest + 64 * 1024)
            return Error(StatusCodes.Status413PayloadTooLarge, "The file is too large.");

        IFormCollection form;

        try
        {
            form = await request.ReadFormAsync(new Microsoft.AspNetCore.Http.Features.FormOptions { MultipartBodyLengthLimit = largest + 64 * 1024, ValueCountLimit = 10 }, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException or IOException)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "The file is too large.");
        }

        var field = page.Layout.Find(form["field"].ToString());
        var file = form.Files.GetFile("file");

        if (field?.IsFile != true)
            return Error(StatusCodes.Status400BadRequest, "Name a file field of the form.");

        if (file == null || file.Length == 0)
            return Error(StatusCodes.Status400BadRequest, "Send the file in a field named 'file'.");

        if (file.Length > field.MaxFileBytes)
            return Error(StatusCodes.Status413PayloadTooLarge, $"The file is larger than {field.MaxFileBytes / 1024 / 1024} MB.");

        if (!WorkflowTriggerPage.IsAccepted(field.Accept, file.FileName, file.ContentType))
            return Error(StatusCodes.Status415UnsupportedMediaType, "This type of file is not taken here.");

        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (!limiter.TryAcquire(trigger))
            return Error(StatusCodes.Status429TooManyRequests, "Too many requests.");

        await using var content = file.OpenReadStream();

        var stored = await files.UploadAsync(content, file.FileName, file.ContentType, new FileUploadTarget { RetentionDays = 7 }, cancellationToken);

        if (!stored.IsSuccess || stored.Data == null)
            return Error(StatusCodes.Status422UnprocessableEntity, stored.Messages?.FirstOrDefault()?.Message ?? "The file could not be stored.");

        return Results.Json(new { @ref = stored.Data.Ref, name = stored.Data.Name, size = stored.Data.Size });
    }

    private async Task<IResult> FormResultAsync(WorkflowTrigger trigger, WorkflowTriggerPage page, Guid runId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (!await limiter.Waiting.WaitAsync(TimeSpan.Zero, cancellationToken))
            return Results.Json(new { ok = true, runId, status = WorkflowStatus.Pending.ToString() }, statusCode: StatusCodes.Status202Accepted);

        try
        {
            var until = timeProvider.GetUtcNow().AddSeconds(timeoutSeconds);

            while (true)
            {
                var status = await dbContext.WorkflowRuns.AsNoTracking().Where(r => r.Id == runId).Select(r => r.Status).FirstAsync(cancellationToken);

                if (status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
                {
                    if (status != WorkflowStatus.Completed)
                        return Results.Json(new { ok = false, runId, status = status.ToString(), error = "The form was received, but its processing failed." });

                    return Results.Json(new { ok = true, runId, status = status.ToString(), message = page.SuccessMessage, result = page.ReadResult(await GetResultsAsync(runId, cancellationToken)) });
                }

                if (timeProvider.GetUtcNow() >= until)
                    return Results.Json(new { ok = true, runId, status = status.ToString() }, statusCode: StatusCodes.Status202Accepted);

                await Task.Delay(_fastPollInterval, timeProvider, cancellationToken);
            }
        }
        finally
        {
            limiter.Waiting.Release();
        }
    }

    /// <summary>
    /// Sends a chat message: starts a run with the message and the conversation id, and answers with its reply when it
    /// ends in time. Otherwise the reply is asked for again with <see cref="ChatReplyAsync"/>.
    /// </summary>
    public async Task<IResult> ChatAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (trigger, error) = await FindPageAsync(request, WorkflowTriggerKind.Chat, cancellationToken);

        if (trigger == null)
            return error;

        var (body, bodyError) = await ReadObjectAsync(request, cancellationToken);

        if (body == null)
            return bodyError;

        var message = body["message"] is JsonValue m && m.TryGetValue<string>(out var text) ? text.Trim() : null;
        var session = body["session"] is JsonValue sv && sv.TryGetValue<string>(out var sessionText) ? sessionText.Trim() : null;

        if (string.IsNullOrEmpty(message) || message.Length > _maxMessageLength)
            return Error(StatusCodes.Status400BadRequest, $"Write a message of at most {_maxMessageLength} characters.");

        if (session != null && (session.Length > 100 || !session.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            return Error(StatusCodes.Status400BadRequest, "The conversation id is not valid.");

        var page = WorkflowTriggerPage.Read(trigger.Config);

        var input = new JsonObject { [page.MessageKey] = message };

        if (session != null)
            input[page.SessionKey] = session;

        var (runId, startError) = await StartAsync(trigger, input, $"Chat '{trigger.Name}'", cancellationToken);

        if (runId == null)
            return startError;

        return await ReplyAsync(trigger, page, runId.Value, trigger.ResponseTimeoutSeconds ?? WorkflowTriggerPage.DefaultChatTimeoutSeconds, cancellationToken);
    }

    /// <summary>
    /// The reply of a chat run that did not end while its message was sent. Waits a little for it.
    /// </summary>
    public async Task<IResult> ChatReplyAsync(Guid runId, HttpRequest request, CancellationToken cancellationToken)
    {
        var (trigger, error) = await FindPageAsync(request, WorkflowTriggerKind.Chat, cancellationToken);

        if (trigger == null)
            return error;

        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        // Only runs this chat started.
        if (!await dbContext.WorkflowRuns.AsNoTracking().AnyAsync(r => r.Id == runId && r.TriggerId == trigger.Id, cancellationToken))
            return Error(StatusCodes.Status404NotFound, "Not found.");

        return await ReplyAsync(trigger, WorkflowTriggerPage.Read(trigger.Config), runId, 20, cancellationToken);
    }

    /// <summary>
    /// Answers the preflight of a page embedded in another site.
    /// </summary>
    public async Task<IResult> PreflightAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        await AllowOriginAsync(request, null, cancellationToken);

        request.HttpContext.Response.Headers.AccessControlAllowMethods = "POST, OPTIONS";
        request.HttpContext.Response.Headers.AccessControlAllowHeaders = $"Content-Type, {PageTokenHeader}";
        request.HttpContext.Response.Headers.AccessControlMaxAge = "600";

        return Results.NoContent();
    }

    private async Task<IResult> ReplyAsync(WorkflowTrigger trigger, WorkflowTriggerPage page, Guid runId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (!await limiter.Waiting.WaitAsync(TimeSpan.Zero, cancellationToken))
            return Results.Json(new { runId, status = WorkflowStatus.Pending.ToString(), reply = (string)null }, statusCode: StatusCodes.Status202Accepted);

        try
        {
            var until = timeProvider.GetUtcNow().AddSeconds(timeoutSeconds);

            while (true)
            {
                var status = await dbContext.WorkflowRuns.AsNoTracking().Where(r => r.Id == runId).Select(r => r.Status).FirstAsync(cancellationToken);

                if (status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
                {
                    if (status != WorkflowStatus.Completed)
                        return Results.Json(new { runId, status = status.ToString(), reply = (string)null, error = "The reply could not be made." });

                    var reply = page.ReadReply(await GetResultsAsync(runId, cancellationToken));

                    return Results.Json(new { runId, status = status.ToString(), reply });
                }

                if (timeProvider.GetUtcNow() >= until)
                    return Results.Json(new { runId, status = status.ToString(), reply = (string)null }, statusCode: StatusCodes.Status202Accepted);

                await Task.Delay(_fastPollInterval, timeProvider, cancellationToken);
            }
        }
        finally
        {
            limiter.Waiting.Release();
        }
    }

    private async Task<(Guid? RunId, IResult Error)> StartAsync(WorkflowTrigger trigger, JsonObject input, string reason, CancellationToken cancellationToken)
    {
        using var scope = projectContext.EnterProjectScope(trigger.ProjectId);

        if (!limiter.TryAcquire(trigger))
            return (null, Error(StatusCodes.Status429TooManyRequests, "Too many requests."));

        var response = await mediator.Send(new TriggerWorkflowCommand
        {
            WorkflowId = trigger.WorkflowId,
            Reason = reason,
            Input = input,
            TriggerId = trigger.Id,
            ShouldLogActivity = false
        }, cancellationToken);

        if (!response.IsSuccess)
            return (null, Error(StatusCodes.Status422UnprocessableEntity, response.Messages?.FirstOrDefault()?.Message ?? "The workflow could not be started."));

        await dbContext.WorkflowTriggers.Where(t => t.Id == trigger.Id)
                       .ExecuteUpdateAsync(s => s.SetProperty(t => t.FireCount, t => t.FireCount + 1)
                                                 .SetProperty(t => t.LastTriggeredAt, timeProvider.GetUtcNow().UtcDateTime), CancellationToken.None);

        return (response.Data.Id, null);
    }

    private async Task<(JsonObject Body, IResult Error)> ReadObjectAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(request, cancellationToken);

        if (body == null)
            return (null, Error(StatusCodes.Status413PayloadTooLarge, $"The body is larger than {options.Value.MaxBodyBytes} bytes."));

        try
        {
            return body.Length == 0 ? (new JsonObject(), null) : JsonNode.Parse(body) is JsonObject obj ? (obj, null) : (null, Error(StatusCodes.Status400BadRequest, "The body must be a JSON object."));
        }
        catch (JsonException)
        {
            return (null, Error(StatusCodes.Status400BadRequest, "The body is not valid JSON."));
        }
    }

    private async Task<(WorkflowTrigger Trigger, IResult Error)> FindPageAsync(HttpRequest request, WorkflowTriggerKind? kind, CancellationToken cancellationToken)
    {
        var token = request.Headers[PageTokenHeader].ToString();

        var trigger = await FindAsync(token, WorkflowTriggerKind.Form, cancellationToken) ?? await FindAsync(token, WorkflowTriggerKind.Chat, cancellationToken);

        if (trigger == null || (kind != null && trigger.Kind != kind))
            return (null, Error(StatusCodes.Status404NotFound, "This page is not available."));

        if (!await AllowOriginAsync(request, trigger, cancellationToken))
            return (null, Error(StatusCodes.Status403Forbidden, "This page cannot be used from this site."));

        return (trigger, null);
    }

    /// <summary>
    /// Lets a site that embeds a chat read the answers. A page with allowed origins refuses other sites.
    /// </summary>
    private Task<bool> AllowOriginAsync(HttpRequest request, WorkflowTrigger trigger, CancellationToken cancellationToken)
    {
        var origin = request.Headers.Origin.ToString();

        if (string.IsNullOrEmpty(origin))
            return Task.FromResult(true);

        var self = $"{request.Scheme}://{request.Host}";
        var allowed = trigger == null ? [] : WorkflowTriggerPage.Read(trigger.Config).AllowedOrigins;

        if (trigger != null && allowed.Count > 0 && !string.Equals(origin, self, StringComparison.OrdinalIgnoreCase) && !allowed.Contains(origin.TrimEnd('/').ToLowerInvariant()))
            return Task.FromResult(false);

        request.HttpContext.Response.Headers.AccessControlAllowOrigin = origin;
        request.HttpContext.Response.Headers.Vary = "Origin";

        return Task.FromResult(true);
    }

    #endregion

    private static IResult Accepted(Guid runId, WorkflowStatus status) => Results.Json(new { runId, status = status.ToString() }, statusCode: StatusCodes.Status202Accepted);

    private static IResult Error(int statusCode, string message) => Results.Json(new { error = message }, statusCode: statusCode);
}
