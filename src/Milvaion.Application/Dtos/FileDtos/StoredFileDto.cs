using System.Linq.Expressions;

namespace Milvaion.Application.Dtos.FileDtos;

/// <summary>
/// A stored file as the dashboard shows it.
/// </summary>
public class StoredFileDto
{
    /// <summary>Id of the file.</summary>
    public Guid Id { get; set; }

    /// <summary>The file's ref, <c>milvaion://project/scope/id/name</c>.</summary>
    public string Ref { get; set; }

    /// <summary>Where the file came from: occurrences, runs or uploads.</summary>
    public string Scope { get; set; }

    /// <summary>File name.</summary>
    public string Name { get; set; }

    /// <summary>Size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>MIME type.</summary>
    public string ContentType { get; set; }

    /// <summary>SHA-256 of the content, lower-case hex, when known.</summary>
    public string Checksum { get; set; }

    /// <summary>Pending while uploading, Available once stored.</summary>
    public StoredFileStatus Status { get; set; }

    /// <summary>Job of the occurrence that wrote the file.</summary>
    public Guid? JobId { get; set; }

    /// <summary>Occurrence that wrote the file.</summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>Workflow run of the file.</summary>
    public Guid? WorkflowRunId { get; set; }

    /// <summary>Workflow step that wrote the file.</summary>
    public Guid? WorkflowStepId { get; set; }

    /// <summary>Worker instance that wrote the file.</summary>
    public string WorkerId { get; set; }

    /// <summary>When the file is deleted, null to keep it.</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>When the record was created.</summary>
    public DateTime? CreationDate { get; set; }

    /// <summary>User who uploaded the file, for dashboard and API uploads.</summary>
    public string CreatorUserName { get; set; }

    /// <summary>
    /// Projection from the entity.
    /// </summary>
    public static Expression<Func<StoredFile, StoredFileDto>> Projection { get; } = f => new StoredFileDto
    {
        Id = f.Id,
        Ref = f.Ref,
        Scope = f.Scope,
        Name = f.Name,
        Size = f.Size,
        ContentType = f.ContentType,
        Checksum = f.Checksum,
        Status = f.Status,
        JobId = f.JobId,
        OccurrenceId = f.OccurrenceId,
        WorkflowRunId = f.WorkflowRunId,
        WorkflowStepId = f.WorkflowStepId,
        WorkerId = f.WorkerId,
        ExpiresAt = f.ExpiresAt,
        CreationDate = f.CreationDate,
        CreatorUserName = f.CreatorUserName
    };
}

/// <summary>
/// What a file being uploaded belongs to.
/// </summary>
public class FileUploadTarget
{
    /// <summary>Occurrence the file belongs to.</summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>Workflow run the file belongs to, when there is no occurrence.</summary>
    public Guid? WorkflowRunId { get; set; }

    /// <summary>Days to keep the file; the default when null.</summary>
    public int? RetentionDays { get; set; }

    /// <summary>Worker instance that uploads, null for users.</summary>
    public string WorkerId { get; set; }
}
