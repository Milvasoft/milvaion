using Fulow.Domain;
using System.Threading.Channels;

namespace Fulow.Application.Features.Ai.Agent;

/// <summary>An event the background agent may investigate.</summary>
/// <param name="ProjectId">The project.</param>
/// <param name="Event">What happened.</param>
/// <param name="Fingerprint">The problem: the same fingerprint within a watch's cooldown adds to the open task.</param>
/// <param name="Subject">One line for people.</param>
/// <param name="Details">What the event said.</param>
/// <param name="RunIds">For ended workflow runs: their ids; the failed ones become events.</param>
public sealed record BackgroundAgentEvent(int ProjectId, AgentEventType Event, string Fingerprint, string Subject, string Details, IReadOnlyList<Guid> RunIds = null);

/// <summary>
/// Where the platform reports what the background agent watches for. Raising never blocks and never fails the caller: the
/// queue is bounded, and when it is full the oldest event is dropped.
/// </summary>
public sealed class BackgroundAgentEvents
{
    private readonly Channel<BackgroundAgentEvent> _channel = Channel.CreateBounded<BackgroundAgentEvent>(new BoundedChannelOptions(1_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>The events, for the agent.</summary>
    public ChannelReader<BackgroundAgentEvent> Reader => _channel.Reader;

    /// <summary>Reports an event.</summary>
    public void Raise(int projectId, AgentEventType type, string fingerprint, string subject, string details)
        => _channel.Writer.TryWrite(new BackgroundAgentEvent(projectId, type, Cut(fingerprint, 300), Cut(subject, 300), Cut(details, 8_000)));

    /// <summary>Reports workflow runs that ended; the agent looks up which of them failed.</summary>
    public void RunsEnded(IEnumerable<Guid> runIds)
    {
        var ids = runIds?.Distinct().ToList() ?? [];

        if (ids.Count > 0)
            _channel.Writer.TryWrite(new BackgroundAgentEvent(0, AgentEventType.WorkflowRunFailed, null, null, null, ids));
    }

    private static string Cut(string text, int length) => text == null || text.Length <= length ? text : text[..length];
}
