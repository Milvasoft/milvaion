using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Fulow.Api.Services.Webhooks;
using Fulow.Application.Features.Apps;
using Fulow.Application.Features.ScheduledJobs.TriggerScheduledJob;
using Fulow.Application.Features.Workflows.TriggerWorkflow;
using Fulow.Application.Features.Workflows.WorkflowTriggers;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Utils.Projects;
using Fulow.Infrastructure.Persistence.Context;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Api.Services.Apps;

/// <summary>
/// Runs published apps (<c>/a/{token}</c>) and the preview of the app designer. A form or a button of the app starts
/// its workflow or its job; a table, a chart, a key/value value or a run list reads only what the app's components name, so the
/// address never opens more of the project than the page shows.
/// </summary>
public sealed class AppRuntimeService(FulowDbContext dbContext,
                                      IProjectContext projectContext,
                                      IMediator mediator,
                                      WebhookService webhooks,
                                      WebhookLimiter limiter,
                                      AppRunLimiter runLimiter,
                                      TimeProvider timeProvider,
                                      IAssistantTools tools,
                                      IHttpContextAccessor httpContextAccessor,
                                      IMemoryCache cache)
{
    /// <summary>Path of the public app endpoints. The token comes in <see cref="TokenHeader"/>.</summary>
    public const string PublicPath = "/api/v1/public/apps";

    /// <summary>Header that carries the token of an app.</summary>
    public const string TokenHeader = "X-Fulow-App";

    private const int _tokenLength = 43;
    private const int _maxBodyBytes = 256 * 1024;
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMilliseconds(150);

    #region Public

    /// <summary>What a published app shows: its page and the input schemas of its forms.</summary>
    public async Task<IResult> DescribeAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (app, error) = await FindAsync(request, cancellationToken);

        return app == null ? error : await DescribeAsync(app, cancellationToken);
    }

    /// <summary>Starts the run of a form or a button of a published app.</summary>
    public async Task<IResult> RunAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (app, error) = await FindAsync(request, cancellationToken);

        if (app == null)
            return error;

        var (body, bodyError) = await ReadBodyAsync(request, cancellationToken);

        return body == null ? bodyError : await RunAsync(app, body, cancellationToken);
    }

    /// <summary>The result of a run a published app started, waiting a little for it.</summary>
    public async Task<IResult> RunResultAsync(Guid runId, HttpRequest request, CancellationToken cancellationToken)
    {
        var (app, error) = await FindAsync(request, cancellationToken);

        if (app == null)
            return error;

        var (body, bodyError) = await ReadBodyAsync(request, cancellationToken);

        return body == null ? bodyError : await RunResultAsync(app, runId, body, cancellationToken);
    }

    /// <summary>The data of a table, a chart, a key/value value or a run list of a published app.</summary>
    public async Task<IResult> DataAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (app, error) = await FindAsync(request, cancellationToken);

        if (app == null)
            return error;

        var (body, bodyError) = await ReadBodyAsync(request, cancellationToken);

        return body == null ? bodyError : await DataAsync(app, body, cancellationToken);
    }

    /// <summary>Answers the preflight of an app embedded in another site.</summary>
    public IResult Preflight(HttpRequest request)
    {
        AllowOrigin(request, null);

        request.HttpContext.Response.Headers.AccessControlAllowMethods = "POST, OPTIONS";
        request.HttpContext.Response.Headers.AccessControlAllowHeaders = $"Content-Type, Authorization, {TokenHeader}";
        request.HttpContext.Response.Headers.AccessControlMaxAge = "600";

        return Results.NoContent();
    }

    #endregion

    #region Shared by the address and the preview

    /// <summary>The page of an app with the input schemas of its forms.</summary>
    public async Task<IResult> DescribeAsync(FulowApp app, CancellationToken cancellationToken)
    {
        using var scope = projectContext.EnterProjectScope(app.ProjectId);

        var definition = AppDefinition.Read(app.Definition);
        var forms = definition.Components.Where(c => c.Type == AppComponentTypes.Form).ToList();
        var formWorkflows = forms.Where(c => c.WorkflowId.HasValue).Select(c => c.WorkflowId.Value).Distinct().ToList();
        var formJobs = forms.Where(c => c.JobId.HasValue).Select(c => c.JobId.Value).Distinct().ToList();
        var workflows = formWorkflows.Count == 0 ? [] : await dbContext.Workflows.AsNoTracking().Where(w => formWorkflows.Contains(w.Id)).Select(w => new { w.Id, w.Definition }).ToListAsync(cancellationToken);
        var jobs = formJobs.Count == 0 ? [] : await dbContext.ScheduledJobs.AsNoTracking().Where(j => formJobs.Contains(j.Id)).Select(j => new { j.Id, j.JobData }).ToListAsync(cancellationToken);
        var schemas = new JsonObject();

        foreach (var component in forms)
        {
            schemas[component.Id] = component.JobId.HasValue
                ? JobFormSchema(jobs.Find(j => j.Id == component.JobId)?.JobData)
                : workflows.Find(w => w.Id == component.WorkflowId)?.Definition?.InputSchema?.DeepClone();
        }

        // The fixed input of a button is the app's own; visitors see only the page.
        var page = definition.ToNode();

        foreach (var component in page["components"]?.AsArray() ?? [])
            component?.AsObject().Remove("input");

        return Results.Json(new { name = app.Name, description = app.Description, definition = page, schemas });
    }

    /// <summary>Starts the run of a form or code (<c>input</c> is what they send) or a button (its own input).</summary>
    public async Task<IResult> RunAsync(FulowApp app, JsonObject body, CancellationToken cancellationToken)
    {
        var component = AppDefinition.Read(app.Definition).Find(Text(body, "componentId"));
        var target = component?.RunTarget(Text(body, "action"));

        if (target == null)
            return Error(StatusCodes.Status404NotFound, "The component was not found.");

        if (!runLimiter.TryAcquire(app.Id))
            return Error(StatusCodes.Status429TooManyRequests, "Too many requests.");

        var answers = body["input"] as JsonObject;

        // Taken out of the body, so the run gets a node of its own.
        body.Remove("input");

        var input = component.Type == AppComponentTypes.Button ? component.Input?.DeepClone().AsObject() ?? [] : answers ?? [];

        using var scope = projectContext.EnterProjectScope(app.ProjectId);

        if (target.JobId is { } jobId)
            return await RunJobAsync(app, target, jobId, input, cancellationToken);

        var response = await mediator.Send(new TriggerWorkflowCommand
        {
            WorkflowId = target.WorkflowId.Value,
            Reason = Reason(app),
            Input = input,
            ShouldLogActivity = false
        }, cancellationToken);

        if (!response.IsSuccess)
            return Error(StatusCodes.Status422UnprocessableEntity, response.Messages?.FirstOrDefault()?.Message ?? "The workflow could not be started.");

        if (!target.Wait)
            return Results.Json(new { runId = response.Data.Id, status = WorkflowStatus.Pending.ToString() });

        return await WaitAsync(target, response.Data.Id, target.TimeoutSeconds, cancellationToken);
    }

    /// <summary>The result of a run started by a form or a button of the app.</summary>
    public async Task<IResult> RunResultAsync(FulowApp app, Guid runId, JsonObject body, CancellationToken cancellationToken)
    {
        var target = AppDefinition.Read(app.Definition).Find(Text(body, "componentId"))?.RunTarget(Text(body, "action"));

        if (target == null)
            return Error(StatusCodes.Status404NotFound, "The component was not found.");

        using var scope = projectContext.EnterProjectScope(app.ProjectId);

        var reason = Reason(app);

        if (target.JobId is { } jobId)
        {
            // Only runs this app started of the component's job: the trigger writes the reason in the first log.
            var started = $"triggered: {reason}";

            if (!await dbContext.JobOccurrences.AsNoTracking().AnyAsync(o => o.Id == runId && o.JobId == jobId && o.WorkflowRunId == null, cancellationToken)
                || !await dbContext.JobOccurrenceLogs.AsNoTracking().AnyAsync(l => l.OccurrenceId == runId && l.Category == "ManualTrigger" && l.Message.Contains(started), cancellationToken))
                return Error(StatusCodes.Status404NotFound, "Not found.");

            return await WaitJobAsync(target, runId, 20, cancellationToken);
        }

        // Only runs this app started of the component's workflow.
        if (!await dbContext.WorkflowRuns.AsNoTracking().AnyAsync(r => r.Id == runId && r.WorkflowId == target.WorkflowId && r.TriggerReason == reason, cancellationToken))
            return Error(StatusCodes.Status404NotFound, "Not found.");

        return await WaitAsync(target, runId, 20, cancellationToken);
    }

    /// <summary>The data of a table, a chart, a key/value value, a run list or code that reads a source.</summary>
    public async Task<IResult> DataAsync(FulowApp app, JsonObject body, CancellationToken cancellationToken)
    {
        var component = AppDefinition.Read(app.Definition).Find(Text(body, "componentId"));

        if (component == null)
            return Error(StatusCodes.Status404NotFound, "The component was not found.");

        using var scope = projectContext.EnterProjectScope(app.ProjectId);

        switch (component.Type)
        {
            case AppComponentTypes.Runs when component.JobId.HasValue:
                var occurrences = await dbContext.JobOccurrences.AsNoTracking()
                                                 .Where(o => o.JobId == component.JobId && o.WorkflowRunId == null)
                                                 .OrderByDescending(o => o.CreatedAt)
                                                 .Take(component.Limit ?? 10)
                                                 .Select(o => new { o.Id, o.Status, o.CreatedAt, o.StartTime, o.EndTime, o.DurationMs })
                                                 .ToListAsync(cancellationToken);

                return Results.Json(new { data = occurrences.Select(o => new { id = o.Id, status = RunStatus(o.Status), createdAt = o.CreatedAt, startTime = o.StartTime, endTime = o.EndTime, durationMs = o.DurationMs }) });

            case AppComponentTypes.Runs:
                var limit = component.Limit ?? 10;
                var runs = await dbContext.WorkflowRuns.AsNoTracking()
                                          .Where(r => r.WorkflowId == component.WorkflowId && r.ParentRunId == null && !r.IsTest)
                                          .OrderByDescending(r => r.CreatedAt)
                                          .Take(limit)
                                          .Select(r => new { id = r.Id, status = r.Status.ToString(), createdAt = r.CreatedAt, startTime = r.StartTime, endTime = r.EndTime, durationMs = r.DurationMs, reason = r.TriggerReason })
                                          .ToListAsync(cancellationToken);

                return Results.Json(new { data = runs });

            case AppComponentTypes.Kv:
                return Results.Json(new { data = Walk(await ReadKvAsync(component.Namespace, component.Key, cancellationToken), component.Path) });

            case AppComponentTypes.Table or AppComponentTypes.Chart or AppComponentTypes.Code when component.Source?.Kind == AppSourceKinds.Tool:
                var (toolData, toolError) = await ReadToolAsync(app, component, cancellationToken);

                return toolError ?? Results.Json(new { data = Walk(toolData, component.Path) });

            case AppComponentTypes.Table or AppComponentTypes.Chart or AppComponentTypes.Code when component.Source != null:
                JsonNode data = component.Source?.Kind switch
                {
                    AppSourceKinds.LastRun when component.Source.JobId is { } sourceJob => await LastJobResultAsync(sourceJob, cancellationToken),
                    AppSourceKinds.LastRun => await LastRunResultsAsync(component.Source.WorkflowId.Value, cancellationToken),
                    AppSourceKinds.Kv => await ReadKvAsync(component.Source.Namespace, component.Source.Key, cancellationToken),
                    // The page has the result of its own form or button.
                    _ => null,
                };

                return Results.Json(new { data = Walk(data, component.Path) });

            default:
                return Error(StatusCodes.Status400BadRequest, "This component has no data.");
        }
    }

    #endregion

    #region Access

    /// <summary>
    /// Whether the user of the request may open the app: anyone for a public app, a signed-in user for the others, and
    /// one with a role of the app (in the instance or in the app's project) for an app by role.
    /// </summary>
    public async Task<IResult> CheckAccessAsync(FulowApp app, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (app.Access == AppAccess.Public)
            return null;

        if (user?.Identity?.IsAuthenticated != true)
            return Results.Json(new { error = "Sign in to open this app.", signIn = true }, statusCode: StatusCodes.Status401Unauthorized);

        if (app.Access == AppAccess.SignedIn)
            return null;

        var allowed = AppSettings.Read(app.Settings).Roles;

        if (!int.TryParse(user.FindFirstValue(FulowClaimTypes.UserId), NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId))
            return Error(StatusCodes.Status403Forbidden, "Your account may not open this app.");

        using var scope = projectContext.EnterSystemScope();

        var roles = await dbContext.UserRoleRelations.AsNoTracking().Where(r => r.UserId == userId).Select(r => r.Role.Name)
                                   .Concat(dbContext.ProjectMemberships.AsNoTracking().Where(m => m.UserId == userId && m.ProjectId == app.ProjectId).Select(m => m.Role.Name))
                                   .ToListAsync(cancellationToken);

        return roles.Any(r => allowed.Contains(r, StringComparer.OrdinalIgnoreCase)) ? null : Error(StatusCodes.Status403Forbidden, "Your account may not open this app.");
    }

    private async Task<(FulowApp App, IResult Error)> FindAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var token = request.Headers[TokenHeader].ToString();

        FulowApp app = null;

        if (token.Length == _tokenLength)
        {
            using var scope = projectContext.EnterSystemScope();

            var hash = WorkflowTriggerToken.Hash(token);

            app = await dbContext.Apps.AsNoTracking().FirstOrDefaultAsync(a => a.TokenHash == hash && a.IsPublished, cancellationToken);

            if (app != null && !await dbContext.Projects.AnyAsync(p => p.Id == app.ProjectId && p.ArchivedAt == null, cancellationToken))
                app = null;
        }

        if (app == null)
            return (null, Error(StatusCodes.Status404NotFound, "This app is not available."));

        if (!AllowOrigin(request, app))
            return (null, Error(StatusCodes.Status403Forbidden, "This app cannot be used from this site."));

        var denied = await CheckAccessAsync(app, request.HttpContext.User, cancellationToken);

        return denied == null ? (app, null) : (null, denied);
    }

    /// <summary>Lets a site that embeds the app read the answers. An app with allowed origins refuses other sites.</summary>
    private static bool AllowOrigin(HttpRequest request, FulowApp app)
    {
        var origin = request.Headers.Origin.ToString();

        if (string.IsNullOrEmpty(origin))
            return true;

        var self = $"{request.Scheme}://{request.Host}";
        var allowed = app == null ? [] : AppSettings.Read(app.Settings).AllowedOrigins;

        if (app != null && allowed.Count > 0 && !string.Equals(origin, self, StringComparison.OrdinalIgnoreCase) && !allowed.Contains(origin.TrimEnd('/').ToLowerInvariant()))
            return false;

        request.HttpContext.Response.Headers.AccessControlAllowOrigin = origin;
        request.HttpContext.Response.Headers.AccessControlAllowCredentials = "true";
        request.HttpContext.Response.Headers.Vary = "Origin";

        return true;
    }

    #endregion

    private async Task<IResult> WaitAsync(AppRunTarget target, Guid runId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        if (!await limiter.Waiting.WaitAsync(TimeSpan.Zero, cancellationToken))
            return Results.Json(new { runId, status = WorkflowStatus.Pending.ToString() }, statusCode: StatusCodes.Status202Accepted);

        try
        {
            var until = timeProvider.GetUtcNow().AddSeconds(timeoutSeconds);

            while (true)
            {
                var run = await dbContext.WorkflowRuns.AsNoTracking().Where(r => r.Id == runId).Select(r => new { r.Status }).FirstAsync(cancellationToken);

                if (run.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
                {
                    if (run.Status != WorkflowStatus.Completed)
                        return Results.Json(new { runId, status = run.Status.ToString(), error = $"The workflow ended {run.Status.ToString().ToLowerInvariant()}." });

                    var results = await webhooks.GetResultsAsync(runId, cancellationToken);

                    return Results.Json(new { runId, status = run.Status.ToString(), result = new WorkflowTriggerPage { ResultPath = target.ResultPath }.ReadResult(results) });
                }

                if (timeProvider.GetUtcNow() >= until)
                    return Results.Json(new { runId, status = run.Status.ToString() }, statusCode: StatusCodes.Status202Accepted);

                await Task.Delay(_pollInterval, timeProvider, cancellationToken);
            }
        }
        finally
        {
            limiter.Waiting.Release();
        }
    }

    /// <summary>
    /// Starts the job of a component. The input goes over the job's saved data key by key; an empty answer keeps the saved
    /// value, so a form need not show what the job keeps.
    /// </summary>
    private async Task<IResult> RunJobAsync(FulowApp app, AppRunTarget target, Guid jobId, JsonObject input, CancellationToken cancellationToken)
    {
        var saved = await dbContext.ScheduledJobs.AsNoTracking().Where(j => j.Id == jobId).Select(j => j.JobData).FirstOrDefaultAsync(cancellationToken);
        var data = ParseObject(saved) ?? [];

        foreach (var (key, value) in input.ToList())
        {
            if (value is null || (value is JsonValue v && v.TryGetValue<string>(out var text) && text.Length == 0))
                continue;

            input.Remove(key);
            data[key] = value;
        }

        var response = await mediator.Send(new TriggerScheduledJobCommand
        {
            JobId = jobId,
            Reason = Reason(app),
            JobData = data.Count == 0 && string.IsNullOrWhiteSpace(saved) ? null : data.ToJsonString(),
        }, cancellationToken);

        if (!response.IsSuccess)
            return Error(StatusCodes.Status422UnprocessableEntity, response.Messages?.FirstOrDefault()?.Message ?? "The job could not be started.");

        if (!target.Wait)
            return Results.Json(new { runId = response.Data, status = WorkflowStatus.Pending.ToString() });

        return await WaitJobAsync(target, response.Data, target.TimeoutSeconds, cancellationToken);
    }

    private async Task<IResult> WaitJobAsync(AppRunTarget target, Guid occurrenceId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        if (!await limiter.Waiting.WaitAsync(TimeSpan.Zero, cancellationToken))
            return Results.Json(new { runId = occurrenceId, status = WorkflowStatus.Pending.ToString() }, statusCode: StatusCodes.Status202Accepted);

        try
        {
            var until = timeProvider.GetUtcNow().AddSeconds(timeoutSeconds);

            while (true)
            {
                var occurrence = await dbContext.JobOccurrences.AsNoTracking().Where(o => o.Id == occurrenceId).Select(o => new { o.Status, o.Result }).FirstAsync(cancellationToken);
                var status = RunStatus(occurrence.Status);

                if (occurrence.Status is not (JobOccurrenceStatus.Queued or JobOccurrenceStatus.Running))
                {
                    if (occurrence.Status != JobOccurrenceStatus.Completed)
                        return Results.Json(new { runId = occurrenceId, status, error = $"The job ended {status.ToLowerInvariant()}." });

                    return Results.Json(new { runId = occurrenceId, status, result = Walk(ParseResult(occurrence.Result), target.ResultPath) });
                }

                if (timeProvider.GetUtcNow() >= until)
                    return Results.Json(new { runId = occurrenceId, status }, statusCode: StatusCodes.Status202Accepted);

                await Task.Delay(_pollInterval, timeProvider, cancellationToken);
            }
        }
        finally
        {
            limiter.Waiting.Release();
        }
    }

    private async Task<JsonNode> LastJobResultAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var result = await dbContext.JobOccurrences.AsNoTracking()
                                    .Where(o => o.JobId == jobId && o.Status == JobOccurrenceStatus.Completed && o.WorkflowRunId == null)
                                    .OrderByDescending(o => o.CreatedAt)
                                    .Select(o => o.Result)
                                    .FirstOrDefaultAsync(cancellationToken);

        return ParseResult(result);
    }

    /// <summary>The status of a job run in the words of a workflow run, which the page reads: queued is pending.</summary>
    private static string RunStatus(JobOccurrenceStatus status) => status == JobOccurrenceStatus.Queued ? WorkflowStatus.Pending.ToString() : status.ToString();

    /// <summary>The result of a job: JSON when it is JSON, else the text.</summary>
    private static JsonNode ParseResult(string result)
    {
        if (string.IsNullOrWhiteSpace(result))
            return null;

        try
        {
            return JsonNode.Parse(result);
        }
        catch (JsonException)
        {
            return JsonValue.Create(result);
        }
    }

    private static JsonObject ParseObject(string json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A form of the keys of a job's saved data that a visitor can type: text, numbers and yes/no. Text shows no saved
    /// value, since job data can hold what the page must not show; numbers and yes/no start at it.
    /// </summary>
    public static JsonObject JobFormSchema(string jobData)
    {
        var properties = new JsonObject();

        foreach (var (key, value) in ParseObject(jobData) ?? [])
        {
            if (value is not JsonValue v)
                continue;

            var field = v.GetValueKind() switch
            {
                JsonValueKind.String => new JsonObject { ["type"] = "string" },
                JsonValueKind.Number => new JsonObject { ["type"] = v.TryGetValue<long>(out _) ? "integer" : "number", ["default"] = v.DeepClone() },
                JsonValueKind.True or JsonValueKind.False => new JsonObject { ["type"] = "boolean", ["default"] = v.DeepClone() },
                _ => null,
            };

            if (field == null)
                continue;

            field["title"] = key;
            properties[key] = field;
        }

        return new JsonObject { ["type"] = "object", ["properties"] = properties };
    }

    private async Task<JsonNode> LastRunResultsAsync(Guid workflowId, CancellationToken cancellationToken)
    {
        var runId = await dbContext.WorkflowRuns.AsNoTracking()
                                   .Where(r => r.WorkflowId == workflowId && r.Status == WorkflowStatus.Completed && r.ParentRunId == null && !r.IsTest)
                                   .OrderByDescending(r => r.CreatedAt)
                                   .Select(r => (Guid?)r.Id)
                                   .FirstOrDefaultAsync(cancellationToken);

        return runId == null ? null : await webhooks.GetResultsAsync(runId.Value, cancellationToken);
    }

    /// <summary>
    /// Runs the read-only tool of a source as the user who opened the app, with that user's permissions: a user who may not
    /// read the data gets an error, not the data. A public app has no user, so it shows no tool data. Results are kept a
    /// minute per user, so a page that many people open does not run the tool for every one of them.
    /// </summary>
    private async Task<(JsonNode Data, IResult Error)> ReadToolAsync(FulowApp app, AppComponent component, CancellationToken cancellationToken)
    {
        var user = httpContextAccessor.HttpContext?.User;

        if (app.Access == AppAccess.Public || user?.Identity?.IsAuthenticated != true || user.FindFirstValue(FulowClaimTypes.UserId) is not { } userId)
            return (null, Error(StatusCodes.Status403Forbidden, "This component reads Fulow data as the signed-in user; a public app cannot show it."));

        if (!AppToolSources.Allowed.Contains(component.Source.Tool))
            return (null, Error(StatusCodes.Status400BadRequest, "This component reads from a tool that is not allowed."));

        var key = $"app-tool:{app.Id:N}:{component.Id}:{userId}:{component.Source.Tool}:{component.Source.Arguments}";

        if (cache.TryGetValue(key, out JsonNode cached))
            return (cached?.DeepClone(), null);

        var result = await tools.InvokeAsync(component.Source.Tool, component.Source.Arguments ?? "{}", cancellationToken);

        if (result.IsError)
            return (null, Error(StatusCodes.Status422UnprocessableEntity, result.Content));

        JsonNode data;

        try
        {
            data = JsonNode.Parse(result.Content);
        }
        catch (JsonException)
        {
            data = JsonValue.Create(result.Content);
        }

        cache.Set(key, data, TimeSpan.FromMinutes(1));

        return (data?.DeepClone(), null);
    }

    private async Task<JsonNode> ReadKvAsync(string ns, string key, CancellationToken cancellationToken)
    {
        var name = string.IsNullOrWhiteSpace(ns) ? "default" : ns;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var value = await dbContext.KvEntries.AsNoTracking()
                                   .Where(e => e.Namespace == name && e.Key == key && (e.ExpiresAt == null || e.ExpiresAt > now))
                                   .Select(e => e.Value)
                                   .FirstOrDefaultAsync(cancellationToken);

        try
        {
            return value == null ? null : JsonNode.Parse(value);
        }
        catch (JsonException)
        {
            return JsonValue.Create(value);
        }
    }

    /// <summary>
    /// A dot path in the data: from the top, or else, for the results of a run (keyed by step), in each result in turn.
    /// </summary>
    public static JsonNode Walk(JsonNode data, string path)
    {
        if (string.IsNullOrEmpty(path) || data == null)
            return data?.DeepClone();

        return new WorkflowTriggerPage { ResultPath = path }.ReadResult(data as JsonObject ?? new JsonObject { ["value"] = data.DeepClone() });
    }

    private static string Reason(FulowApp app) => $"App '{app.Name}'";

    private static string Text(JsonObject body, string name) => body[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static async Task<(JsonObject Body, IResult Error)> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > _maxBodyBytes)
            return (null, Error(StatusCodes.Status413PayloadTooLarge, "The body is too large."));

        try
        {
            using var reader = new StreamReader(request.Body);
            var buffer = new char[_maxBodyBytes + 1];
            var read = await reader.ReadBlockAsync(buffer, cancellationToken);

            if (read > _maxBodyBytes)
                return (null, Error(StatusCodes.Status413PayloadTooLarge, "The body is too large."));

            var text = new string(buffer, 0, read);

            return string.IsNullOrWhiteSpace(text) ? ([], null) : JsonNode.Parse(text) is JsonObject obj ? (obj, null) : (null, Error(StatusCodes.Status400BadRequest, "The body must be a JSON object."));
        }
        catch (JsonException)
        {
            return (null, Error(StatusCodes.Status400BadRequest, "The body is not valid JSON."));
        }
    }

    private static IResult Error(int statusCode, string message) => Results.Json(new { error = message }, statusCode: statusCode);
}

/// <summary>
/// Runs an app may start in a minute, per app: an address that is passed around cannot flood the workers.
/// </summary>
public sealed class AppRunLimiter(TimeProvider timeProvider)
{
    /// <summary>Runs an app may start in a minute.</summary>
    public const int RunsPerMinute = 120;

    private readonly ConcurrentDictionary<Guid, (long Minute, int Count)> _windows = new();

    /// <summary>Counts a run; false when the app has started its share this minute.</summary>
    public bool TryAcquire(Guid appId)
    {
        var minute = timeProvider.GetUtcNow().ToUnixTimeSeconds() / 60;
        var allowed = false;

        _windows.AddOrUpdate(appId, _ => { allowed = true; return (minute, 1); }, (_, window) =>
        {
            if (window.Minute != minute)
            {
                allowed = true;
                return (minute, 1);
            }

            allowed = window.Count < RunsPerMinute;

            return allowed ? (minute, window.Count + 1) : window;
        });

        // Old windows of apps that are no longer used are dropped now and then.
        if (_windows.Count > 10_000)
        {
            foreach (var key in _windows.Where(w => w.Value.Minute < minute).Select(w => w.Key).ToList())
                _windows.TryRemove(key, out _);
        }

        return allowed;
    }
}
