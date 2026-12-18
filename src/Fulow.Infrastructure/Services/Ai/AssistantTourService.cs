using Fulow.Ai;
using Fulow.Application.Dtos.AiAssistantDtos;
using Fulow.Application.Features.Ai;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Features.Ai.Connections;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Ai;
using Fulow.Infrastructure.Persistence.Context;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Fulow.Infrastructure.Services.Ai;

/// <inheritdoc cref="IAssistantTourService"/>
/// <remarks>
/// The browser side is Klavoz; this answers its step calls with the project's own AI connection. The measurements live in memory and start over with the server. Every step is also logged.
/// </remarks>
public class AssistantTourService(FulowDbContext db,
                                  IProjectContext projectContext,
                                  IAiConnectionClient client,
                                  ProjectSecretMasking masking,
                                  IHttpContextAccessor httpContextAccessor,
                                  ILogger<AssistantTourService> logger) : IAssistantTourService
{
    private static readonly ConcurrentDictionary<string, Counters> _stats = new(StringComparer.Ordinal);

    // Tours already counted as started, so that a first step asked again is not counted twice.
    private static readonly ConcurrentDictionary<Guid, byte> _started = new();

    /// <inheritdoc/>
    public async Task<AssistantTourNextDto> NextAsync(AssistantTourNextRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Goal))
            throw new InvalidOperationException("Say what you want to learn.");

        var mode = AssistantTour.Mode(request.Mode);
        var counters = _stats.GetOrAdd(mode, _ => new Counters());

        if (request.TourId != Guid.Empty && _started.TryAdd(request.TourId, 0))
            counters.Add(c => c.Started++);

        var connection = await db.AiConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.Model && c.ProjectId == projectContext.ProjectId && c.IsEnabled, cancellationToken)
                         ?? throw new InvalidOperationException("Choose an AI connection.");

        // A tour step is a quick step: the project's quick connection answers it when there is one.
        connection = await db.AiConnections.AsNoTracking().FirstOrDefaultAsync(c => c.ProjectId == projectContext.ProjectId && c.IsEnabled && c.UseForQuickSteps, cancellationToken) ?? connection;

        var screenElements = request.Screen?.Elements ?? [];
        var elements = AssistantTour.Elements(screenElements);
        var ids = screenElements.Select(e => e.Id).Where(id => id != null).ToHashSet(StringComparer.Ordinal);

        var prompt = AssistantTour.Input(request, elements, await UserDataAsync(cancellationToken));

        await masking.LearnAsync(projectContext.ProjectId, prompt, cancellationToken);

        var completionRequest = new AiCompletionRequest
        {
            SystemPrompt = AssistantTour.InstructionsFor(request.Goal, connection.Profile().ContextWindow),
            Prompt = masking.Mask(prompt),
            MaxTokens = 600,
            JsonOutput = true,
            Effort = "low",
            // The instructions hold the map of the dashboard and are the same for every step: the provider keeps them.
            Cache = AiCachePolicy.Default,
        };

        var watch = Stopwatch.StartNew();
        AiCompletion completion;

        try
        {
            completion = await client.CompleteAsync(connection, completionRequest, new AiCallContext { Operation = "assistant-tour", UserName = httpContextAccessor.HttpContext?.User?.Identity?.Name, TimeoutSeconds = 60 }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            counters.Add(c => c.Failures++);
            logger.LogWarning(ex, "Tour {Tour} ({Mode}): the step call failed after {Ms} ms", request.TourId, mode, watch.ElapsedMilliseconds);

            throw new InvalidOperationException("The model could not write the next step. Try again.");
        }

        var step = AssistantTour.Read(completion.Text, ids);

        // An answer that is not the JSON asked for is asked once more: it is usually a one-off slip. An empty one is not: the
        // map filled a context window smaller than the model's profile says (Ollama sets its own), so it gets the short map.
        if (step == null)
        {
            logger.LogWarning("Tour {Tour} ({Mode}): unreadable answer, asking again: {Answer}", request.TourId, mode, completion.Text?.Length > 300 ? completion.Text[..300] : completion.Text);

            try
            {
                var retry = string.IsNullOrWhiteSpace(completion.Text) ? completionRequest with { SystemPrompt = AssistantTour.InstructionsFor(request.Goal, 0) } : completionRequest;
                var again = await client.CompleteAsync(connection, retry, new AiCallContext { Operation = "assistant-tour", UserName = httpContextAccessor.HttpContext?.User?.Identity?.Name, TimeoutSeconds = 60 }, cancellationToken);

                completion = new AiCompletion
                {
                    Text = again.Text,
                    Model = again.Model,
                    InputTokens = (completion.InputTokens ?? 0) + (again.InputTokens ?? 0),
                    OutputTokens = (completion.OutputTokens ?? 0) + (again.OutputTokens ?? 0),
                    CacheReadTokens = (completion.CacheReadTokens ?? 0) + (again.CacheReadTokens ?? 0),
                    CacheWriteTokens = (completion.CacheWriteTokens ?? 0) + (again.CacheWriteTokens ?? 0),
                };
                step = AssistantTour.Read(completion.Text, ids);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Tour {Tour} ({Mode}): the second step call failed", request.TourId, mode);
            }
        }

        watch.Stop();
        var cost = AiConnectionClient.Cost(connection, completion);

        counters.Add(c =>
        {
            c.Steps++;
            c.ModelMs += watch.ElapsedMilliseconds;
            c.ScreenMs += Math.Clamp(request.ScreenMs, 0, 60_000);
            c.InputTokens += completion.InputTokens ?? 0;
            c.OutputTokens += completion.OutputTokens ?? 0;
            c.Cost += cost ?? 0;

            if (step == null)
                c.Failures++;
            else if (step.InventedTarget)
                c.InvalidTargets++;
        });

        logger.LogInformation("Tour {Tour} ({Mode}) step {Step}: screen {ScreenMs} ms, model {ModelMs} ms, {Elements} elements, {Input}/{Output} tokens, cost {Cost}, model {Model}, target {Target}{Invented}{Done}",
                              request.TourId, mode, (request.Steps?.Count ?? 0) + 1, request.ScreenMs, watch.ElapsedMilliseconds, elements.Count, completion.InputTokens, completion.OutputTokens, cost, completion.Model, step?.Target ?? "none", step?.InventedTarget == true ? " (invented)" : "", step?.Done == true ? " done" : "");

        if (step == null)
            throw new InvalidOperationException("The model's answer could not be read. Try again.");

        return new AssistantTourNextDto
        {
            Target = step.Target,
            Text = masking.Mask(step.Text),
            WaitFor = step.WaitFor,
            Done = step.Done,
            Metrics = new AssistantTourMetricsDto
            {
                ModelMs = watch.ElapsedMilliseconds,
                InputTokens = completion.InputTokens,
                OutputTokens = completion.OutputTokens,
                Cost = cost,
                Model = completion.Model ?? connection.DefaultModel,
                InventedTarget = step.InventedTarget
            }
        };
    }

    /// <inheritdoc/>
    public void Finish(AssistantTourFinishRequest request)
    {
        var mode = AssistantTour.Mode(request.Mode);

        _stats.GetOrAdd(mode, _ => new Counters()).Add(c =>
        {
            c.Finished++;

            if (request.GoalReached)
                c.GoalReached++;
        });

        _started.TryRemove(request.TourId, out _);

        logger.LogInformation("Tour {Tour} ({Mode}) ended: {Outcome}, goal reached {Reached}, {Steps} steps", request.TourId, mode, request.Outcome, request.GoalReached, request.Steps);
    }

    /// <inheritdoc/>
    public List<AssistantTourModeStatsDto> Stats() => [.. AssistantTour.Modes.Select(mode =>
    {
        var c = _stats.GetOrAdd(mode, _ => new Counters()).Snapshot();

        return new AssistantTourModeStatsDto
        {
            Mode = mode,
            Started = c.Started,
            Finished = c.Finished,
            GoalReached = c.GoalReached,
            CompletionRate = c.Started == 0 ? 0 : Math.Round((double)c.GoalReached / c.Started, 3),
            Steps = c.Steps,
            InvalidTargets = c.InvalidTargets,
            Failures = c.Failures,
            AverageModelMs = c.Steps == 0 ? 0 : Math.Round((double)c.ModelMs / c.Steps),
            AverageScreenMs = c.Steps == 0 ? 0 : Math.Round((double)c.ScreenMs / c.Steps, 1),
            InputTokens = c.InputTokens,
            OutputTokens = c.OutputTokens,
            Cost = c.Cost
        };
    })];

    // Names from the user's own data, so a step can say "your order-api connection".
    private async Task<string> UserDataAsync(CancellationToken cancellationToken)
    {
        var projectId = projectContext.ProjectId;
        var workflows = await db.Workflows.AsNoTracking().Where(w => w.ProjectId == projectId).OrderByDescending(w => w.CreationDate).Select(w => w.Name).Take(10).ToListAsync(cancellationToken);
        var connections = await db.ConnectorConnections.AsNoTracking().Where(c => c.ProjectId == projectId && c.IsEnabled).OrderBy(c => c.Name).Select(c => new { c.Name, c.ConnectorKey }).Take(20).ToListAsync(cancellationToken);
        var apps = await db.Apps.AsNoTracking().Where(a => a.ProjectId == projectId).OrderBy(a => a.Name).Select(a => a.Name).Take(10).ToListAsync(cancellationToken);

        var text = new StringBuilder();

        if (connections.Count > 0)
            text.Append("app connections (name: app): ").AppendJoin(", ", connections.Select(c => $"{c.Name}: {c.ConnectorKey}")).AppendLine();

        if (workflows.Count > 0)
            text.Append("workflows: ").AppendJoin(", ", workflows).AppendLine();

        if (apps.Count > 0)
            text.Append("dashboard apps: ").AppendJoin(", ", apps).AppendLine();

        return text.ToString().Trim();
    }

    private sealed class Counters
    {
        private readonly Lock _lock = new();

        public int Started, Finished, GoalReached, Steps, InvalidTargets, Failures;
        public long ModelMs, ScreenMs, InputTokens, OutputTokens;
        public decimal Cost;

        public void Add(Action<Counters> change)
        {
            lock (_lock)
                change(this);
        }

        public Counters Snapshot()
        {
            lock (_lock)
                return (Counters)MemberwiseClone();
        }
    }
}
