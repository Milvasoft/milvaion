namespace Fulow.Application.Dtos.AiMemoryDtos;

/// <summary>
/// Something the assistant remembers.
/// </summary>
public class AiMemoryDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Whether it is for everybody in the project rather than the user alone.</summary>
    public bool ForProject { get; set; }

    /// <summary>What it is about.</summary>
    public string Topic { get; set; }

    /// <summary>What is remembered.</summary>
    public string Text { get; set; }

    /// <summary>Who saved it.</summary>
    public string SavedBy { get; set; }

    /// <summary>When it was saved (UTC).</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When it was last changed (UTC).</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>When a search last found it (UTC).</summary>
    public DateTime? LastUsedAt { get; set; }
}

/// <summary>
/// A memory to save or change.
/// </summary>
public class AiMemoryRequest
{
    /// <summary>Id of the memory to change; empty to add one.</summary>
    public Guid? Id { get; set; }

    /// <summary>Whether it is for everybody in the project. Needs AiAssistantManagement.ManageMemory.</summary>
    public bool ForProject { get; set; }

    /// <summary>What it is about.</summary>
    public string Topic { get; set; }

    /// <summary>What is remembered.</summary>
    public string Text { get; set; }
}
