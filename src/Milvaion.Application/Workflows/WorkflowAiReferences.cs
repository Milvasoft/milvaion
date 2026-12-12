using Milvaion.Application.Features.Ai.Agents;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// The AI connections and knowledge bases that agent and knowledge nodes name. A name that the project does not have
/// would only fail when the node runs, so the workflow is not saved with it.
/// </summary>
public static class WorkflowAiReferences
{
    /// <summary>
    /// What the steps refer to, by step: connection names (lower case, as they are stored) and knowledge base names or ids.
    /// A knowledge base written as an expression is decided when the node runs and is left out.
    /// </summary>
    public static IReadOnlyList<WorkflowAiReference> Collect(IEnumerable<WorkflowStepDefinition> steps)
    {
        var references = new List<WorkflowAiReference>();

        foreach (var step in steps ?? [])
        {
            if (step.Disabled)
                continue;

            switch (step.NodeType)
            {
                case WorkflowNodeType.Agent when WorkflowAgents.TryReadConfig(step.Config) is { } agent:
                    if (!string.IsNullOrWhiteSpace(agent.Connection))
                        references.Add(new(step.StepName, WorkflowAiReferenceKind.Connection, agent.Connection.Trim().ToLowerInvariant(), null));

                    foreach (var tool in (agent.Tools ?? []).Where(t => t?.Kind == AgentToolKind.KnowledgeBase && !string.IsNullOrWhiteSpace(t.KnowledgeBase)))
                        references.Add(new(step.StepName, WorkflowAiReferenceKind.KnowledgeBase, tool.KnowledgeBase.Trim(), tool.Name));

                    break;

                case WorkflowNodeType.Knowledge when FixedBaseName(step.Config) is { } name:
                    references.Add(new(step.StepName, WorkflowAiReferenceKind.KnowledgeBase, name, null));
                    break;
            }
        }

        return references;
    }

    // The knowledge base of a knowledge node, unless an expression gives it when the node runs.
    private static string FixedBaseName(JsonObject config)
        => config is not null && config["knowledgeBase"] is JsonValue value && value.TryGetValue(out string name)
           && !string.IsNullOrWhiteSpace(name) && !name.Contains("{{", StringComparison.Ordinal) ? name.Trim() : null;

    /// <summary>
    /// Why the workflow cannot be saved, or null when every connection and knowledge base it names exists.
    /// </summary>
    /// <param name="steps">The steps that are saved.</param>
    /// <param name="connectionRepository">The AI connections of the project.</param>
    /// <param name="knowledgeBaseRepository">The knowledge bases of the project.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<string> FindMissingAsync(IEnumerable<WorkflowStepDefinition> steps,
                                                      IMilvaionRepositoryBase<AiConnection> connectionRepository,
                                                      IMilvaionRepositoryBase<KnowledgeBase> knowledgeBaseRepository,
                                                      CancellationToken cancellationToken)
    {
        var references = Collect(steps);

        if (references.Count == 0)
            return null;

        var problems = new List<string>();

        var connectionNames = references.Where(r => r.Kind == WorkflowAiReferenceKind.Connection).Select(r => r.Name).Distinct().ToList();

        if (connectionNames.Count > 0)
        {
            var found = (await connectionRepository.GetAllAsync(c => connectionNames.Contains(c.Name),
                                                                projection: c => new AiConnection { Id = c.Id, Name = c.Name },
                                                                cancellationToken: cancellationToken)).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

            problems.AddRange(references.Where(r => r.Kind == WorkflowAiReferenceKind.Connection && !found.Contains(r.Name))
                                        .Select(r => $"Step '{r.StepName}': The project has no AI connection '{r.Name}'. Add it under AI connections, or choose another."));
        }

        var baseReferences = references.Where(r => r.Kind == WorkflowAiReferenceKind.KnowledgeBase).ToList();

        if (baseReferences.Count > 0)
        {
            var bases = await knowledgeBaseRepository.GetAllAsync(projection: b => new KnowledgeBase { Id = b.Id, Name = b.Name }, cancellationToken: cancellationToken);
            var ids = bases.Select(b => b.Id).ToHashSet();
            var names = bases.Select(b => b.Name.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

            problems.AddRange(baseReferences.Where(r => Guid.TryParse(r.Name, out var id) ? !ids.Contains(id) : !names.Contains(r.Name.ToLowerInvariant()))
                                            .Select(r => r.Tool == null
                                                ? $"Step '{r.StepName}': The project has no knowledge base '{r.Name}'."
                                                : $"Step '{r.StepName}', tool '{r.Tool}': The project has no knowledge base '{r.Name}'."));
        }

        return problems.Count == 0 ? null : string.Join(' ', problems.Distinct());
    }
}

/// <summary>
/// What a <see cref="WorkflowAiReference"/> names.
/// </summary>
public enum WorkflowAiReferenceKind
{
    /// <summary>An AI connection.</summary>
    Connection,

    /// <summary>A knowledge base.</summary>
    KnowledgeBase
}

/// <summary>
/// An AI connection or knowledge base that a step names.
/// </summary>
/// <param name="StepName">The step.</param>
/// <param name="Kind">What it names.</param>
/// <param name="Name">The name; an id for a knowledge base given by its id.</param>
/// <param name="Tool">The agent tool that names a knowledge base, or null.</param>
public sealed record WorkflowAiReference(string StepName, WorkflowAiReferenceKind Kind, string Name, string Tool);
