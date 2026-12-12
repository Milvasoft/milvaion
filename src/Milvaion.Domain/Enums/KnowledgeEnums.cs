namespace Milvaion.Domain.Enums;

/// <summary>
/// Where the text of a knowledge document came from.
/// </summary>
public enum KnowledgeDocumentSource
{
    /// <summary>Typed or pasted.</summary>
    Text = 0,

    /// <summary>Read from a stored file.</summary>
    File = 1,

    /// <summary>Added by a workflow.</summary>
    Workflow = 2
}

/// <summary>
/// Where processing a knowledge document got to.
/// </summary>
public enum KnowledgeDocumentStatus
{
    /// <summary>Waiting to be cut into chunks and embedded.</summary>
    Pending = 0,

    /// <summary>Being processed.</summary>
    Processing = 1,

    /// <summary>Searchable.</summary>
    Ready = 2,

    /// <summary>Processing failed; see the error.</summary>
    Failed = 3
}
