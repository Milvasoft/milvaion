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

    /// <summary>
    /// A form anyone with its link fills in; the answers are the input of the run.
    /// </summary>
    Form = 6,

    /// <summary>
    /// A chat anyone with its link, or a site that embeds it, talks to; every message starts a run and its answer is the reply.
    /// </summary>
    Chat = 7,

    /// <summary>
    /// An HTTP endpoint of the project, with its own method and path: the request is the input of the run and its result the response.
    /// </summary>
    Endpoint = 8,

    /// <summary>
    /// A row of a database table was inserted, updated or deleted: read from the change stream of the database
    /// (PostgreSQL logical replication).
    /// </summary>
    Database = 9,

    /// <summary>
    /// A message arrived on a WebSocket of another service that the trigger stays connected to.
    /// </summary>
    WebSocket = 10,
}
