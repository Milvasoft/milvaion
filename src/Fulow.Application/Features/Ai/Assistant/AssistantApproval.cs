using Fulow.Application.Interfaces.Ai;

namespace Fulow.Application.Features.Ai.Assistant;

/// <summary>
/// Which changes the assistant asks the user about before running them. The user picks it in the panel and it comes with
/// every request; nothing in the conversation has a say in it.
/// </summary>
public static class AssistantApproval
{
    /// <summary>Every change waits for the user. The default.</summary>
    public const string Ask = "ask";

    /// <summary>Changes run at once; deleting and other changes that cannot be undone still wait for the user.</summary>
    public const string Auto = "auto";

    /// <summary>Every change runs at once.</summary>
    public const string All = "all";

    /// <summary>The mode, or <see cref="Ask"/> for anything else.</summary>
    public static string Normalize(string mode) => mode?.Trim().ToLowerInvariant() switch
    {
        Auto => Auto,
        All => All,
        _ => Ask
    };

    /// <summary>Whether a call of the tool waits for the user in this mode. Read-only tools never wait.</summary>
    public static bool Asks(string mode, AssistantTool tool) => !tool.IsReadOnly && Normalize(mode) switch
    {
        All => false,
        Auto => tool.IsDestructive,
        _ => true
    };
}
