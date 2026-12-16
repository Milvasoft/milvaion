using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Worker.Durable;

/// <summary>
/// What <c>WaitForEventAsync</c> returns: the event that arrived, or that none did before the timeout.
/// </summary>
public sealed class DurableEvent
{
    internal DurableEvent(string name, bool received, string payload)
    {
        Name = name;
        Received = received;
        Payload = payload;
    }

    /// <summary>
    /// The event name waited for.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// False when the wait timed out.
    /// </summary>
    public bool Received { get; }

    /// <summary>
    /// The event's payload as JSON; null when it timed out or had none.
    /// </summary>
    public string Payload { get; }

    /// <summary>
    /// The payload read as <typeparamref name="T"/>; default when there is none.
    /// </summary>
    public T GetPayload<T>() => string.IsNullOrEmpty(Payload) ? default : JsonSerializer.Deserialize<T>(Payload, DurableRuntime.Json);
}
