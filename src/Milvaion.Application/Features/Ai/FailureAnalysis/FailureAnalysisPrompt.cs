namespace Milvaion.Application.Features.Ai.FailureAnalysis;

/// <summary>
/// What an analysis asks.
/// </summary>
public static class FailureAnalysisPrompt
{
    private const string _task = """
        You help an operator find out why a job execution failed. Answer with the most likely cause, the evidence for it (quoting short pieces of the data) and what the operator should check or change. If the data does not show the cause, say so instead of guessing.
        """;

    /// <summary>
    /// Builds the text from masked sections.
    /// </summary>
    public static UntrustedDataPrompt Build(IReadOnlyList<(string Name, string Text, int MaxLength, bool KeepEnd)> sections) => UntrustedDataPrompt.Build(_task, "Why did this execution fail?", sections);
}
