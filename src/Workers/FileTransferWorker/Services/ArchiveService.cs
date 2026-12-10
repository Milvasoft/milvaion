using FileTransferWorker.Jobs;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Formats.Tar;
using System.IO.Compression;

namespace FileTransferWorker.Services;

/// <summary>
/// A file to put into an archive: where it is on disk and its name inside the archive (<c>/</c>-separated).
/// </summary>
public sealed record ArchiveInput(string FullPath, string EntryName);

/// <summary>
/// Limits of one decompression.
/// </summary>
public sealed record ExtractionLimits(long MaxBytes, int MaxEntries);

/// <summary>
/// Creates and unpacks zip, tar, tar.gz and gzip files. Unpacking never writes outside the target folder, skips links and
/// devices, and stops at the size and entry limits.
/// </summary>
public static class ArchiveService
{
    /// <summary>
    /// Writes a zip, tar or tar.gz archive of <paramref name="inputs"/> to <paramref name="archivePath"/>.
    /// </summary>
    public static async Task CreateAsync(ArchiveFormat format, string archivePath, IReadOnlyList<ArchiveInput> inputs, ArchiveCompressionLevel level, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(archivePath))!);

        var temporary = archivePath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";

        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                switch (format)
                {
                    case ArchiveFormat.Zip:
                        await WriteZipAsync(output, inputs, level, cancellationToken);
                        break;

                    case ArchiveFormat.Tar:
                        await WriteTarAsync(output, inputs, cancellationToken);
                        break;

                    case ArchiveFormat.TarGz:
                        await using (var gzip = new GZipStream(output, ToCompressionLevel(level), leaveOpen: true))
                            await WriteTarAsync(gzip, inputs, cancellationToken);

                        break;

                    default:
                        throw new PermanentJobException($"{format} does not make an archive of several files. Use Zip, Tar or TarGz.");
                }
            }

            File.Move(temporary, archivePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static async Task WriteZipAsync(Stream output, IReadOnlyList<ArchiveInput> inputs, ArchiveCompressionLevel level, CancellationToken cancellationToken)
    {
        await using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entry = zip.CreateEntry(input.EntryName, ToCompressionLevel(level));
            entry.LastWriteTime = File.GetLastWriteTime(input.FullPath);

            await using var entryStream = await entry.OpenAsync(cancellationToken);
            await using var file = File.OpenRead(input.FullPath);
            await file.CopyToAsync(entryStream, cancellationToken);
        }
    }

    private static async Task WriteTarAsync(Stream output, IReadOnlyList<ArchiveInput> inputs, CancellationToken cancellationToken)
    {
        await using var tar = new TarWriter(output, TarEntryFormat.Pax, leaveOpen: true);

        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var file = File.OpenRead(input.FullPath);

            var entry = new PaxTarEntry(TarEntryType.RegularFile, input.EntryName)
            {
                DataStream = file,
                ModificationTime = File.GetLastWriteTimeUtc(input.FullPath),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            };

            await tar.WriteEntryAsync(entry, cancellationToken);
        }
    }

    /// <summary>
    /// Gzips one file.
    /// </summary>
    public static async Task GzipFileAsync(string sourcePath, string targetPath, ArchiveCompressionLevel level, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetPath))!);

        var temporary = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";

        try
        {
            await using (var input = File.OpenRead(sourcePath))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            await using (var gzip = new GZipStream(output, ToCompressionLevel(level)))
                await input.CopyToAsync(gzip, cancellationToken);

            File.Move(temporary, targetPath, overwrite: true);
            File.SetLastWriteTimeUtc(targetPath, File.GetLastWriteTimeUtc(sourcePath));
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>
    /// Decides the format of an archive from its name, then from its first bytes.
    /// </summary>
    public static ArchiveFormat DetectFormat(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();

        if (name.EndsWith(".zip"))
            return ArchiveFormat.Zip;

        if (name.EndsWith(".tar.gz") || name.EndsWith(".tgz"))
            return ArchiveFormat.TarGz;

        if (name.EndsWith(".tar"))
            return ArchiveFormat.Tar;

        if (name.EndsWith(".gz"))
            return ArchiveFormat.Gzip;

        Span<byte> header = stackalloc byte[262];

        using var stream = File.OpenRead(path);

        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);

        if (read >= 4 && header[0] == 'P' && header[1] == 'K' && header[2] == 3 && header[3] == 4)
            return ArchiveFormat.Zip;

        if (read >= 2 && header[0] == 0x1F && header[1] == 0x8B)
            return ArchiveFormat.Gzip;

        if (read >= 262 && header[257] == 'u' && header[258] == 's' && header[259] == 't' && header[260] == 'a' && header[261] == 'r')
            return ArchiveFormat.Tar;

        throw new PermanentJobException($"The format of '{Path.GetFileName(path)}' could not be recognized. Set Format.");
    }

    /// <summary>
    /// Unpacks an archive into <paramref name="outputDirectory"/>.
    /// </summary>
    /// <returns>Full paths of the files written.</returns>
    /// <exception cref="PermanentJobException">An entry would leave the folder, a limit was passed, or a file exists and the policy says Fail.</exception>
    public static async Task<List<string>> ExtractAsync(string archivePath,
                                                        ArchiveFormat format,
                                                        string outputDirectory,
                                                        OverwritePolicy overwrite,
                                                        ExtractionLimits limits,
                                                        Action<string, string> onSkipped,
                                                        CancellationToken cancellationToken)
    {
        if (format == ArchiveFormat.Auto)
            format = DetectFormat(archivePath);

        var root = Path.GetFullPath(outputDirectory);

        Directory.CreateDirectory(root);

        var state = new ExtractionState(root, overwrite, limits, onSkipped);

        switch (format)
        {
            case ArchiveFormat.Zip:
                await ExtractZipAsync(archivePath, state, cancellationToken);
                break;

            case ArchiveFormat.Tar:
                await using (var file = File.OpenRead(archivePath))
                    await ExtractTarAsync(file, state, cancellationToken);

                break;

            case ArchiveFormat.TarGz:
                await using (var file = File.OpenRead(archivePath))
                await using (var gzip = new GZipStream(file, CompressionMode.Decompress))
                    await ExtractTarAsync(gzip, state, cancellationToken);

                break;

            case ArchiveFormat.Gzip:
                var name = Path.GetFileName(archivePath);
                var target = name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name + ".out";

                await using (var file = File.OpenRead(archivePath))
                await using (var gzip = new GZipStream(file, CompressionMode.Decompress))
                    await state.WriteAsync(target, gzip, File.GetLastWriteTimeUtc(archivePath), cancellationToken);

                break;
        }

        return state.Written;
    }

    private static async Task ExtractZipAsync(string archivePath, ExtractionState state, CancellationToken cancellationToken)
    {
        await using var zip = await ZipFile.OpenReadAsync(archivePath, cancellationToken);

        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Folder entries end with a slash; their files carry the folders anyway
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;

            // Unix symbolic links are stored with the link type in the high bits of the external attributes
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
            {
                state.Skip(entry.FullName, "symbolic link");
                continue;
            }

            await using var stream = await entry.OpenAsync(cancellationToken);

            await state.WriteAsync(entry.FullName, stream, entry.LastWriteTime.UtcDateTime, cancellationToken);
        }
    }

    private static async Task ExtractTarAsync(Stream input, ExtractionState state, CancellationToken cancellationToken)
    {
        await using var tar = new TarReader(input, leaveOpen: true);

        while (await tar.GetNextEntryAsync(copyData: false, cancellationToken) is { } entry)
        {
            switch (entry.EntryType)
            {
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    if (entry.DataStream == null)
                        await state.WriteAsync(entry.Name, Stream.Null, entry.ModificationTime.UtcDateTime, cancellationToken);
                    else
                        await state.WriteAsync(entry.Name, entry.DataStream, entry.ModificationTime.UtcDateTime, cancellationToken);

                    break;

                case TarEntryType.Directory:
                    break;

                default:
                    // Links, devices and FIFOs could reach or create things outside the folder
                    state.Skip(entry.Name, entry.EntryType.ToString());
                    break;
            }
        }
    }

    private static CompressionLevel ToCompressionLevel(ArchiveCompressionLevel level) => level switch
    {
        ArchiveCompressionLevel.Fastest => CompressionLevel.Fastest,
        ArchiveCompressionLevel.SmallestSize => CompressionLevel.SmallestSize,
        ArchiveCompressionLevel.NoCompression => CompressionLevel.NoCompression,
        _ => CompressionLevel.Optimal
    };

    /// <summary>
    /// The full path an entry name is written to, or an exception when it would leave <paramref name="root"/>.
    /// </summary>
    public static string GetSafeEntryPath(string root, string entryName)
    {
        var name = (entryName ?? "").Replace('\\', '/');

        if (name.Length == 0 || name.StartsWith('/') || (name.Length >= 2 && name[1] == ':') || name.Any(char.IsControl))
            throw new PermanentJobException($"Archive entry '{entryName}' has an absolute or invalid name.");

        var segments = name.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Any(s => s == ".."))
            throw new PermanentJobException($"Archive entry '{entryName}' points outside the target folder.");

        var full = Path.GetFullPath(Path.Combine([root, .. segments.Where(s => s != ".")]));
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

        if (!full.StartsWith(rootWithSeparator, StringComparison.Ordinal))
            throw new PermanentJobException($"Archive entry '{entryName}' points outside the target folder.");

        return full;
    }

    private sealed class ExtractionState(string root, OverwritePolicy overwrite, ExtractionLimits limits, Action<string, string> onSkipped)
    {
        private long _bytes;

        public List<string> Written { get; } = [];

        public void Skip(string name, string reason) => onSkipped?.Invoke(name, reason);

        public async Task WriteAsync(string entryName, Stream content, DateTime modifiedUtc, CancellationToken cancellationToken)
        {
            if (Written.Count >= limits.MaxEntries)
                throw new PermanentJobException($"The archive has more than {limits.MaxEntries} files (FileTransferWorker:MaxArchiveEntries).");

            var path = GetSafeEntryPath(root, entryName);

            // Refuses to write through a link that an earlier entry or an earlier job may have left
            for (var dir = Path.GetDirectoryName(path); dir != null && dir.Length > root.Length; dir = Path.GetDirectoryName(dir))
            {
                if (Directory.Exists(dir) && new DirectoryInfo(dir).LinkTarget != null)
                    throw new PermanentJobException($"Archive entry '{entryName}' would be written through a link.");
            }

            if (File.Exists(path) || Directory.Exists(path))
            {
                if (Directory.Exists(path) || new FileInfo(path).LinkTarget != null)
                    throw new PermanentJobException($"Archive entry '{entryName}' would replace a folder or a link.");

                switch (overwrite)
                {
                    case OverwritePolicy.Skip:
                        Skip(entryName, "exists");
                        return;

                    case OverwritePolicy.Fail:
                        throw new PermanentJobException($"'{entryName}' already exists in the target folder.");
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int read;

                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    _bytes += read;

                    if (_bytes > limits.MaxBytes)
                    {
                        await output.DisposeAsync();
                        File.Delete(path);

                        throw new PermanentJobException($"The archive unpacks to more than {limits.MaxBytes} bytes (FileTransferWorker:MaxExtractedBytes).");
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            if (modifiedUtc > DateTime.UnixEpoch)
                File.SetLastWriteTimeUtc(path, modifiedUtc);

            Written.Add(path);
        }
    }
}
