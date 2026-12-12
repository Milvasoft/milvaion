using Milvasoft.Milvaion.Sdk.Domain.Enums;

namespace Milvaion.Infrastructure.Services.Workflows;

/// <summary>
/// The fast path of nodes the engine hands to a service of its own (agents and knowledge nodes): when the engine of this
/// instance leaves such a node for its service, the service is woken at once instead of at its next poll. Services of
/// other instances still find the work when they poll.
/// </summary>
public sealed class WorkflowNodeWake
{
    private readonly SemaphoreSlim _agent = new(0, 1);
    private readonly SemaphoreSlim _knowledge = new(0, 1);

    /// <summary>
    /// Wakes the service of the node type, if it waits.
    /// </summary>
    public void Notify(WorkflowNodeType nodeType)
    {
        var gate = Gate(nodeType);

        if (gate == null)
            return;

        try
        {
            if (gate.CurrentCount == 0)
                gate.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already signalled.
        }
    }

    /// <summary>
    /// Waits until the engine leaves work for the node type, or until <paramref name="timeout"/>.
    /// </summary>
    public Task WaitAsync(WorkflowNodeType nodeType, TimeSpan timeout, CancellationToken cancellationToken)
        => Gate(nodeType) is { } gate ? gate.WaitAsync(timeout, cancellationToken) : Task.Delay(timeout, cancellationToken);

    private SemaphoreSlim Gate(WorkflowNodeType nodeType) => nodeType switch
    {
        WorkflowNodeType.Agent => _agent,
        WorkflowNodeType.Knowledge => _knowledge,
        _ => null,
    };
}
