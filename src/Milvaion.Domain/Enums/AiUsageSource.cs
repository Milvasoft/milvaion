namespace Milvaion.Domain.Enums;

/// <summary>
/// What made an AI call.
/// </summary>
public enum AiUsageSource
{
    /// <summary>The AI worker, for a job.</summary>
    Worker = 0,

    /// <summary>The API, because a user asked for it.</summary>
    Assistant = 1,

    /// <summary>An agent step of a workflow.</summary>
    Agent = 2,

    /// <summary>An evaluation run.</summary>
    Eval = 3,

    /// <summary>Embedding the documents and searches of a knowledge base.</summary>
    Knowledge = 4
}
