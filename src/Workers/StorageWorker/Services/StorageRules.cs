using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Jobs;
using StorageWorker.Options;
using System.Text;
using System.Text.RegularExpressions;

namespace StorageWorker.Services;

/// <summary>
/// Glob patterns for object keys: <c>*</c> matches within one folder, <c>**</c> across folders, <c>?</c> one character,
/// <c>{a,b}</c> alternatives and <c>[abc]</c> / <c>[!abc]</c> character classes.
/// </summary>
public sealed class StorageGlob
{
    private readonly Regex _regex;

    private StorageGlob(string pattern, Regex regex)
    {
        Pattern = pattern;
        _regex = regex;
    }

    /// <summary>
    /// The glob as given.
    /// </summary>
    public string Pattern { get; }

    /// <summary>
    /// Compiles a glob. Null or empty returns null (matches everything).
    /// </summary>
    public static StorageGlob Compile(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return null;

        return new StorageGlob(pattern, new Regex(ToRegex(pattern), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
    }

    /// <summary>
    /// Whether a (relative) key matches.
    /// </summary>
    public bool IsMatch(string relativeKey) => _regex.IsMatch(relativeKey ?? string.Empty);

    /// <summary>
    /// Whether the glob can match keys in sub-folders.
    /// </summary>
    public bool SpansFolders => Pattern.Contains('/') || Pattern.Contains("**", StringComparison.Ordinal);

    /// <summary>
    /// Translates a glob into an anchored regular expression.
    /// </summary>
    public static string ToRegex(string glob)
    {
        var sb = new StringBuilder("^");
        var inBraces = 0;

        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];

            switch (c)
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        // "**/" also matches no folder at all, so **/*.csv matches a.csv and x/y/a.csv
                        if (i + 2 < glob.Length && glob[i + 2] == '/')
                        {
                            sb.Append("(?:.*/)?");
                            i += 2;
                        }
                        else
                        {
                            sb.Append(".*");
                            i++;
                        }
                    }
                    else
                        sb.Append("[^/]*");
                    break;

                case '?':
                    sb.Append("[^/]");
                    break;

                case '{':
                    inBraces++;
                    sb.Append("(?:");
                    break;

                case '}' when inBraces > 0:
                    inBraces--;
                    sb.Append(')');
                    break;

                case ',' when inBraces > 0:
                    sb.Append('|');
                    break;

                case '[':
                    var close = glob.IndexOf(']', i + 1);

                    if (close < 0)
                    {
                        sb.Append(@"\[");
                        break;
                    }

                    var body = glob[(i + 1)..close];
                    var negate = body.StartsWith('!') || body.StartsWith('^');

                    if (negate)
                        body = body[1..];

                    sb.Append('[');

                    if (negate)
                        sb.Append('^');

                    sb.Append(body.Replace(@"\", @"\\").Replace("[", @"\[")).Append(']');
                    i = close;
                    break;

                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        if (inBraces > 0)
            throw new PermanentJobException($"Glob '{glob}' has an unclosed '{{'.");

        return sb.Append('$').ToString();
    }
}

/// <summary>
/// Key, prefix and local path handling.
/// </summary>
public static class StorageKeys
{
    /// <summary>
    /// Longest key the providers accept.
    /// </summary>
    public const int MaxKeyLength = 1024;

    /// <summary>
    /// Validates an object key: backslashes become slashes and leading slashes are removed.
    /// </summary>
    public static string NormalizeKey(string key, string fieldName = "Key")
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new PermanentJobException($"{fieldName} is required.");

        var normalized = key.Trim().Replace('\\', '/').TrimStart('/');

        if (normalized.Length == 0)
            throw new PermanentJobException($"{fieldName} '{key}' is not a valid object key.");

        if (normalized.Length > MaxKeyLength)
            throw new PermanentJobException($"{fieldName} is longer than {MaxKeyLength} characters.");

        if (normalized.Any(char.IsControl))
            throw new PermanentJobException($"{fieldName} contains control characters.");

        return normalized;
    }

    /// <summary>
    /// Normalizes a prefix the same way as a key. Null or blank becomes the empty prefix (the whole bucket).
    /// </summary>
    public static string NormalizePrefix(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            return string.Empty;

        var normalized = prefix.Trim().Replace('\\', '/').TrimStart('/');

        if (normalized.Length > MaxKeyLength || normalized.Any(char.IsControl))
            throw new PermanentJobException($"Prefix '{prefix}' is not valid.");

        return normalized;
    }

    /// <summary>
    /// The part of a key after the prefix.
    /// </summary>
    public static string Relative(string key, string prefix)
        => !string.IsNullOrEmpty(prefix) && key.StartsWith(prefix, StringComparison.Ordinal) ? key[prefix.Length..] : key;

    /// <summary>
    /// Whether a listed key belongs to the result: inside the prefix, at the right depth and matching the glob.
    /// </summary>
    public static bool Matches(string key, string prefix, StorageGlob glob, bool recursive)
    {
        if (!key.StartsWith(prefix ?? string.Empty, StringComparison.Ordinal))
            return false;

        var relative = Relative(key, prefix);

        if (!recursive && relative.TrimEnd('/').Contains('/'))
            return false;

        return glob == null || glob.IsMatch(relative);
    }

    /// <summary>
    /// Last segment of a key.
    /// </summary>
    public static string FileName(string key)
    {
        var trimmed = key.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');

        return slash < 0 ? trimmed : trimmed[(slash + 1)..];
    }

    /// <summary>
    /// Destination key of a single-object copy: empty keeps the source key, a value ending in "/" puts the source's file name
    /// under it, anything else is the key itself.
    /// </summary>
    public static string DestinationKeyForSingle(string sourceKey, string destinationKey)
    {
        if (string.IsNullOrWhiteSpace(destinationKey))
            return sourceKey;

        var normalized = destinationKey.Trim().Replace('\\', '/').TrimStart('/');

        return normalized.Length == 0 || normalized.EndsWith('/') ? normalized + FileName(sourceKey) : NormalizeKey(normalized, "Destination key");
    }

    /// <summary>
    /// Destination key of an object copied in prefix mode: the destination prefix followed by the part of the key after the
    /// source prefix.
    /// </summary>
    public static string DestinationKeyForPrefix(string sourceKey, string sourcePrefix, string destinationPrefix)
        => NormalizeKey(NormalizePrefix(destinationPrefix) + Relative(sourceKey, sourcePrefix), "Destination key");

    /// <summary>
    /// Validates a bucket or container name. Only the parts the providers share are checked.
    /// </summary>
    public static string NormalizeBucket(string bucket)
    {
        var trimmed = bucket?.Trim();

        if (string.IsNullOrEmpty(trimmed))
            throw new PermanentJobException("Bucket is required: set it in the job data or as the connection's DefaultBucket.");

        if (trimmed.Length > 222 || trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Any(char.IsWhiteSpace) || trimmed.Any(char.IsControl))
            throw new PermanentJobException($"Bucket '{bucket}' is not a valid bucket or container name.");

        return trimmed;
    }

    /// <summary>
    /// A path inside the working directory. Absolute paths and paths that leave the directory are refused.
    /// </summary>
    public static string ResolveLocalPath(string workingDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new PermanentJobException("LocalPath is required.");

        if (string.IsNullOrWhiteSpace(workingDirectory))
            throw new PermanentJobException("The worker has no WorkingDirectory configured.");

        var normalized = relativePath.Trim().Replace('\\', '/');

        if (Path.IsPathRooted(normalized) || normalized.StartsWith('/') || (normalized.Length >= 2 && normalized[1] == ':'))
            throw new PermanentJobException($"LocalPath '{relativePath}' must be relative to the worker's working directory.");

        var root = Path.GetFullPath(workingDirectory);
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, normalized));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (!full.StartsWith(rootWithSeparator, comparison))
            throw new PermanentJobException($"LocalPath '{relativePath}' leaves the worker's working directory.");

        return full;
    }

    /// <summary>
    /// Path relative to the working directory, with forward slashes, for results.
    /// </summary>
    public static string ToRelativePath(string workingDirectory, string fullPath)
        => Path.GetRelativePath(Path.GetFullPath(workingDirectory), fullPath).Replace('\\', '/');

    /// <summary>
    /// The object URI a result reports, for example s3://bucket/key.
    /// </summary>
    public static string ObjectUri(StorageProviderType provider, string bucket, string key) => provider switch
    {
        StorageProviderType.S3 => $"s3://{bucket}/{key}",
        StorageProviderType.GoogleCloudStorage => $"gs://{bucket}/{key}",
        StorageProviderType.AzureBlob => $"azure://{bucket}/{key}",
        _ => $"{bucket}/{key}"
    };
}

/// <summary>
/// Limits on what one job may do.
/// </summary>
public static class StorageLimits
{
    /// <summary>
    /// The smaller of what the job asks for and the worker's ceiling. Zero or negative requests get the ceiling.
    /// </summary>
    public static int Effective(int requested, int hardLimit)
    {
        if (hardLimit <= 0)
            return requested > 0 ? requested : int.MaxValue;

        return requested <= 0 ? hardLimit : Math.Min(requested, hardLimit);
    }

    /// <summary>
    /// Validity of a presigned URL.
    /// </summary>
    public static TimeSpan PresignExpiry(int requestedSeconds, int maxSeconds)
    {
        if (requestedSeconds <= 0)
            throw new PermanentJobException("ExpirySeconds must be positive.");

        if (maxSeconds > 0 && requestedSeconds > maxSeconds)
            throw new PermanentJobException($"ExpirySeconds {requestedSeconds} is over this worker's limit of {maxSeconds}.");

        return TimeSpan.FromSeconds(requestedSeconds);
    }

    /// <summary>
    /// Checks a prefix delete before anything is listed.
    /// </summary>
    public static void EnsurePrefixDeleteAllowed(StorageDeleteJobData data, string normalizedPrefix)
    {
        if (!data.ConfirmDelete && !data.DryRun)
            throw new PermanentJobException("Deleting by prefix needs ConfirmDelete = true (or DryRun = true to preview).");

        if (normalizedPrefix.Length == 0 && !data.AllowEntireBucket)
            throw new PermanentJobException("An empty prefix deletes from the whole bucket: set AllowEntireBucket = true to allow it.");
    }

    /// <summary>
    /// Fails when more objects matched than the job may touch. Called before any object is changed.
    /// </summary>
    public static void EnsureWithinLimit(int matched, int limit, string operation)
    {
        if (matched > limit)
            throw new PermanentJobException($"{operation} matched more than {limit} object(s); nothing was changed. Narrow the prefix or glob, or raise MaxObjects (the worker caps it with MaxObjectsPerJob).");
    }

    /// <summary>
    /// Decodes inline upload content and checks its size.
    /// </summary>
    public static byte[] DecodeInlineContent(string content, InlineContentEncoding encoding, long maxBytes)
    {
        content ??= string.Empty;

        byte[] bytes;

        if (encoding == InlineContentEncoding.Base64)
        {
            try
            {
                bytes = Convert.FromBase64String(content);
            }
            catch (FormatException ex)
            {
                throw new PermanentJobException("Content is not valid Base64.", ex);
            }
        }
        else
            bytes = Encoding.UTF8.GetBytes(content);

        if (maxBytes > 0 && bytes.LongLength > maxBytes)
            throw new PermanentJobException($"Inline content is {bytes.LongLength} bytes, over this worker's limit of {maxBytes}. Use Source = Url or LocalFile for larger content.");

        return bytes;
    }

    /// <summary>
    /// Whether a provider status code will fail again on retry.
    /// </summary>
    public static bool IsPermanentStatus(int statusCode) => statusCode is 400 or 401 or 403 or 404 or 405 or 409 or 411 or 412 or 413 or 416;
}

/// <summary>
/// Content type from a file extension, for uploads that give none.
/// </summary>
public static class ContentTypes
{
    private static readonly Dictionary<string, string> _byExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = "text/plain",
        [".log"] = "text/plain",
        [".csv"] = "text/csv",
        [".tsv"] = "text/tab-separated-values",
        [".json"] = "application/json",
        [".ndjson"] = "application/x-ndjson",
        [".jsonl"] = "application/x-ndjson",
        [".xml"] = "application/xml",
        [".yaml"] = "application/yaml",
        [".yml"] = "application/yaml",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".css"] = "text/css",
        [".js"] = "text/javascript",
        [".md"] = "text/markdown",
        [".pdf"] = "application/pdf",
        [".zip"] = "application/zip",
        [".gz"] = "application/gzip",
        [".tar"] = "application/x-tar",
        [".parquet"] = "application/vnd.apache.parquet",
        [".avro"] = "application/avro",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".mp4"] = "video/mp4",
        [".mp3"] = "audio/mpeg",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
    };

    /// <summary>
    /// The content type for a key, or application/octet-stream.
    /// </summary>
    public static string Guess(string key)
        => _byExtension.TryGetValue(Path.GetExtension(key ?? string.Empty), out var type) ? type : "application/octet-stream";
}
