using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.FileDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text.RegularExpressions;

namespace Milvaion.Infrastructure.Services.Files;

/// <summary>
/// Default <see cref="IFileService"/>: rows in <see cref="MilvaionDbContext.StoredFiles"/>, bytes in the <see cref="IFileStore"/>.
/// </summary>
public sealed partial class FileService(MilvaionDbContext dbContext,
                                        IServiceProvider serviceProvider,
                                        FileUrlSigner signer,
                                        IOptionsMonitor<FileStoreOptions> options,
                                        IProjectContext projectContext,
                                        ILogger<FileService> logger) : IFileService
{
    private const string _disabled = "Files are turned off on this instance (FileStore:Provider is None).";
    private const string _notFound = "File not found.";

    // Resolved lazily: there is no store when files are off.
    private IFileStore Store => serviceProvider.GetService<IFileStore>();

    private FileStoreOptions Options => options.CurrentValue;

    /// <inheritdoc/>
    public bool Enabled => Options.Enabled && Store != null;

    private TimeSpan UrlExpiry => TimeSpan.FromMinutes(Math.Clamp(Options.UrlExpiryMinutes, 1, 7 * 24 * 60));

    /// <inheritdoc/>
    public async Task<Response<StoredFileDto>> UploadAsync(Stream content, string name, string contentType, FileUploadTarget target, CancellationToken cancellationToken = default)
    {
        if (!Enabled)
            return Response<StoredFileDto>.Error(default, _disabled);

        var (file, error) = await NewFileAsync(name, contentType, target, cancellationToken);

        if (error != null)
            return Response<StoredFileDto>.Error(default, error);

        using var hashing = new HashingReadStream(content, Options.MaxFileSizeBytes);

        try
        {
            await Store.PutAsync(file.StorageKey, hashing, file.ContentType, cancellationToken);
        }
        catch (FileTooLargeException ex)
        {
            await TryDeleteObjectAsync(file.StorageKey);

            return Response<StoredFileDto>.Error(default, ex.Message);
        }

        file.Size = hashing.BytesRead;
        file.Checksum = hashing.Checksum;
        file.Status = StoredFileStatus.Available;
        file.CompletedAt = DateTime.UtcNow;

        try
        {
            dbContext.StoredFiles.Add(file);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await TryDeleteObjectAsync(file.StorageKey);
            throw;
        }

        return Response<StoredFileDto>.Success(ToDto(file));
    }

    /// <inheritdoc/>
    public async Task<Response<FileUploadUrlResponse>> CreateUploadUrlAsync(FileUploadUrlRequest request, FileUploadTarget target, CancellationToken cancellationToken = default)
    {
        if (!Enabled)
            return Response<FileUploadUrlResponse>.Error(default, _disabled);

        if (request is null)
            return Response<FileUploadUrlResponse>.Error(default, "The request is empty.");

        if (request.Size is < 0)
            return Response<FileUploadUrlResponse>.Error(default, "The size cannot be negative.");

        if (request.Size > Options.MaxFileSizeBytes)
            return Response<FileUploadUrlResponse>.Error(default, new FileTooLargeException(Options.MaxFileSizeBytes).Message);

        var (file, error) = await NewFileAsync(request.Name, request.ContentType, target, cancellationToken);

        if (error != null)
            return Response<FileUploadUrlResponse>.Error(default, error);

        dbContext.StoredFiles.Add(file);
        await dbContext.SaveChangesAsync(cancellationToken);

        var expiresAt = DateTime.UtcNow.Add(UrlExpiry);
        var response = new FileUploadUrlResponse { FileId = file.Id, Ref = file.Ref, Method = "PUT", ExpiresAt = expiresAt };

        var presigned = Options.DirectAccess && Store.SupportsPresignedUrls ? await Store.PresignPutAsync(file.StorageKey, UrlExpiry, file.ContentType, cancellationToken) : null;

        if (presigned != null)
        {
            response.UploadUrl = presigned.Url.ToString();
            response.Headers = new Dictionary<string, string>(presigned.Headers);
        }
        else
        {
            response.UploadUrl = signer.CreateUrl("PUT", file.StorageKey, expiresAt, file.ContentType);
            response.Headers = new Dictionary<string, string> { ["Content-Type"] = file.ContentType };
        }

        return Response<FileUploadUrlResponse>.Success(response);
    }

    /// <inheritdoc/>
    public async Task<Response<StoredFileDto>> CompleteUploadAsync(FileUploadCompleteRequest request, CancellationToken cancellationToken = default)
    {
        if (!Enabled)
            return Response<StoredFileDto>.Error(default, _disabled);

        if (request is null || request.FileId == Guid.Empty)
            return Response<StoredFileDto>.Error(default, "The file id is required.");

        if (!string.IsNullOrEmpty(request.Checksum) && !ChecksumPattern().IsMatch(request.Checksum))
            return Response<StoredFileDto>.Error(default, "The checksum must be a SHA-256 in hex.");

        var file = await dbContext.StoredFiles.AsTracking().FirstOrDefaultAsync(f => f.Id == request.FileId, cancellationToken);

        if (file is null)
            return Response<StoredFileDto>.Error(default, _notFound);

        if (file.Status == StoredFileStatus.Available)
            return Response<StoredFileDto>.Success(ToDto(file));

        var head = await Store.HeadAsync(file.StorageKey, cancellationToken);

        if (head is null)
            return Response<StoredFileDto>.Error(default, "The file has not been uploaded yet.");

        if (head.Size > Options.MaxFileSizeBytes)
        {
            await TryDeleteObjectAsync(file.StorageKey);
            dbContext.StoredFiles.Remove(file);
            await dbContext.SaveChangesAsync(cancellationToken);

            return Response<StoredFileDto>.Error(default, new FileTooLargeException(Options.MaxFileSizeBytes).Message);
        }

        file.Size = head.Size;
        file.Checksum = request.Checksum?.ToLowerInvariant();
        file.Status = StoredFileStatus.Available;
        file.CompletedAt = DateTime.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        return Response<StoredFileDto>.Success(ToDto(file));
    }

    /// <inheritdoc/>
    public async Task<Response<FileDownloadUrlResponse>> GetDownloadUrlAsync(Guid? fileId, string fileRef, CancellationToken cancellationToken = default)
    {
        if (!Enabled)
            return Response<FileDownloadUrlResponse>.Error(default, _disabled);

        var id = fileId;

        if (id is null || id == Guid.Empty)
        {
            if (!MilvaionFileRef.TryParse(fileRef, out var parsed))
                return Response<FileDownloadUrlResponse>.Error(default, "A file id or a valid milvaion:// ref is required.");

            id = parsed.Id;
        }

        var file = await dbContext.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id && f.Status == StoredFileStatus.Available, cancellationToken);

        if (file is null)
            return Response<FileDownloadUrlResponse>.Error(default, _notFound);

        var expiresAt = DateTime.UtcNow.Add(UrlExpiry);

        var presigned = Options.DirectAccess && Store.SupportsPresignedUrls ? await Store.PresignGetAsync(file.StorageKey, UrlExpiry, file.Name, cancellationToken) : null;

        return Response<FileDownloadUrlResponse>.Success(new FileDownloadUrlResponse
        {
            File = ToInfo(file),
            Url = presigned?.ToString() ?? signer.CreateUrl("GET", file.StorageKey, expiresAt, file.ContentType, file.Name),
            ExpiresAt = expiresAt
        });
    }

    /// <inheritdoc/>
    public async Task<(StoredFileDto File, Stream Content)> OpenAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        if (!Enabled)
            return (null, null);

        var file = await dbContext.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fileId && f.Status == StoredFileStatus.Available, cancellationToken);

        if (file is null)
            return (null, null);

        var content = await Store.GetAsync(file.StorageKey, cancellationToken);

        return content is null ? (null, null) : (ToDto(file), content);
    }

    /// <inheritdoc/>
    public async Task<Response<StoredFileDto>> GetAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var file = await dbContext.StoredFiles.AsNoTracking().Where(f => f.Id == fileId).Select(StoredFileDto.Projection).FirstOrDefaultAsync(cancellationToken);

        return file is null ? Response<StoredFileDto>.Error(default, _notFound) : Response<StoredFileDto>.Success(file);
    }

    /// <inheritdoc/>
    public async Task<Response<List<StoredFileDto>>> ListAsync(Guid? occurrenceId, Guid? workflowRunId, CancellationToken cancellationToken = default)
    {
        if (occurrenceId is null && workflowRunId is null)
            return Response<List<StoredFileDto>>.Error(default, "An occurrence id or a workflow run id is required.");

        var query = dbContext.StoredFiles.AsNoTracking().Where(f => f.Status == StoredFileStatus.Available);

        if (occurrenceId is not null)
            query = query.Where(f => f.OccurrenceId == occurrenceId);

        if (workflowRunId is not null)
            query = query.Where(f => f.WorkflowRunId == workflowRunId);

        var files = await query.OrderByDescending(f => f.CreationDate).Take(500).Select(StoredFileDto.Projection).ToListAsync(cancellationToken);

        return Response<List<StoredFileDto>>.Success(files);
    }

    /// <inheritdoc/>
    public async Task<Response<Guid>> DeleteAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var file = await dbContext.StoredFiles.AsTracking().FirstOrDefaultAsync(f => f.Id == fileId, cancellationToken);

        if (file is null)
            return Response<Guid>.Error(fileId, _notFound);

        if (Store != null)
            await Store.DeleteAsync(file.StorageKey, cancellationToken);

        dbContext.StoredFiles.Remove(file);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Response<Guid>.Success(fileId);
    }

    /// <inheritdoc/>
    public async Task<int> RemoveExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken = default)
    {
        if (Store is null)
            return 0;

        var expired = await dbContext.StoredFiles.IgnoreQueryFilters()
                                                 .AsNoTracking()
                                                 .Where(FileRetention.Expired(now, Options))
                                                 .OrderBy(f => f.ExpiresAt)
                                                 .Take(Math.Max(1, batchSize))
                                                 .Select(f => new { f.Id, f.StorageKey })
                                                 .ToListAsync(cancellationToken);

        if (expired.Count == 0)
            return 0;

        var removed = new List<Guid>(expired.Count);

        foreach (var file in expired)
        {
            try
            {
                await Store.DeleteAsync(file.StorageKey, cancellationToken);
                removed.Add(file.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The row stays, so the next pass tries again.
                logger.LogWarning(ex, "Could not delete stored file {FileId} from the {Store} store.", file.Id, Store.Name);
            }
        }

        if (removed.Count > 0)
            await dbContext.StoredFiles.IgnoreQueryFilters().Where(f => removed.Contains(f.Id)).ExecuteDeleteAsync(cancellationToken);

        return removed.Count;
    }

    /// <summary>
    /// A new file record for an upload: checks the name and the target, links the occurrence, run and step, and fills
    /// the ref, key and expiry. Not saved.
    /// </summary>
    private async Task<(StoredFile File, string Error)> NewFileAsync(string name, string contentType, FileUploadTarget target, CancellationToken cancellationToken)
    {
        if (FileKeys.ValidateName(name) is { } nameError)
            return (null, nameError);

        target ??= new FileUploadTarget();

        if (target.RetentionDays is < 0)
            return (null, "The retention cannot be negative.");

        var file = new StoredFile
        {
            Id = Guid.CreateVersion7(),
            Name = FileKeys.FileNameOf(name),
            ContentType = FileKeys.NormalizeContentType(contentType),
            Status = StoredFileStatus.Pending,
            WorkerId = string.IsNullOrWhiteSpace(target.WorkerId) ? null : target.WorkerId.Trim()[..Math.Min(200, target.WorkerId.Trim().Length)],
            ExpiresAt = FileRetention.ExpiresAt(DateTime.UtcNow, target.RetentionDays, Options),
            CreationDate = DateTime.UtcNow
        };

        if (target.OccurrenceId is { } occurrenceId && occurrenceId != Guid.Empty)
        {
            var occurrence = await dbContext.JobOccurrences.AsNoTracking()
                                                           .Where(o => o.Id == occurrenceId)
                                                           .Select(o => new { o.JobId, o.WorkflowRunId, o.WorkflowStepId })
                                                           .FirstOrDefaultAsync(cancellationToken);

            if (occurrence is null)
                return (null, "Occurrence not found.");

            file.OccurrenceId = occurrenceId;
            file.JobId = occurrence.JobId;
            file.WorkflowRunId = occurrence.WorkflowRunId;
            file.WorkflowStepId = occurrence.WorkflowStepId;
        }
        else if (target.WorkflowRunId is { } runId && runId != Guid.Empty)
        {
            if (!await dbContext.WorkflowRuns.AsNoTracking().AnyAsync(r => r.Id == runId, cancellationToken))
                return (null, "Workflow run not found.");

            file.WorkflowRunId = runId;
        }

        file.Scope = file.WorkflowRunId != null ? MilvaionFileRef.RunScope
                   : file.OccurrenceId != null ? MilvaionFileRef.OccurrenceScope
                   : MilvaionFileRef.UploadScope;

        var projectId = projectContext.Kind == ProjectScopeKind.Resolved ? projectContext.ProjectId : ProjectDefaults.DefaultProjectId;
        var slug = projectContext.Kind == ProjectScopeKind.Resolved ? projectContext.ProjectSlug : null;

        slug ??= await dbContext.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.Slug).FirstOrDefaultAsync(cancellationToken)
                 ?? ProjectDefaults.DefaultProjectSlug;

        file.ProjectId = projectId;
        file.StorageKey = FileKeys.Build(Options.KeyPrefix, projectId, file.Scope, file.Id, file.Name);
        file.Ref = MilvaionFileRef.Create(slug, file.Scope, file.Id, file.Name).ToString();

        if (file.Ref.Length > MilvaionFileRef.MaxLength)
            return (null, "The file name is too long.");

        return (file, null);
    }

    private async Task TryDeleteObjectAsync(string key)
    {
        try
        {
            await Store.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not delete the object {Key} of a failed upload.", key);
        }
    }

    private static readonly Func<StoredFile, StoredFileDto> _toDto = StoredFileDto.Projection.Compile();

    private static StoredFileDto ToDto(StoredFile f) => _toDto(f);

    private static StoredFileInfo ToInfo(StoredFile f) => new()
    {
        Id = f.Id,
        Ref = f.Ref,
        Name = f.Name,
        Size = f.Size,
        ContentType = f.ContentType,
        Checksum = f.Checksum,
        ExpiresAt = f.ExpiresAt
    };

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex ChecksumPattern();
}
