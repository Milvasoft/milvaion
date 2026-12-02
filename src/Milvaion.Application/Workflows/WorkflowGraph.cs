namespace Milvaion.Application.Workflows;

/// <summary>
/// Questions about the shape of a workflow.
/// </summary>
public static class WorkflowGraph
{
    /// <summary>
    /// The closest Task steps before a step, in edge order. Other nodes have no result of their own, so they are looked
    /// through.
    /// </summary>
    public static List<Guid> GetUpstreamTasks(Guid stepId, IReadOnlyDictionary<Guid, WorkflowStepDefinition> steps, List<WorkflowEdgeDefinition> edges)
    {
        var tasks = new List<Guid>();
        var visited = new HashSet<Guid>();

        Visit(stepId);

        return tasks;

        void Visit(Guid targetId)
        {
            foreach (var edge in edges.Where(e => e.TargetStepId == targetId).OrderBy(e => e.Order))
            {
                if (!visited.Add(edge.SourceStepId) || !steps.TryGetValue(edge.SourceStepId, out var source))
                    continue;

                if (source.NodeType == WorkflowNodeType.Task)
                    tasks.Add(source.Id);
                else
                    Visit(source.Id);
            }
        }
    }
}
