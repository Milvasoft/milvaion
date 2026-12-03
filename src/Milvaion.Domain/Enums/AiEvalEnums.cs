namespace Milvaion.Domain.Enums;

/// <summary>
/// State of an evaluation run.
/// </summary>
public enum AiEvalRunStatus
{
    /// <summary>Waits for an API instance.</summary>
    Queued = 0,

    /// <summary>Is running.</summary>
    Running = 1,

    /// <summary>Every variant answered every case.</summary>
    Completed = 2,

    /// <summary>Stopped early, for example by a budget.</summary>
    Failed = 3,

    /// <summary>Was cancelled.</summary>
    Cancelled = 4
}

/// <summary>
/// How an answer is judged.
/// </summary>
public enum AiEvalMetricType
{
    /// <summary>The answer contains a text.</summary>
    Contains = 0,

    /// <summary>The answer matches a regular expression.</summary>
    Regex = 1,

    /// <summary>The length of the answer is within limits.</summary>
    Length = 2,

    /// <summary>The answer is JSON that fits a schema.</summary>
    Schema = 3,

    /// <summary>Another model rates the answer.</summary>
    Judge = 4
}
