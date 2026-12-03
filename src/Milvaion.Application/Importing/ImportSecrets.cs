using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Importing;

/// <summary>
/// Finds credentials in imported content and puts <c>{{secret:name}}</c> references in their place. The values are
/// never stored, returned or logged: the plan lists only the names of the secrets to create and where each was found.
/// </summary>
public sealed partial class ImportSecrets(string source)
{
    private readonly Dictionary<string, ImportSecretRequirement> _required = new(StringComparer.Ordinal);

    // A value used in several places gets one name. Only a hash of the value is kept, and only while planning.
    private readonly Dictionary<string, string> _nameByValueHash = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _valueHashByName = new(StringComparer.Ordinal);

    /// <summary>
    /// The secrets referred to so far.
    /// </summary>
    public List<ImportSecretRequirement> Required => [.. _required.Values.OrderBy(s => s.Name, StringComparer.Ordinal)];

    /// <summary>
    /// Whether <paramref name="key"/> names something that holds a credential: a password, token, key or signature.
    /// </summary>
    public static bool IsSensitiveKey(string key) => !string.IsNullOrWhiteSpace(key) && SensitiveKey().IsMatch(CamelCase().Replace(key, "$1_$2"));

    /// <summary>
    /// A text with the credentials in it replaced by "***", for names and summaries. Registers nothing.
    /// </summary>
    public static string Mask(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var masked = new ImportSecrets("mask").ScrubCommandLine(text, string.Empty, null);

        return MaskedReference().Replace(masked, "***");
    }

    /// <summary>
    /// Whether <paramref name="value"/> looks like a credential on its own: an Authorization value, a JWT, or a known
    /// token format.
    /// </summary>
    public static bool LooksLikeCredential(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 8 || value.Contains("{{", StringComparison.Ordinal))
            return false;

        return KnownToken().IsMatch(value.Trim());
    }

    /// <summary>
    /// A reference to a secret that holds <paramref name="value"/>, registered under a name made of
    /// <paramref name="nameParts"/>. Returns the value unchanged when it is empty, an expression or already a reference.
    /// </summary>
    /// <param name="value">The credential. Never stored.</param>
    /// <param name="foundIn">Where it was found, for the plan. Must not contain the value.</param>
    /// <param name="itemKey">Key of the plan item.</param>
    /// <param name="nameParts">Parts of the secret name.</param>
    public string Replace(string value, string foundIn, string itemKey, params string[] nameParts)
    {
        if (string.IsNullOrEmpty(value) || value.Contains("{{", StringComparison.Ordinal))
            return value;

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        if (!_nameByValueHash.TryGetValue(hash, out var name))
        {
            name = Unique(SecretName([source, .. nameParts]), hash);
            _nameByValueHash[hash] = name;
        }

        Register(name, foundIn, itemKey);

        return Reference(name);
    }

    /// <summary>
    /// Registers a secret the source already refers to by name (an n8n credential, a Kestra <c>secret('X')</c>, a
    /// Kubernetes secretKeyRef) and returns the reference.
    /// </summary>
    public string Named(string sourceName, string foundIn, string itemKey)
    {
        var name = SecretName([source, sourceName]);

        Register(name, foundIn, itemKey);

        return Reference(name);
    }

    /// <summary>
    /// Records that an item uses a secret reference made earlier.
    /// </summary>
    public void Use(string reference, string itemKey)
    {
        var match = MaskedReference().Match(reference ?? string.Empty);

        if (match.Success && _required.ContainsKey(match.Value[9..^2]))
            Register(match.Value[9..^2], null, itemKey);
    }

    /// <summary>
    /// Replaces credentials in every property of an object whose name is sensitive, and every value that looks like a
    /// credential, recursively.
    /// </summary>
    public void ScrubObject(JsonNode node, string foundIn, string itemKey, params string[] nameParts)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj.ToList())
                {
                    if (value is JsonValue && value.Text() is { } text)
                    {
                        if ((IsSensitiveKey(key) && text.Length > 0 && !IsHarmless(text)) || LooksLikeCredential(text))
                            obj[key] = Replace(text, $"{foundIn}.{key}", itemKey, [.. nameParts, key]);
                        else if (ConnectionPassword().IsMatch(text))
                            obj[key] = ScrubConnectionString(text, $"{foundIn}.{key}", itemKey, [.. nameParts, key]);
                        else if (text.Contains("://", StringComparison.Ordinal))
                            obj[key] = ScrubUrl(text, $"{foundIn}.{key}", itemKey, nameParts);
                    }
                    else
                    {
                        ScrubObject(value, $"{foundIn}.{key}", itemKey, [.. nameParts, key]);
                    }
                }

                break;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue && array[i].Text() is { } text)
                    {
                        if (LooksLikeCredential(text))
                            array[i] = Replace(text, $"{foundIn}[{i}]", itemKey, nameParts);
                        else if (ConnectionPassword().IsMatch(text))
                            array[i] = ScrubConnectionString(text, $"{foundIn}[{i}]", itemKey, nameParts);
                        else if (text.Contains("://", StringComparison.Ordinal))
                            array[i] = ScrubUrl(text, $"{foundIn}[{i}]", itemKey, nameParts);
                    }
                    else
                    {
                        ScrubObject(array[i], $"{foundIn}[{i}]", itemKey, nameParts);
                    }
                }

                break;
        }
    }

    /// <summary>
    /// Replaces a password in the user part of a URL and the values of query parameters with sensitive names.
    /// </summary>
    public string ScrubUrl(string url, string foundIn, string itemKey, params string[] nameParts)
    {
        if (string.IsNullOrEmpty(url))
            return url;

        var result = UserInfo().Replace(url, m =>
        {
            var password = m.Groups["password"].Value;

            if (password.Length == 0 || password.Contains("{{", StringComparison.Ordinal))
                return m.Value;

            return $"{m.Groups["scheme"].Value}{m.Groups["user"].Value}:{Replace(password, $"{foundIn} (password in the address)", itemKey, [.. nameParts, "password"])}@";
        });

        return QueryParameter().Replace(result, m =>
        {
            var name = m.Groups["name"].Value;
            var value = m.Groups["value"].Value;

            if (!IsSensitiveKey(name) || value.Length == 0 || value.Contains("{{", StringComparison.Ordinal))
                return m.Value;

            return $"{m.Groups["sep"].Value}{name}={Replace(Uri.UnescapeDataString(value), $"{foundIn} (query parameter {name})", itemKey, [.. nameParts, name])}";
        });
    }

    /// <summary>
    /// Replaces the password of an ADO.NET or key=value connection string.
    /// </summary>
    public string ScrubConnectionString(string connectionString, string foundIn, string itemKey, params string[] nameParts)
    {
        if (string.IsNullOrEmpty(connectionString))
            return connectionString;

        var scrubbed = ConnectionPassword().Replace(connectionString, m =>
            $"{m.Groups["key"].Value}={Replace(m.Groups["value"].Value, $"{foundIn} (password)", itemKey, [.. nameParts, "password"])}");

        return ScrubUrl(scrubbed, foundIn, itemKey, nameParts);
    }

    /// <summary>
    /// Replaces credentials in a command line: <c>-u user:password</c>, <c>-H "Authorization: …"</c>, <c>--password=…</c>,
    /// and passwords in URLs.
    /// </summary>
    public string ScrubCommandLine(string line, string foundIn, string itemKey, params string[] nameParts)
    {
        if (string.IsNullOrEmpty(line))
            return line;

        var result = CommandOption().Replace(line, m =>
        {
            var option = m.Groups["option"].Value;
            var value = m.Groups["value"].Value.Trim('"', '\'');

            if (!IsSensitiveKey(option.TrimStart('-')) || value.Length == 0 || value.StartsWith('$'))
                return m.Value;

            return $"{m.Groups["lead"].Value}{option}{m.Groups["sep"].Value}{Replace(value, $"{foundIn} ({option})", itemKey, [.. nameParts, option.TrimStart('-')])}";
        });

        result = CurlUser().Replace(result, m =>
        {
            var password = m.Groups["password"].Value;

            return password.Length == 0 || password.StartsWith('$')
                ? m.Value
                : $"{m.Groups["lead"].Value}{m.Groups["user"].Value}:{Replace(password, $"{foundIn} (-u password)", itemKey, [.. nameParts, "password"])}{m.Groups["quote"].Value}";
        });

        result = AuthHeader().Replace(result, m =>
        {
            var value = m.Groups["value"].Value;

            return value.StartsWith('$') ? m.Value : $"{m.Groups["lead"].Value}{Replace(value, $"{foundIn} ({m.Groups["name"].Value} header)", itemKey, [.. nameParts, m.Groups["name"].Value])}";
        });

        result = EnvAssignment().Replace(result, m =>
        {
            var name = m.Groups["name"].Value;
            var value = m.Groups["value"].Value.Trim('"', '\'');

            return !IsSensitiveKey(name) || value.Length == 0 || value.StartsWith('$')
                ? m.Value
                : $"{m.Groups["lead"].Value}{name}={Replace(value, $"{foundIn} ({name})", itemKey, [.. nameParts, name])}";
        });

        return ScrubUrl(result, foundIn, itemKey, nameParts);
    }

    /// <summary>
    /// Marks the secrets the project already has.
    /// </summary>
    public void MarkExisting(ISet<string> existingNames)
    {
        foreach (var secret in _required.Values)
            secret.Exists = existingNames.Contains(secret.Name);
    }

    /// <summary>
    /// A secret name from parts: lower case, letters, digits, '.', '_' and '-', at most 100 characters.
    /// </summary>
    public static string SecretName(IEnumerable<string> parts)
    {
        var name = string.Join('-', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => SecretPart().Replace(p.Trim().ToLowerInvariant(), "-").Trim('-', '.', '_')).Where(p => p.Length > 0));

        name = Dashes().Replace(name, "-");

        if (name.Length == 0 || !char.IsAsciiLetterOrDigit(name[0]))
            name = "imported-" + name;

        return name.Length > 100 ? name[..100].TrimEnd('-', '.', '_') : name;
    }

    /// <summary>
    /// The reference job data uses.
    /// </summary>
    public static string Reference(string name) => $"{{{{secret:{name}}}}}";

    private static bool IsHarmless(string value) => value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase) || value.StartsWith('=') && !value.Contains(' ') && value.Length < 3;

    private string Unique(string name, string hash)
    {
        var candidate = name;

        for (var i = 2; _valueHashByName.TryGetValue(candidate, out var other) && other != hash; i++)
            candidate = $"{(name.Length > 95 ? name[..95] : name)}-{i}";

        _valueHashByName[candidate] = hash;

        return candidate;
    }

    private void Register(string name, string foundIn, string itemKey)
    {
        if (!_required.TryGetValue(name, out var secret))
            _required[name] = secret = new ImportSecretRequirement { Name = name, FoundIn = foundIn };

        if (itemKey != null && !secret.Items.Contains(itemKey))
            secret.Items.Add(itemKey);
    }

    [GeneratedRegex(@"(^|[^a-z])(pass(word|wd|phrase)?|pwd|secret|token|api[-_. ]?key|apikey|access[-_. ]?key|private[-_. ]?key|client[-_. ]?secret|auth(orization)?|credentials?|cookie|session[-_. ]?id|signature|sig|bearer|webhook[-_. ]?url|connection[-_. ]?string|dsn|x-api-key)($|[^a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveKey();

    [GeneratedRegex(@"^((Bearer|Basic|Token|Digest)\s+\S{6,}|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,}|(sk|pk|rk)[-_](live|test|proj)?[-_]?[A-Za-z0-9]{16,}|sk-ant-[A-Za-z0-9_-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|xox[abposr]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_-]{30,}|glpat-[A-Za-z0-9_-]{16,}|hooks\.slack\.com/services/\S+|https://hooks\.slack\.com/\S+|-----BEGIN [A-Z ]*PRIVATE KEY-----.*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"(?<scheme>[a-zA-Z][a-zA-Z0-9+.-]*://)(?<user>[^:/@\s]+):(?<password>[^@/\s]*)@")]
    private static partial Regex UserInfo();

    [GeneratedRegex(@"(?<sep>[?&])(?<name>[A-Za-z0-9_.\-]+)=(?<value>[^&#\s""']*)")]
    private static partial Regex QueryParameter();

    [GeneratedRegex(@"(?<key>(?i:password|pwd))\s*=\s*(?<value>[^;]+)")]
    private static partial Regex ConnectionPassword();

    [GeneratedRegex(@"(?<lead>(^|\s))(?<option>--?[A-Za-z][A-Za-z0-9_-]*)(?<sep>[= ])(?<value>""[^""]*""|'[^']*'|[^\s]+)")]
    private static partial Regex CommandOption();

    [GeneratedRegex(@"(?<lead>(^|\s)(-u|--user)\s+[""']?)(?<user>[^:\s""']+):(?<password>[^\s""']+)(?<quote>[""']?)")]
    private static partial Regex CurlUser();

    [GeneratedRegex(@"(?<lead>(?<name>Authorization|X-Api-Key|X-API-KEY|Api-Key|X-Auth-Token|Private-Token)\s*:\s*)(?<value>[^""'\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AuthHeader();

    [GeneratedRegex(@"(?<lead>(^|\s))(?<name>[A-Za-z_][A-Za-z0-9_]*)=(?<value>""[^""]*""|'[^']*'|[^\s]+)")]
    private static partial Regex EnvAssignment();

    [GeneratedRegex(@"[^a-z0-9._-]+")]
    private static partial Regex SecretPart();

    [GeneratedRegex(@"([a-z0-9])([A-Z])")]
    private static partial Regex CamelCase();

    [GeneratedRegex(@"\{\{secret:[^}]*\}\}")]
    private static partial Regex MaskedReference();

    [GeneratedRegex(@"-{2,}")]
    private static partial Regex Dashes();
}
