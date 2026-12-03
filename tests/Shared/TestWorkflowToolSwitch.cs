using Milvaion.Application.Features.Ai.WorkflowTools;
using Milvasoft.Milvaion.Sdk.Domain;
using System.Collections.Concurrent;

namespace Milvaion.Tests.Shared;

/// <summary>
/// Makes workflows tools by id, until the engine reads the flag from the workflow.
/// </summary>
public sealed class TestWorkflowToolSwitch : IWorkflowToolSwitch
{
    /// <summary>Ids of the workflows that are tools.</summary>
    public ConcurrentDictionary<Guid, bool> Exposed { get; } = new();

    /// <inheritdoc/>
    public bool IsExposed(Workflow workflow) => Exposed.ContainsKey(workflow.Id);
}
