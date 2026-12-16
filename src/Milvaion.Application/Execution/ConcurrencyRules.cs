using Milvaion.Application.Workflows.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Milvaion.Application.Execution;

/// <summary>
/// What the execution gate does with a run that is about to be sent to a worker.
/// </summary>
public enum GateVerdict
{
    /// <summary>
    /// Send it now.
    /// </summary>
    Admit,

    /// <summary>
    /// Keep it Queued and send it when a slot or a rate limit window frees.
    /// </summary>
    Hold,

    /// <summary>
    /// Do not send it; it ends as Skipped.
    /// </summary>
    Skip,

    /// <summary>
    /// Do not send it; it ends as Cancelled.
    /// </summary>
    Cancel,

    /// <summary>
    /// Send it now and cancel the oldest active runs of the same scope.
    /// </summary>
    AdmitAndCancelOldest,
}

/// <summary>
/// Key-based concurrency: which runs count together and what happens when they are full.
/// </summary>
/// <remarks>
/// A run counts against a <em>scope</em> (its job or workflow and the value of the concurrency key) and optionally a
/// shared <em>group</em> of the project. Jobs that set none of the new options keep the old Skip/Queue behaviour and are
/// never looked at by the gate, see <see cref="UsesGate"/>.
/// </remarks>
public static class ConcurrencyRules
{
    /// <summary>
    /// Longest scope kept as it is; longer ones are hashed.
    /// </summary>
    public const int MaxScopeLength = 500;

    /// <summary>
    /// Key value of a run whose key expression could not be evaluated. Such runs share one scope, so they still count.
    /// </summary>
    public const string KeyErrorValue = "#key-error";

    /// <summary>
    /// Whether a job needs the execution gate: it has a concurrency key, a run limit, a group, a rate limit or one of the
    /// new policies. A job without any of them is published exactly as before.
    /// </summary>
    public static bool UsesGate(ScheduledJob job)
        => job != null && (UsesConcurrencyGate(job) || job.RateLimits is { Count: > 0 });

    /// <summary>
    /// Whether the concurrency part of the gate applies to the job.
    /// </summary>
    public static bool UsesConcurrencyGate(ScheduledJob job)
        => job != null && (!string.IsNullOrWhiteSpace(job.ConcurrencyKey)
                           || job.MaxConcurrentRuns.HasValue
                           || !string.IsNullOrWhiteSpace(job.ConcurrencyGroup)
                           || job.ConcurrentExecutionPolicy is ConcurrentExecutionPolicy.GroupRoundRobin
                                                            or ConcurrentExecutionPolicy.CancelInProgress
                                                            or ConcurrentExecutionPolicy.CancelNewest);

    /// <summary>
    /// Evaluates a concurrency key expression against the input of a run.
    /// </summary>
    /// <param name="expression">The expression, for example <c>{{ input.customerId }}</c>. A text without <c>{{</c> is a fixed key.</param>
    /// <param name="input">The run's input as JSON (job data, or the workflow run input). Null or invalid JSON reads as an empty object.</param>
    /// <returns>The key value; null when there is no expression; <see cref="KeyErrorValue"/> when it cannot be evaluated.</returns>
    public static string EvaluateKey(string expression, string input)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return null;

        try
        {
            var template = ExpressionTemplate.Parse(expression);

            if (!template.HasExpressions)
                return expression.Trim();

            using var context = JsonDocument.Parse($"{{\"input\":{NormalizeInput(input)}}}");

            var value = template.Evaluate(context.RootElement);

            return value switch
            {
                null => string.Empty,
                System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var text) => text,
                _ => value.ToJsonString(),
            };
        }
        catch (Exception)
        {
            return KeyErrorValue;
        }
    }

    /// <summary>
    /// Checks a key expression when it is saved.
    /// </summary>
    /// <returns>Null when it is valid, otherwise why not.</returns>
    public static string ValidateKeyExpression(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return null;

        try
        {
            ExpressionTemplate.Parse(expression);
            return null;
        }
        catch (ExpressionException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// The scope of a run of a job or workflow: its id and the key value.
    /// </summary>
    public static string Scope(Guid ownerId, string keyValue)
    {
        var scope = keyValue is null ? ownerId.ToString("N") : $"{ownerId:N}:{keyValue}";

        return scope.Length <= MaxScopeLength ? scope : $"{ownerId:N}#{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyValue)))}";
    }

    /// <summary>
    /// The stored form of a shared group of a project.
    /// </summary>
    public static string GroupScope(int projectId, string groupName)
        => string.IsNullOrWhiteSpace(groupName) ? null : $"{projectId}:{groupName.Trim().ToLowerInvariant()}";

    /// <summary>
    /// Decides one run.
    /// </summary>
    /// <param name="policy">The job's policy.</param>
    /// <param name="activeInScope">Runs of the scope that are sent or running, this one left out.</param>
    /// <param name="scopeLimit">Runs one scope may have active at once.</param>
    /// <param name="activeInGroup">Runs of the group that are active, this one left out. Ignored without a group limit.</param>
    /// <param name="groupLimit">Limit of the group; null for no group.</param>
    /// <param name="waitingAhead">Whether older runs of the scope or the group are already waiting: a new run does not jump the queue.</param>
    public static GateVerdict Decide(ConcurrentExecutionPolicy policy, int activeInScope, int scopeLimit, int activeInGroup, int? groupLimit, bool waitingAhead)
    {
        var scopeFull = activeInScope >= Math.Max(1, scopeLimit);
        var groupFull = groupLimit is int limit && activeInGroup >= Math.Max(0, limit);

        if (!scopeFull && !groupFull && !waitingAhead)
            return GateVerdict.Admit;

        return policy switch
        {
            ConcurrentExecutionPolicy.Skip => GateVerdict.Skip,
            ConcurrentExecutionPolicy.CancelNewest => GateVerdict.Cancel,
            // Cancelling runs of its own scope cannot make room in a group that is full with other scopes.
            ConcurrentExecutionPolicy.CancelInProgress => groupFull && !scopeFull ? GateVerdict.Hold : GateVerdict.AdmitAndCancelOldest,
            _ => GateVerdict.Hold,
        };
    }

    /// <summary>
    /// The order waiting runs are looked at: oldest first, except that runs of a <see cref="ConcurrentExecutionPolicy.GroupRoundRobin"/>
    /// job take turns between their keys - the first waiting run of every key, then the second of every key, and so on.
    /// </summary>
    public static List<T> ReleaseOrder<T>(IEnumerable<T> waiting, Func<T, string> scopeOf, Func<T, DateTime> createdAt, Func<T, bool> roundRobin)
    {
        var list = waiting.ToList();
        var fifo = list.Where(w => !roundRobin(w)).OrderBy(createdAt).ToList();

        var turns = list.Where(roundRobin)
                        .GroupBy(scopeOf)
                        .SelectMany(g => g.OrderBy(createdAt).Select((w, rank) => (Item: w, Rank: rank)))
                        .OrderBy(x => x.Rank)
                        .ThenBy(x => createdAt(x.Item))
                        .Select(x => x.Item)
                        .ToList();

        if (turns.Count == 0)
            return fifo;

        if (fifo.Count == 0)
            return turns;

        // Two queues: the older head goes first, so neither kind waits behind the other for long.
        var result = new List<T>(list.Count);
        int i = 0, j = 0;

        while (i < fifo.Count || j < turns.Count)
        {
            if (j >= turns.Count || (i < fifo.Count && createdAt(fifo[i]) <= createdAt(turns[j])))
                result.Add(fifo[i++]);
            else
                result.Add(turns[j++]);
        }

        return result;
    }

    private static string NormalizeInput(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return "{}";

        try
        {
            using var _ = JsonDocument.Parse(input);
            return input;
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(input);
        }
    }
}
