using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Interfaces.Ai;

namespace Milvaion.Infrastructure.Services.Ai.Agents;

/// <summary>
/// Used until the workflow engine registers its own.
/// </summary>
public class NoAgentWork : IAgentWork
{
    /// <inheritdoc/>
    public Task<AgentWorkDescription> DescribeAsync(AgentToolKind kind, Guid id, int projectId, CancellationToken cancellationToken = default) => Task.FromResult<AgentWorkDescription>(null);

    /// <inheritdoc/>
    public Task<AgentWorkState> StartAsync(AgentWorkRequest request, CancellationToken cancellationToken = default) => Task.FromResult(new AgentWorkState(true, true, "Agents cannot start jobs and workflows on this server."));

    /// <inheritdoc/>
    public Task<AgentWorkState> GetAsync(Guid key, int projectId, CancellationToken cancellationToken = default) => Task.FromResult<AgentWorkState>(null);
}
