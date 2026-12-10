using System.Formats.Tar;
using System.Text;

namespace ScriptWorker.Services;

/// <summary>
/// Packs and unpacks the tar archives the Docker API copies files into and out of a container with. Copying files in
/// rather than bind-mounting a folder works the same when the worker itself runs in a container or talks to a remote
/// Docker host.
/// </summary>
public static class WorkDirArchive
{
    /// <summary>
    /// Path of the run script inside the working folder.
    /// </summary>
    public const string RunScriptFile = ScriptPlanBuilder.InternalFolder + "/run.sh";

    private const UnixFileMode _dirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                          | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                                          | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const UnixFileMode _fileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                                           | UnixFileMode.GroupRead | UnixFileMode.GroupWrite
                                           | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

    /// <summary>
    /// Packs the plan's files, the run script and the worker's folders into a tar archive to extract at <c>/</c>.
    /// Folders are writable for every user, so the code can write its outputs whatever user the image runs as.
    /// </summary>
    public static MemoryStream Build(ScriptPlan plan, string runScript)
    {
        var root = plan.WorkDir.Trim('/');
        var stream = new MemoryStream();

        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
        {
            var folders = new SortedSet<string>(StringComparer.Ordinal);

            void AddFolders(string relative)
            {
                var parts = relative.Split('/');

                for (var i = 1; i < parts.Length; i++)
                    folders.Add(string.Join('/', parts.Take(i)));
            }

            AddFolders(RunScriptFile);
            AddFolders(ScriptPlanBuilder.DependencyFolder + "/x");
            AddFolders(ScriptPlanBuilder.HomeFolder + "/x");

            foreach (var file in plan.Files.Keys)
                AddFolders(file);

            WriteDirectory(writer, root);

            // SortedSet orders a parent before its children.
            foreach (var folder in folders)
                WriteDirectory(writer, root + "/" + folder);

            foreach (var (path, content) in plan.Files)
                WriteFile(writer, root + "/" + path, content, _fileMode);

            WriteFile(writer, root + "/" + RunScriptFile, runScript, _fileMode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }

        stream.Position = 0;

        return stream;
    }

    /// <summary>
    /// Reads the first regular file of a tar archive, up to <paramref name="maxBytes"/> bytes. Returns null when the
    /// archive has no file, and throws <see cref="InvalidDataException"/> when the file is larger.
    /// </summary>
    public static async Task<string> ReadSingleFileAsync(Stream archive, int maxBytes, CancellationToken cancellationToken)
    {
        await using var reader = new TarReader(archive, leaveOpen: true);

        while (await reader.GetNextEntryAsync(copyData: false, cancellationToken) is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                continue;

            if (entry.DataStream == null)
                return string.Empty;

            if (maxBytes > 0 && entry.Length > maxBytes)
                throw new InvalidDataException($"The file takes {entry.Length} bytes, more than the limit of {maxBytes}.");

            using var text = new StreamReader(entry.DataStream, Encoding.UTF8);

            return await text.ReadToEndAsync(cancellationToken);
        }

        return null;
    }

    private static void WriteDirectory(TarWriter writer, string name)
    {
        var entry = new PaxTarEntry(TarEntryType.Directory, name.TrimEnd('/') + "/")
        {
            Mode = _dirMode,
            ModificationTime = DateTimeOffset.UtcNow,
        };

        writer.WriteEntry(entry);
    }

    private static void WriteFile(TarWriter writer, string name, string content, UnixFileMode mode)
    {
        var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
        {
            Mode = mode,
            ModificationTime = DateTimeOffset.UtcNow,
            DataStream = new MemoryStream(new UTF8Encoding(false).GetBytes(content ?? string.Empty)),
        };

        writer.WriteEntry(entry);
    }
}
