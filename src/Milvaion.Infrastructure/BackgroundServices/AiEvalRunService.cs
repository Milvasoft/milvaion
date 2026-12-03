using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvaion.Ai;
using Milvaion.Application.Features.Ai;
using Milvaion.Application.Features.Ai.Evals;
using Milvaion.Application.Features.Ai.Usage;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Domain.JsonModels;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Ai;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Diagnostics;

namespace Milvaion.Infrastructure.BackgroundServices;

/// <summary>
/// Makes the calls of evaluation runs. Any number of API instances may do it: a run is held by one, and goes on at another when
/// that one is gone. Stored answers are not asked for again.
/// </summary>
public class AiEvalRunService(IServiceScopeFactory scopeFactory, IAiConnectionClient client, ILoggerFactory loggerFactory) : BackgroundService
{
    private const int _holdSeconds = 15;
    private const int _parallelCalls = 4;
    private const int _judgeMaxTokens = 2048;

    /// <summary>Characters of an answer that are kept. Metrics see all of it.</summary>
    public const int MaxStoredOutput = 20_000;

    private static readonly TimeSpan _renewInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(5);

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<AiEvalRunService>();

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;

            try
            {
                worked = await RunNextAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "An evaluation run could not be continued");
            }

            try
            {
                if (!worked)
                    await Task.Delay(_pollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<bool> RunNextAsync(CancellationToken stoppingToken)
    {
        var holder = Guid.CreateVersion7();
        AiEvalRun run;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var runs = Runs(Db(scope));

            var id = await runs.Where(r => r.Status == AiEvalRunStatus.Queued || (r.Status == AiEvalRunStatus.Running && r.HeldUntil < DateTime.UtcNow))
                               // A project whose run is already being worked on waits behind the others.
                               .OrderBy(r => runs.Any(o => o.ProjectId == r.ProjectId && o.Id != r.Id && o.Status == AiEvalRunStatus.Running && o.HeldUntil > DateTime.UtcNow))
                               .ThenBy(r => r.CreatedAt)
                               .Select(r => (Guid?)r.Id)
                               .FirstOrDefaultAsync(stoppingToken);

            if (id == null)
                return false;

            // Whoever changes the row first has the run. Both times are the database's.
            var held = await runs.Where(r => r.Id == id && (r.Status == AiEvalRunStatus.Queued || (r.Status == AiEvalRunStatus.Running && r.HeldUntil < DateTime.UtcNow)))
                                 .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, AiEvalRunStatus.Running)
                                                           .SetProperty(r => r.HeldBy, holder)
                                                           .SetProperty(r => r.HeldUntil, r => DateTime.UtcNow.AddSeconds(_holdSeconds)), stoppingToken);

            if (held == 0)
                return true;

            run = await runs.AsNoTracking().FirstAsync(r => r.Id == id, stoppingToken);
        }

        // Cancelled, deleted or taken over by another instance.
        using var lost = new CancellationTokenSource();
        using var ended = new CancellationTokenSource();
        using var working = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lost.Token);

        var renewal = RenewAsync(run.Id, holder, lost, ended.Token);
        var status = AiEvalRunStatus.Completed;
        string error = null;

        try
        {
            error = await RunAsync(run, working);

            if (error != null)
                status = AiEvalRunStatus.Failed;
        }
        catch (OperationCanceledException) when (working.IsCancellationRequested)
        {
            // Not ended by this instance: a stopping one leaves the run to the next.
            return true;
        }
        catch (Exception ex)
        {
            // Ended here, or it would be tried, and paid for, again and again.
            _logger.Error(ex, "The evaluation run {RunId} failed", run.Id);

            (status, error) = (AiEvalRunStatus.Failed, "The run failed. The server log has the details.");
        }
        finally
        {
            await ended.CancelAsync();
            await renewal;
        }

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            await Runs(Db(scope)).Where(r => r.Id == run.Id && r.HeldBy == holder && r.Status == AiEvalRunStatus.Running)
                                 .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status).SetProperty(r => r.Error, AiUsageRecorder.Limit(error, 1000)).SetProperty(r => r.FinishedAt, DateTime.UtcNow), CancellationToken.None);
        }

        return true;
    }

    /// <summary>
    /// Asks for every missing answer. Returns why the run cannot go on, or null.
    /// </summary>
    private async Task<string> RunAsync(AiEvalRun run, CancellationTokenSource working)
    {
        Dictionary<Guid, AiConnection> connections;
        HashSet<(int, int)> done;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = Db(scope);

            connections = await db.AiConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().Where(c => c.ProjectId == run.ProjectId).ToDictionaryAsync(c => c.Id, working.Token);
            done = [.. (await Results(db).Where(r => r.RunId == run.Id).Select(r => new { r.VariantIndex, r.CaseIndex }).ToListAsync(working.Token)).Select(r => (r.VariantIndex, r.CaseIndex))];
        }

        var missing = run.Cases.SelectMany((_, c) => run.Variants.Select((_, v) => (Variant: v, Case: c))).Where(x => !done.Contains((x.Variant, x.Case))).ToList();

        string stop = null;
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(working.Token);

        try
        {
            await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = _parallelCalls, CancellationToken = stopped.Token }, async (item, token) =>
            {
                try
                {
                    var result = await AnswerAsync(run, item.Variant, item.Case, connections, token);

                    await using var scope = scopeFactory.CreateAsyncScope();
                    var db = Db(scope);

                    db.AiEvalResults.Add(result);
                    await db.SaveChangesAsync(token);
                }
                catch (AiBudgetException ex)
                {
                    // Every further call would be refused as well.
                    Interlocked.CompareExchange(ref stop, ex.Message, null);
                    await stopped.CancelAsync();
                }
            });
        }
        catch (OperationCanceledException) when (stop != null && !working.IsCancellationRequested)
        {
            // Stopped by the budget.
        }

        return stop;
    }

    private async Task<AiEvalResult> AnswerAsync(AiEvalRun run, int variantIndex, int caseIndex, Dictionary<Guid, AiConnection> connections, CancellationToken cancellationToken)
    {
        var variant = run.Variants[variantIndex];
        var item = run.Cases[caseIndex];
        var result = new AiEvalResult { Id = Guid.CreateVersion7(), ProjectId = run.ProjectId, RunId = run.Id, VariantIndex = variantIndex, CaseIndex = caseIndex };

        await using var scope = scopeFactory.CreateAsyncScope();
        var masking = scope.ServiceProvider.GetRequiredService<ProjectSecretMasking>();

        var prompt = variant.Prompt.Replace(StartAiEvalRunCommand.InputPlaceholder, item.Input, StringComparison.Ordinal);

        await masking.LearnAsync(run.ProjectId, $"{variant.SystemPrompt}\n{prompt}\n{item.Expected}", cancellationToken);

        if (!connections.TryGetValue(variant.ConnectionId, out var connection))
        {
            result.Error = "The AI connection was deleted.";
            return result;
        }

        var started = Stopwatch.GetTimestamp();

        try
        {
            var request = new AiCompletionRequest
            {
                Model = string.IsNullOrWhiteSpace(variant.Model) ? null : variant.Model.Trim(),
                SystemPrompt = string.IsNullOrWhiteSpace(variant.SystemPrompt) ? null : masking.Mask(variant.SystemPrompt),
                Prompt = masking.Mask(prompt),
                MaxTokens = variant.MaxTokens
            };

            var completion = await client.CompleteAsync(connection, request, Context(run, "eval"), cancellationToken);

            result.DurationMs = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            result.Output = Storable(masking.Mask(completion.Text));
            result.Model = AiUsageRecorder.Limit(completion.Model ?? request.Model ?? connection.DefaultModel, 200);
            result.InputTokens = AiCost.Plausible(completion.InputTokens);
            result.OutputTokens = AiCost.Plausible(completion.OutputTokens);
            result.Cost = AiCost.Calculate(result.InputTokens, result.OutputTokens, connection.InputPricePerMillion, connection.OutputPricePerMillion);
        }
        catch (Exception ex) when (IsCallError(ex, cancellationToken))
        {
            result.Error = ErrorText(ex, masking);
            return result;
        }

        foreach (var metric in run.Metrics)
            result.Scores.Add(metric.Type == AiEvalMetricType.Judge ? await JudgeAsync(run, metric, item, result.Output, connections, masking, cancellationToken) : AiEvalMetrics.Score(metric, item, result.Output));

        result.Passed = result.Scores.TrueForAll(s => s.Passed);

        if (result.Output?.Length > MaxStoredOutput)
            result.Output = $"{result.Output[..MaxStoredOutput]}\n[cut off: {result.Output.Length - MaxStoredOutput} more characters]";

        return result;
    }

    private async Task<AiEvalScore> JudgeAsync(AiEvalRun run, AiEvalMetric metric, AiEvalCase item, string output, Dictionary<Guid, AiConnection> connections, ProjectSecretMasking masking, CancellationToken cancellationToken)
    {
        if (metric.ConnectionId is not { } id || !connections.TryGetValue(id, out var connection))
            return new AiEvalScore { Detail = "The AI connection of the judge was deleted." };

        var question = AiEvalMetrics.JudgePrompt(metric, item, output);

        try
        {
            var completion = await client.CompleteAsync(connection, new AiCompletionRequest
            {
                Model = string.IsNullOrWhiteSpace(metric.Model) ? null : metric.Model.Trim(),
                SystemPrompt = masking.Mask(question.Instructions),
                Prompt = masking.Mask(question.Prompt),
                MaxTokens = _judgeMaxTokens
            }, Context(run, "eval-judge"), cancellationToken);

            var score = AiEvalMetrics.ReadJudge(metric, completion.Text);

            score.Detail = Storable(masking.Mask(score.Detail));

            return score;
        }
        catch (Exception ex) when (IsCallError(ex, cancellationToken))
        {
            return new AiEvalScore { Detail = ErrorText(ex, masking) };
        }
    }

    private static AiCallContext Context(AiEvalRun run, string operation) => new() { Source = AiUsageSource.Eval, Operation = operation, UserName = run.CreatedBy };

    // A budget ends the run, and a cancelled run ends the call; anything else is the result of the call.
    private static bool IsCallError(Exception exception, CancellationToken cancellationToken)
        => exception is not AiBudgetException && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested);

    // Some providers repeat the key in their error.
    private static string ErrorText(Exception exception, ProjectSecretMasking masking)
        => exception is AiProviderException or SecretResolutionException ? Storable(masking.Mask(exception.Message)) : $"The provider could not be called ({exception.GetType().Name}).";

    // Postgres text cannot hold the null character.
    private static string Storable(string text) => text?.Replace("\0", string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// Keeps the run held, and stops the work when it was cancelled, deleted or taken over.
    /// </summary>
    private async Task RenewAsync(Guid runId, Guid holder, CancellationTokenSource lost, CancellationToken ended)
    {
        var heldAt = Stopwatch.GetTimestamp();

        try
        {
            while (true)
            {
                await Task.Delay(_renewInterval, ended);

                var asked = Stopwatch.GetTimestamp();

                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();

                    var renewed = await Runs(Db(scope)).Where(r => r.Id == runId && r.HeldBy == holder && r.Status == AiEvalRunStatus.Running && r.HeldUntil > DateTime.UtcNow)
                                                       .ExecuteUpdateAsync(s => s.SetProperty(r => r.HeldUntil, r => DateTime.UtcNow.AddSeconds(_holdSeconds)), ended);

                    if (renewed == 0)
                        break;

                    heldAt = asked;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && Stopwatch.GetElapsedTime(heldAt) + _renewInterval < TimeSpan.FromSeconds(_holdSeconds))
                {
                    _logger.Warning(ex, "An evaluation run could not be renewed, trying again");
                }
            }
        }
        catch (OperationCanceledException) when (ended.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "An evaluation run could not be renewed");
        }

        await lost.CancelAsync();
    }

    private static MilvaionDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

    // Runs of every project.
    private static IQueryable<AiEvalRun> Runs(MilvaionDbContext db) => db.AiEvalRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]);

    private static IQueryable<AiEvalResult> Results(MilvaionDbContext db) => db.AiEvalResults.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]);
}
