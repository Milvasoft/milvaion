namespace Fulow.Application.Dtos.AiFailureAnalysisDtos;

/// <summary>
/// What an analysis of a failed execution would send, word for word.
/// </summary>
public class AiFailureAnalysisPreviewDto
{
    /// <summary>Instructions to the model.</summary>
    public string SystemPrompt { get; set; }

    /// <summary>The message, with the execution's data in it.</summary>
    public string Prompt { get; set; }

    /// <summary>Identifies this text. The analysis is refused when the text is no longer the same.</summary>
    public string Hash { get; set; }

    /// <summary>Whether parts of the data were left out because they are too long.</summary>
    public bool Truncated { get; set; }

    /// <summary>The connections that can be picked.</summary>
    public List<AiConnectionOptionDto> Connections { get; set; }
}

/// <summary>
/// What a summary would send, with the time range it covers.
/// </summary>
public class AiSummaryPreviewDto : AiFailureAnalysisPreviewDto
{
    /// <summary>Start of the logs (UTC). Send it back with the summary.</summary>
    public DateTime Since { get; set; }

    /// <summary>End of the logs (UTC). Send it back with the summary.</summary>
    public DateTime Until { get; set; }
}

/// <summary>
/// A connection that can be picked.
/// </summary>
public class AiConnectionOptionDto
{
    /// <summary>Id of the connection.</summary>
    public Guid Id { get; set; }

    /// <summary>Name of the connection.</summary>
    public string Name { get; set; }

    /// <summary>Which API it talks to.</summary>
    public AiConnectionProvider Provider { get; set; }

    /// <summary>The model that will answer.</summary>
    public string DefaultModel { get; set; }

    /// <summary>Whether it is the project's default connection. It comes first in the list.</summary>
    public bool IsDefault { get; set; }
}

/// <summary>
/// The analysis. The text comes from a model that read untrusted data: show it as plain text only.
/// </summary>
public class AiFailureAnalysisDto
{
    /// <summary>The answer.</summary>
    public string Text { get; set; }

    /// <summary>Model that answered.</summary>
    public string Model { get; set; }

    /// <summary>Whether the answer was cut off at the token limit.</summary>
    public bool CutOff { get; set; }

    /// <summary>Input tokens used.</summary>
    public long? InputTokens { get; set; }

    /// <summary>Output tokens used.</summary>
    public long? OutputTokens { get; set; }
}
