using Milvaion.Ai;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Milvaion.Tests.Shared;

/// <summary>
/// An <see cref="IAiClient"/> that never leaves the process. Linked into the test projects, so no test calls a real provider.
/// </summary>
public sealed class FakeAiClient : IAiClient
{
    /// <summary>One call made to the client.</summary>
    public sealed record Call(AiProviderConfig Connection, AiCompletionRequest Request);

    /// <summary>Every call, oldest first.</summary>
    public ConcurrentQueue<Call> Calls { get; } = new();

    /// <summary>Builds the answer. Throw <see cref="AiProviderException"/> to simulate a provider error.</summary>
    public Func<AiProviderConfig, AiCompletionRequest, AiCompletion> Answer { get; set; } = (connection, request) => new AiCompletion
    {
        Text = "fake answer",
        Model = string.IsNullOrWhiteSpace(request.Model) ? connection.DefaultModel : request.Model,
        StopReason = "end",
        InputTokens = 3,
        OutputTokens = 2
    };

    public Task<AiCompletion> CompleteAsync(AiProviderConfig connection, AiCompletionRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Enqueue(new Call(connection, request));

        return Task.FromResult(Answer(connection, request));
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiProviderConfig connection, AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var completion = await CompleteAsync(connection, request, cancellationToken);

        foreach (var word in (completion.Text ?? string.Empty).Split(' '))
        {
            cancellationToken.ThrowIfCancellationRequested();

            yield return new AiStreamEvent { Text = word };
        }

        yield return new AiStreamEvent { Completion = completion };
    }
}
