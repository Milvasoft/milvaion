namespace Milvaion.Domain.Enums;

/// <summary>
/// How Milvaion signs in to a Git repository.
/// </summary>
public enum GitAuthKind : byte
{
    /// <summary>A public repository.</summary>
    None,

    /// <summary>A personal access token over HTTPS.</summary>
    Token,

    /// <summary>A private SSH key.</summary>
    SshKey,
}

/// <summary>
/// What a pull does with an item changed both in the repository and in Milvaion since the last sync.
/// </summary>
public enum GitConflictPolicy : byte
{
    /// <summary>Nothing is decided: the item is listed as a conflict and changes only when it is chosen explicitly.</summary>
    Manual,

    /// <summary>The repository wins: the item is updated from its file.</summary>
    RepositoryWins,

    /// <summary>Milvaion wins: the item is left as it is and goes to the repository with the next push.</summary>
    MilvaionWins,
}
