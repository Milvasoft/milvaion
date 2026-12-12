using ContainerWorker.Jobs;
using ContainerWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Formats.Tar;
using System.Text;
using System.Text.RegularExpressions;

namespace ContainerWorker.Services;

/// <summary>
/// A host folder mounted into a container.
/// </summary>
public sealed record BindMount(string HostPath, string ContainerPath, bool ReadOnly)
{
    /// <summary>
    /// The mount in Docker's <c>host:container[:ro]</c> form.
    /// </summary>
    public override string ToString() => $"{HostPath}:{ContainerPath}{(ReadOnly ? ":ro" : string.Empty)}";
}

/// <summary>
/// A container run, after job data was checked against the worker's options.
/// </summary>
public sealed class ContainerRunSpec
{
    /// <summary>Image with a tag or digest.</summary>
    public string Image { get; init; }

    /// <summary>Entrypoint, or null for the image's.</summary>
    public List<string> Entrypoint { get; init; }

    /// <summary>Command, or null for the image's.</summary>
    public List<string> Command { get; init; }

    /// <summary>Environment as <c>NAME=value</c>.</summary>
    public List<string> Environment { get; init; } = [];

    /// <summary>Host folders to mount.</summary>
    public List<BindMount> Mounts { get; init; } = [];

    /// <summary>Files to copy in, by path relative to <see cref="InputFilesPath"/>.</summary>
    public Dictionary<string, string> InputFiles { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Folder in the container the input files go to.</summary>
    public string InputFilesPath { get; init; }

    /// <summary>Working directory, or null.</summary>
    public string WorkingDirectory { get; init; }

    /// <summary>User, or null.</summary>
    public string User { get; init; }

    /// <summary>Network mode (<c>none</c> without network).</summary>
    public string NetworkMode { get; init; }

    /// <summary>NanoCPUs; 0 = no limit.</summary>
    public long NanoCpus { get; init; }

    /// <summary>Memory in bytes; 0 = no limit.</summary>
    public long MemoryBytes { get; init; }

    /// <summary>Process limit; 0 = none.</summary>
    public long PidsLimit { get; init; }

    /// <summary>Whether every capability is dropped.</summary>
    public bool DropCapabilities { get; init; }

    /// <summary>Whether no-new-privileges is set.</summary>
    public bool NoNewPrivileges { get; init; }

    /// <summary>Exit codes that mean success.</summary>
    public HashSet<long> SuccessExitCodes { get; init; } = [0];

    /// <summary>Seconds before the container is killed; 0 = none.</summary>
    public int TimeoutSeconds { get; init; }

    /// <summary>Outputs file in the container, or null.</summary>
    public string OutputsFile { get; init; }

    /// <summary>When to pull.</summary>
    public ContainerPullPolicy PullPolicy { get; init; }
}

/// <summary>
/// Checks RunContainer job data against the worker's options and turns it into a <see cref="ContainerRunSpec"/>.
/// Invalid job data throws <see cref="PermanentJobException"/>, since retrying cannot fix it.
/// </summary>
public static partial class ContainerRunPlanner
{
    /// <summary>
    /// Network mode of a container without network access.
    /// </summary>
    public const string NoNetwork = "none";

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VariableNameRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*(/[A-Za-z0-9_][A-Za-z0-9_.\-]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex RelativePathRegex();

    // Docker image references: [registry[:port]/]path[:tag][@digest], lower-case path.
    [GeneratedRegex(@"^[A-Za-z0-9.\-]+(:[0-9]+)?/?[a-z0-9._/\-]*(:[A-Za-z0-9_.\-]{1,128})?(@sha256:[a-f0-9]{64})?$", RegexOptions.CultureInvariant)]
    private static partial Regex ImageRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]{0,63}(:[A-Za-z0-9_][A-Za-z0-9_.\-]{0,63})?$", RegexOptions.CultureInvariant)]
    private static partial Regex UserRegex();

    /// <summary>
    /// Builds the spec of a run.
    /// </summary>
    public static ContainerRunSpec Plan(RunContainerJobData data, DockerOptions options)
    {
        if (data == null)
            throw new PermanentJobException("Job data is required.");

        options ??= new DockerOptions();

        if (!options.Enabled)
            throw new PermanentJobException("RunContainerJob is turned off on this worker (ContainerWorker:Docker:Enabled is false).");

        if (string.IsNullOrWhiteSpace(data.Image))
            throw new PermanentJobException("Image is required.");

        var image = ContainerLimits.NormalizeImage(data.Image);

        if (!ImageRegex().IsMatch(image))
            throw new PermanentJobException($"Image '{data.Image}' is not a valid image reference.");

        if (!ContainerLimits.IsImageAllowed(image, options.AllowedImagePrefixes))
            throw new PermanentJobException($"Image '{image}' is not allowed. Allowed prefixes: {string.Join(", ", options.AllowedImagePrefixes)}.");

        if (!Enum.IsDefined(data.PullPolicy))
            throw new PermanentJobException($"PullPolicy '{data.PullPolicy}' is not IfNotPresent, Always or Never.");

        if (data.Entrypoint?.Any(a => a == null) == true || data.Command?.Any(a => a == null) == true)
            throw new PermanentJobException("Entrypoint and Command items cannot be null.");

        if (data.TimeoutSeconds < 0)
            throw new PermanentJobException("TimeoutSeconds cannot be negative.");

        string user = null;

        if (!string.IsNullOrWhiteSpace(data.User))
        {
            if (!options.AllowCustomUser)
                throw new PermanentJobException("This worker does not let job data choose the container user (ContainerWorker:Docker:AllowCustomUser is off).");

            user = data.User.Trim();

            if (!UserRegex().IsMatch(user))
                throw new PermanentJobException($"User '{data.User}' is not a user such as 1000 or 1000:1000.");
        }

        var workingDirectory = string.IsNullOrWhiteSpace(data.WorkingDirectory) ? null : data.WorkingDirectory.Trim();

        if (workingDirectory != null && !workingDirectory.StartsWith('/'))
            throw new PermanentJobException("WorkingDirectory must be an absolute path in the container.");

        var outputsFile = string.IsNullOrWhiteSpace(data.OutputsFile) ? null : data.OutputsFile.Trim();

        if (outputsFile != null && (!outputsFile.StartsWith('/') || outputsFile.EndsWith('/')))
            throw new PermanentJobException("OutputsFile must be an absolute file path in the container.");

        var inputFilesPath = string.IsNullOrWhiteSpace(options.InputFilesPath) ? "/milvaion/files" : options.InputFilesPath.TrimEnd('/');

        return new ContainerRunSpec
        {
            Image = image,
            Entrypoint = data.Entrypoint is { Count: > 0 } ? [.. data.Entrypoint] : null,
            Command = data.Command is { Count: > 0 } ? [.. data.Command] : null,
            Environment = BuildEnvironment(data.Environment),
            Mounts = ParseMounts(data.Volumes, options),
            InputFiles = ValidateInputFiles(data.InputFiles),
            InputFilesPath = inputFilesPath,
            WorkingDirectory = workingDirectory,
            User = user,
            NetworkMode = ResolveNetwork(data, options),
            NanoCpus = ResolveCpu(data.CpuLimit, options),
            MemoryBytes = ResolveMemory(data.MemoryLimit, options),
            PidsLimit = Math.Max(0, options.PidsLimit),
            DropCapabilities = options.DropCapabilities,
            NoNewPrivileges = options.NoNewPrivileges,
            SuccessExitCodes = data.SuccessExitCodes is { Count: > 0 } ? [.. data.SuccessExitCodes.Select(c => (long)c)] : [0],
            TimeoutSeconds = data.TimeoutSeconds,
            OutputsFile = outputsFile,
            PullPolicy = data.PullPolicy,
        };
    }

    /// <summary>
    /// Parses and checks <c>host:container[:ro|:rw]</c> mounts.
    /// </summary>
    public static List<BindMount> ParseMounts(IReadOnlyCollection<string> volumes, DockerOptions options)
    {
        var mounts = new List<BindMount>();

        if (volumes is not { Count: > 0 })
            return mounts;

        if (!options.AllowHostMounts)
            throw new PermanentJobException("This worker does not allow host mounts (ContainerWorker:Docker:AllowHostMounts is off).");

        foreach (var volume in volumes)
        {
            if (string.IsNullOrWhiteSpace(volume))
                continue;

            var parts = volume.Trim().Split(':');

            if (parts.Length is < 2 or > 3 || parts.Length == 3 && parts[2] is not ("ro" or "rw"))
                throw new PermanentJobException($"Volume '{volume}' is not host:container or host:container:ro.");

            var host = NormalizeAbsolute(parts[0]) ?? throw new PermanentJobException($"Volume '{volume}': the host path must be absolute and must not contain '..'.");
            var container = NormalizeAbsolute(parts[1]) ?? throw new PermanentJobException($"Volume '{volume}': the container path must be absolute and must not contain '..'.");

            if (!IsBelowAllowed(host, options.AllowedHostPaths))
                throw new PermanentJobException($"Host path '{host}' is not below a path the worker allows (ContainerWorker:Docker:AllowedHostPaths).");

            mounts.Add(new BindMount(host, container, parts.Length == 3 && parts[2] == "ro"));
        }

        return mounts;
    }

    /// <summary>
    /// Whether <paramref name="hostPath"/> (normalized) is one of <paramref name="allowedPaths"/> or below one.
    /// </summary>
    public static bool IsBelowAllowed(string hostPath, IReadOnlyCollection<string> allowedPaths)
    {
        if (allowedPaths is not { Count: > 0 })
            return false;

        foreach (var allowed in allowedPaths)
        {
            var root = NormalizeAbsolute(allowed);

            if (root == null)
                continue;

            if (root == "/" || hostPath == root || hostPath.StartsWith(root + "/", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Packs input files into a tar archive to extract at <c>/</c>.
    /// </summary>
    public static MemoryStream BuildInputArchive(string folder, IReadOnlyDictionary<string, string> files)
    {
        var root = folder.Trim('/');
        var stream = new MemoryStream();

        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
        {
            var folders = new SortedSet<string>(StringComparer.Ordinal);
            var rootParts = root.Split('/', StringSplitOptions.RemoveEmptyEntries);

            for (var i = 1; i <= rootParts.Length; i++)
                folders.Add(string.Join('/', rootParts.Take(i)));

            foreach (var file in files.Keys)
            {
                var parts = file.Split('/');

                for (var i = 1; i < parts.Length; i++)
                    folders.Add(root + "/" + string.Join('/', parts.Take(i)));
            }

            foreach (var name in folders)
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name + "/")
                {
                    Mode = (UnixFileMode)0b111_111_111,
                    ModificationTime = DateTimeOffset.UtcNow,
                });
            }

            foreach (var (path, content) in files)
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, root + "/" + path)
                {
                    Mode = (UnixFileMode)0b110_110_110,
                    ModificationTime = DateTimeOffset.UtcNow,
                    DataStream = new MemoryStream(new UTF8Encoding(false).GetBytes(content ?? string.Empty)),
                });
            }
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
        // Docker sends the archive as a chunked response that cannot seek; reading it in memory first keeps the tar reader
        // from reading past its end.
        using var buffered = await BufferAsync(archive, maxBytes, cancellationToken);

        await using var reader = new TarReader(buffered, leaveOpen: true);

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

    /// <summary>Room for the tar headers around the file, on top of its size limit.</summary>
    public const int TarOverheadBytes = 64 * 1024;

    /// <summary>
    /// Copies <paramref name="archive"/> into memory, stopping with <see cref="InvalidDataException"/> past
    /// <paramref name="maxBytes"/> plus <see cref="TarOverheadBytes"/>. A stream that ends with
    /// <see cref="EndOfStreamException"/> after some data keeps what was read; the tar reader then decides whether it
    /// is enough.
    /// </summary>
    private static async Task<MemoryStream> BufferAsync(Stream archive, int maxBytes, CancellationToken cancellationToken)
    {
        var limit = maxBytes > 0 ? (long)maxBytes + TarOverheadBytes : long.MaxValue;
        var buffered = new MemoryStream();
        var buffer = new byte[16 * 1024];

        try
        {
            while (true)
            {
                int read;

                try
                {
                    read = await archive.ReadAsync(buffer, cancellationToken);
                }
                catch (EndOfStreamException) when (buffered.Length > 0)
                {
                    // The chunked response ended without its closing chunk: keep what arrived.
                    break;
                }

                if (read == 0)
                    break;

                if (buffered.Length + read > limit)
                    throw new InvalidDataException($"The archive takes more than {limit} bytes, more than the limit of {maxBytes} bytes for the file allows.");

                buffered.Write(buffer, 0, read);
            }
        }
        catch
        {
            await buffered.DisposeAsync();
            throw;
        }

        buffered.Position = 0;

        return buffered;
    }

    private static string NormalizeAbsolute(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        path = path.Trim();

        if (!path.StartsWith('/'))
            return null;

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Any(s => s is "." or ".."))
            return null;

        return "/" + string.Join('/', segments);
    }

    private static List<string> BuildEnvironment(Dictionary<string, string> environment)
    {
        var result = new List<string>();

        foreach (var (name, value) in environment ?? [])
        {
            if (string.IsNullOrEmpty(name) || !VariableNameRegex().IsMatch(name))
                throw new PermanentJobException($"Environment variable name '{name}' is invalid. Use letters, digits and '_', not starting with a digit.");

            if (value != null && value.Contains('\0'))
                throw new PermanentJobException($"Environment variable '{name}' contains a NUL character.");

            result.Add($"{name}={value}");
        }

        return result;
    }

    private static Dictionary<string, string> ValidateInputFiles(Dictionary<string, string> files)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (path, content) in files ?? [])
        {
            var name = path?.Trim().Replace('\\', '/');

            if (string.IsNullOrEmpty(name) || name.Length > 255 || !RelativePathRegex().IsMatch(name))
                throw new PermanentJobException($"Input file '{path}' has an invalid path. Use a relative path of letters, digits, '.', '-', '_' and '/', with no segment starting with a dot.");

            if (!result.TryAdd(name, content ?? string.Empty))
                throw new PermanentJobException($"Input file '{name}' is given twice.");
        }

        foreach (var name in result.Keys)
        {
            if (result.Keys.Any(other => other.StartsWith(name + "/", StringComparison.Ordinal)))
                throw new PermanentJobException($"Input file '{name}' is also used as a folder.");
        }

        return result;
    }

    private static string ResolveNetwork(RunContainerJobData data, DockerOptions options)
    {
        if (!data.NetworkEnabled || !options.AllowNetwork)
        {
            if (data.NetworkEnabled && !string.IsNullOrWhiteSpace(data.Network))
                throw new PermanentJobException("This worker does not allow network access (ContainerWorker:Docker:AllowNetwork is off).");

            return NoNetwork;
        }

        if (string.IsNullOrWhiteSpace(data.Network))
            return string.IsNullOrWhiteSpace(options.DefaultNetworkMode) ? "bridge" : options.DefaultNetworkMode.Trim();

        var network = data.Network.Trim();

        if (network == "host" || network.StartsWith("container:", StringComparison.OrdinalIgnoreCase))
            throw new PermanentJobException($"Network '{network}' is never allowed: it would share the network of the host or of another container.");

        var allowed = network == options.DefaultNetworkMode
                      || options.AllowedNetworks?.Any(n => string.Equals(n?.Trim(), network, StringComparison.Ordinal)) == true;

        if (!allowed)
            throw new PermanentJobException($"Network '{network}' is not allowed. Allowed: {string.Join(", ", new[] { options.DefaultNetworkMode }.Concat(options.AllowedNetworks ?? []))}.");

        return network;
    }

    private static long ResolveCpu(double requested, DockerOptions options)
    {
        if (requested < 0 || double.IsNaN(requested) || double.IsInfinity(requested))
            throw new PermanentJobException("CpuLimit must be a positive number of CPUs, or 0 for the worker's default.");

        var cpus = requested > 0 ? requested : options.DefaultCpuLimit;

        if (options.MaxCpuLimit > 0 && cpus > options.MaxCpuLimit)
            throw new PermanentJobException($"CpuLimit {cpus} is more than the worker's limit of {options.MaxCpuLimit}.");

        // With a bound and no limit, the bound is the limit.
        if (cpus <= 0 && options.MaxCpuLimit > 0)
            cpus = options.MaxCpuLimit;

        return ContainerLimits.ToNanoCpus(cpus);
    }

    private static long ResolveMemory(string requested, DockerOptions options)
    {
        var text = string.IsNullOrWhiteSpace(requested) ? options.DefaultMemoryLimit : requested;
        long memory = 0;

        if (!string.IsNullOrWhiteSpace(text) && !ContainerLimits.TryParseMemory(text, out memory))
            throw new PermanentJobException($"MemoryLimit '{text}' is not a size such as 512m or 2g.");

        if (!string.IsNullOrWhiteSpace(options.MaxMemoryLimit) && ContainerLimits.TryParseMemory(options.MaxMemoryLimit, out var max) && memory > max)
            throw new PermanentJobException($"MemoryLimit '{text}' is more than the worker's limit of {options.MaxMemoryLimit}.");

        if (memory == 0 && !string.IsNullOrWhiteSpace(options.MaxMemoryLimit) && ContainerLimits.TryParseMemory(options.MaxMemoryLimit, out var cap))
            memory = cap;

        return memory;
    }
}
