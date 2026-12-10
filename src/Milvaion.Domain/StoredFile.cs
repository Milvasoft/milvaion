using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A file kept in the configured file store (local disk, S3-compatible storage or Azure Blob), written by a job, a
/// workflow step or uploaded from the dashboard. Job data, results and step outputs reference it with its
/// <c>milvaion://project/scope/id/name</c> ref.
/// </summary>
/// <remarks>
/// The bytes live in the store under <see cref="StorageKey"/>; this row is what the API lists, authorizes and expires.
/// A row is <see cref="StoredFileStatus.Pending"/> while a client uploads to a presigned URL and becomes
/// <see cref="StoredFileStatus.Available"/> once the upload is confirmed. Pending rows that are never confirmed and
/// rows past <see cref="ExpiresAt"/> are removed, with their objects, by the file retention service.
/// </remarks>
[Table(TableNames.StoredFiles)]
[Index(nameof(ProjectId), nameof(OccurrenceId))]
[Index(nameof(ProjectId), nameof(WorkflowRunId))]
[Index(nameof(ExpiresAt))]
public class StoredFile : CreationAuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The file's ref, <c>milvaion://project/scope/id/name</c>.
    /// </summary>
    [Required]
    [MaxLength(1024)]
    public string Ref { get; set; }

    /// <summary>
    /// Where the file came from: occurrences, runs or uploads.
    /// </summary>
    [Required]
    [MaxLength(50)]
    public string Scope { get; set; }

    /// <summary>
    /// Key of the object in the store. Built from the project id, scope, file id and a sanitized name, so it never
    /// changes when the project is renamed.
    /// </summary>
    [Required]
    [MaxLength(1024)]
    public string StorageKey { get; set; }

    /// <summary>
    /// File name as given by the uploader.
    /// </summary>
    [Required]
    [MaxLength(255)]
    public string Name { get; set; }

    /// <summary>
    /// Size in bytes. 0 while pending.
    /// </summary>
    public long Size { get; set; }

    /// <summary>
    /// MIME type.
    /// </summary>
    [MaxLength(255)]
    public string ContentType { get; set; }

    /// <summary>
    /// SHA-256 of the content, lower-case hex, when known.
    /// </summary>
    [MaxLength(128)]
    public string Checksum { get; set; }

    /// <summary>
    /// Whether the content is in the store yet.
    /// </summary>
    public StoredFileStatus Status { get; set; }

    /// <summary>
    /// Job of the occurrence that wrote the file.
    /// </summary>
    public Guid? JobId { get; set; }

    /// <summary>
    /// Occurrence that wrote the file.
    /// </summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>
    /// Workflow run the file belongs to.
    /// </summary>
    public Guid? WorkflowRunId { get; set; }

    /// <summary>
    /// Workflow step that wrote the file.
    /// </summary>
    public Guid? WorkflowStepId { get; set; }

    /// <summary>
    /// Worker instance that wrote the file, null for dashboard and API uploads.
    /// </summary>
    [MaxLength(200)]
    public string WorkerId { get; set; }

    /// <summary>
    /// When the file and its object are deleted. Null keeps it.
    /// </summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// When the upload was confirmed.
    /// </summary>
    public DateTime? CompletedAt { get; set; }
}

/// <summary>
/// State of a <see cref="StoredFile"/>.
/// </summary>
public enum StoredFileStatus
{
    /// <summary>Created, the content is being uploaded.</summary>
    Pending = 0,

    /// <summary>The content is in the store.</summary>
    Available = 1,
}
