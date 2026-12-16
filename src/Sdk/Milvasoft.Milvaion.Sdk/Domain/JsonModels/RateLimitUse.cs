namespace Milvasoft.Milvaion.Sdk.Domain.JsonModels;

/// <summary>
/// A rate limit a job (or a workflow step) spends from each time it is sent to a worker.
/// </summary>
public class RateLimitUse
{
    /// <summary>
    /// Name of the project's rate limit, for example <c>stripe-api</c>.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Expression that picks the counter of a key-based limit, for example <c>{{ input.userId }}</c>. Null spends from
    /// the limit's single counter.
    /// </summary>
    public string Key { get; set; }

    /// <summary>
    /// Units one run spends. At least 1.
    /// </summary>
    public int Units { get; set; } = 1;
}
