using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.KeyValue;
using Milvaion.Application.Workflows;
using Milvaion.Application.Workflows.Expressions;

namespace Milvaion.Infrastructure.Services.KeyValue;

/// <summary>
/// What the workflow engine needs of the key/value store: the values that <c>kv()</c> in the expressions of a pass reads,
/// and running KV nodes.
/// </summary>
public static class WorkflowKvSupport
{
    /// <summary>
    /// Loads the values the steps of the runs read with <c>kv()</c>, by project. Projects whose steps read none are left out.
    /// </summary>
    public static async Task<Dictionary<int, Func<string, string, string>>> LoadAsync(IServiceProvider services,
                                                                                    IEnumerable<(int ProjectId, IEnumerable<WorkflowStepDefinition> Steps)> runs,
                                                                                    CancellationToken cancellationToken)
    {
        var keysByProject = new Dictionary<int, HashSet<(string, string)>>();

        foreach (var (projectId, steps) in runs)
        {
            foreach (var step in steps ?? [])
            {
                foreach (var keys in Keys(step))
                {
                    if (!keysByProject.TryGetValue(projectId, out var set))
                        keysByProject[projectId] = set = [];

                    set.Add(keys);
                }
            }
        }

        var lookups = new Dictionary<int, Func<string, string, string>>();

        if (keysByProject.Count == 0)
            return lookups;

        var repository = services.GetRequiredService<IKvRepository>();
        var now = DateTime.UtcNow;

        foreach (var (projectId, keys) in keysByProject)
        {
            var values = await repository.GetValuesAsync(projectId, keys, now, cancellationToken);

            lookups[projectId] = (ns, key) => values.GetValueOrDefault(KvExpressions.Name(ns, key));
        }

        return lookups;
    }

    /// <summary>
    /// Makes <c>kv()</c> read the values of a project until disposed; does nothing when there are none.
    /// </summary>
    public static IDisposable Use(Dictionary<int, Func<string, string, string>> lookups, int projectId)
        => KvExpressions.Use(lookups.GetValueOrDefault(projectId) ?? ((_, _) => null));

    /// <summary>
    /// Runs the request of a KV node that starts.
    /// </summary>
    public static Task<WorkflowNodeOutcome> ExecuteAsync(IServiceProvider services, int projectId, string request, string updatedBy, DateTime at, CancellationToken cancellationToken)
        => WorkflowKvNodes.ExecuteAsync(services.GetRequiredService<IKvStore>(), projectId, WorkflowKvNodes.Read(request), updatedBy, at, cancellationToken);

    private static IEnumerable<(string, string)> Keys(WorkflowStepDefinition step)
    {
        foreach (var node in new System.Text.Json.Nodes.JsonNode[] { step.Config, step.Input })
        {
            // Most steps read nothing from the store; parsing only those that mention it keeps the pass cheap.
            if (node == null || !node.ToJsonString().Contains("kv(", StringComparison.Ordinal))
                continue;

            List<(string Path, ExpressionTemplate Template)> templates;

            try
            {
                templates = WorkflowTemplates.Find(node, "Config");
            }
            catch (FormatException)
            {
                continue;
            }

            foreach (var (_, template) in templates)
                foreach (var key in KvExpressions.Keys(template))
                    yield return key;
        }
    }
}
