using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.FileDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Files;

/// <summary>
/// Runs file data nodes for the workflow engine: reads a file of the project's file store into rows, or writes rows to a new one.
/// </summary>
public static class WorkflowFileSupport
{
    /// <summary>
    /// Runs the stored request of a file data node of a run.
    /// </summary>
    /// <remarks>
    /// The work runs in a scope of its own: the file service saves its records, which must not save the engine's
    /// pending changes with them.
    /// </remarks>
    public static async Task<WorkflowNodeOutcome> ExecuteAsync(IServiceProvider services, int projectId, Guid runId, string storedRequest, DateTime at, CancellationToken cancellationToken)
    {
        var request = WorkflowFileNodes.Read(storedRequest);

        if (request == null)
            return WorkflowFileNodes.Failed(at, "The file node could not read its request.");

        await using var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();

        var files = scope.ServiceProvider.GetRequiredService<IFileService>();

        using var project = scope.ServiceProvider.GetRequiredService<IProjectContext>().EnterProjectScope(projectId);

        try
        {
            return request.Operation == "write"
                ? await WriteAsync(files, runId, request, at, cancellationToken)
                : await ReadAsync(files, request, at, cancellationToken);
        }
        catch (FormatException ex)
        {
            return WorkflowFileNodes.Failed(at, ex.Message);
        }
    }

    /// <summary>
    /// Reads the rows of the request's file: a file ref, or the content itself.
    /// </summary>
    public static async Task<WorkflowNodeOutcome> ReadAsync(IFileService files, WorkflowFileRequest request, DateTime at, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.File))
            return WorkflowFileNodes.Failed(at, "Config.file: The file to read is empty. Check the expression that names it.");

        byte[] content;
        JsonObject source = null;
        string name = null;

        if (MilvaionFileRef.IsRef(request.File.Trim()))
        {
            if (!MilvaionFileRef.TryParse(request.File.Trim(), out var fileRef))
                return WorkflowFileNodes.Failed(at, $"Config.file: '{request.File}' is not a valid file ref.");

            if (!files.Enabled)
                return WorkflowFileNodes.Failed(at, "Files are turned off on this instance (FileStore:Provider is None).");

            var (file, stream) = await files.OpenAsync(fileRef.Id, cancellationToken);

            // A ref of another project does not resolve here: the file service sees only the run's project.
            if (file == null)
                return WorkflowFileNodes.Failed(at, $"File {fileRef.Name} was not found. It may have expired or belong to another project.");

            await using (stream)
            {
                if (file.Size > WorkflowFileNodes.MaxReadBytes)
                    return WorkflowFileNodes.Failed(at, $"{file.Name} is {file.Size / 1024 / 1024} MB; a file node reads files up to {WorkflowFileNodes.MaxReadBytes / 1024 / 1024} MB.");

                content = await ReadAllAsync(stream, cancellationToken);
            }

            name = file.Name;
            source = new JsonObject { ["ref"] = file.Ref, ["name"] = file.Name, ["size"] = file.Size };
        }
        else
            content = Encoding.UTF8.GetBytes(request.File);

        if (content.Length > WorkflowFileNodes.MaxReadBytes)
            return WorkflowFileNodes.Failed(at, $"The file is larger than {WorkflowFileNodes.MaxReadBytes / 1024 / 1024} MB.");

        var data = TabularFiles.Read(content, name, request);

        var result = new JsonObject
        {
            ["file"] = source,
            ["format"] = data.Format,
            ["sheet"] = data.Sheet,
            ["sheets"] = data.Sheets == null ? null : new JsonArray([.. data.Sheets.Select(s => (JsonNode)s)]),
            ["columns"] = new JsonArray([.. data.Columns.Select(c => (JsonNode)c)]),
            ["rowCount"] = data.Rows.Count,
            ["totalRows"] = data.TotalRows,
            ["truncated"] = data.Truncated,
            ["rows"] = new JsonArray([.. data.Rows]),
        };

        return WorkflowFileNodes.Completed(at, result);
    }

    /// <summary>
    /// Writes the request's rows to a new file of the run.
    /// </summary>
    public static async Task<WorkflowNodeOutcome> WriteAsync(IFileService files, Guid runId, WorkflowFileRequest request, DateTime at, CancellationToken cancellationToken)
    {
        if (request.Rows is not JsonArray rows)
            return WorkflowFileNodes.Failed(at, "Config.rows: The rows must be a list.");

        if (rows.Count > WorkflowFileNodes.MaxWriteRows)
            return WorkflowFileNodes.Failed(at, $"Config.rows: {rows.Count} rows; a file node writes up to {WorkflowFileNodes.MaxWriteRows}.");

        if (!files.Enabled)
            return WorkflowFileNodes.Failed(at, "Files are turned off on this instance (FileStore:Provider is None).");

        var format = request.Format ?? FormatOfName(request.FileName) ?? "csv";
        var name = TabularFiles.FileNameFor(request.FileName, format);
        var (content, columns) = TabularFiles.Write(rows, format, request);

        var uploaded = await files.UploadAsync(new MemoryStream(content), name, TabularFiles.ContentTypeOf(format), new FileUploadTarget { WorkflowRunId = runId }, cancellationToken);

        if (!uploaded.IsSuccess || uploaded.Data == null)
            return WorkflowFileNodes.Failed(at, $"{name} could not be saved: {uploaded.Messages?.FirstOrDefault()?.Message ?? "the file store refused it."}");

        var file = uploaded.Data;

        return WorkflowFileNodes.Completed(at, new JsonObject
        {
            ["ref"] = file.Ref,
            ["name"] = file.Name,
            ["size"] = file.Size,
            ["format"] = format,
            ["contentType"] = file.ContentType,
            ["rowCount"] = rows.Count,
            ["columns"] = new JsonArray([.. columns.Select(c => (JsonNode)c)]),
        });
    }

    // A file name that ends in a known format chooses it when no format is set.
    private static string FormatOfName(string name) => Path.GetExtension(name ?? "").TrimStart('.').ToLowerInvariant() switch
    {
        "xlsx" => "xlsx",
        "json" => "json",
        "csv" => "csv",
        _ => null,
    };

    private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            buffer.Write(chunk, 0, read);

            if (buffer.Length > WorkflowFileNodes.MaxReadBytes)
                throw new FormatException($"The file is larger than {WorkflowFileNodes.MaxReadBytes / 1024 / 1024} MB.");
        }

        return buffer.ToArray();
    }
}
