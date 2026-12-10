namespace Milvaion.Domain.Enums;

/// <summary>
/// What starts the runs of a workflow trigger.
/// </summary>
public enum WorkflowTriggerKind : byte
{
    /// <summary>
    /// A POST to <c>/hooks/{token}</c>.
    /// </summary>
    Webhook = 0,

    /// <summary>
    /// A job or another workflow ended in one of the chosen states.
    /// </summary>
    Flow = 1,

    /// <summary>
    /// An HTTP request, or a job (a SQL query, for example), run every few seconds whose answer meets a condition.
    /// </summary>
    Polling = 2,

    /// <summary>
    /// A mail arrived in an IMAP folder.
    /// </summary>
    Email = 3,

    /// <summary>
    /// A message arrived in a queue or topic of a message broker.
    /// </summary>
    Queue = 4,

    /// <summary>
    /// A file arrived on an SFTP server or in an S3 compatible bucket.
    /// </summary>
    File = 5,
}
