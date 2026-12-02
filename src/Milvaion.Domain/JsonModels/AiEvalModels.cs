using Milvaion.Domain.Enums;

namespace Milvaion.Domain.JsonModels;

/// <summary>
/// One case of a dataset.
/// </summary>
public class AiEvalCase
{
    /// <summary>Name of the case.</summary>
    public string Name { get; set; }

    /// <summary>Put into the prompt in place of <c>{{input}}</c>.</summary>
    public string Input { get; set; }

    /// <summary>What the answer should be or contain. Used by the metrics that ask for it.</summary>
    public string Expected { get; set; }
}

/// <summary>
/// How an answer is judged.
/// </summary>
public class AiEvalMetric
{
    /// <summary>What is checked.</summary>
    public AiEvalMetricType Type { get; set; }

    /// <summary>The text, the pattern, the JSON Schema or the criteria of the judge. Contains without one uses the expected text of the case.</summary>
    public string Value { get; set; }

    /// <summary>Ignores upper and lower case in Contains and Regex.</summary>
    public bool IgnoreCase { get; set; }

    /// <summary>Shortest length, or the lowest rating (1 to 5) that passes.</summary>
    public int? Min { get; set; }

    /// <summary>Longest length.</summary>
    public int? Max { get; set; }

    /// <summary>Connection of the judge.</summary>
    public Guid? ConnectionId { get; set; }

    /// <summary>Model of the judge; the default model of the connection when empty.</summary>
    public string Model { get; set; }
}

/// <summary>
/// A prompt with a model.
/// </summary>
public class AiEvalVariant
{
    /// <summary>Name of the variant.</summary>
    public string Name { get; set; }

    /// <summary>Connection to use.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>Model; the default model of the connection when empty.</summary>
    public string Model { get; set; }

    /// <summary>System prompt.</summary>
    public string SystemPrompt { get; set; }

    /// <summary>Prompt with <c>{{input}}</c> where the input of the case goes.</summary>
    public string Prompt { get; set; }

    /// <summary>Output tokens at most.</summary>
    public int MaxTokens { get; set; } = 2048;
}

/// <summary>
/// How a metric judged an answer.
/// </summary>
public class AiEvalScore
{
    /// <summary>Whether it passed.</summary>
    public bool Passed { get; set; }

    /// <summary>Rating of the judge, 1 to 5.</summary>
    public int? Rating { get; set; }

    /// <summary>Why.</summary>
    public string Detail { get; set; }
}
