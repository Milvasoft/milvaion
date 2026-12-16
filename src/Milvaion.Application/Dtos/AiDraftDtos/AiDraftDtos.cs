using Milvaion.Application.Dtos.AiFailureAnalysisDtos;

namespace Milvaion.Application.Dtos.AiDraftDtos;

/// <summary>
/// What a draft would send, word for word, and the connections that can be picked.
/// </summary>
public class AiDraftPreviewDto : AiFailureAnalysisPreviewDto;

/// <summary>
/// A draft. Nothing is applied: the user sees the draft, its problems and what it changes, and decides. The explanation
/// comes from a model: show it as plain text only.
/// </summary>
public class AiDraftDto
{
    /// <summary>What the model says the draft does.</summary>
    public string Explanation { get; set; }

    /// <summary>The draft: YAML of a workflow (milvaion/v1), or JSON of a form or an app page. Null when the answer had none.</summary>
    public string Content { get; set; }

    /// <summary>What the validators found. A draft with problems is shown but cannot be applied.</summary>
    public List<string> Errors { get; set; } = [];

    /// <summary>Model that answered.</summary>
    public string Model { get; set; }

    /// <summary>Whether the answer was cut off at the token limit.</summary>
    public bool CutOff { get; set; }

    /// <summary>Input tokens used.</summary>
    public long? InputTokens { get; set; }

    /// <summary>Output tokens used.</summary>
    public long? OutputTokens { get; set; }
}
