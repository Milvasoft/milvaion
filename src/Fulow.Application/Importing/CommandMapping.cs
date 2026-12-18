using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fulow.Application.Importing;

/// <summary>
/// A command for the Command worker: the job data of the job, and the definition to add to the worker's
/// configuration (<c>CommandWorker:Commands</c>), because the worker only runs commands it has been given.
/// </summary>
public sealed record CommandJob(string CommandName, JsonObject JobData, JsonObject Definition);

/// <summary>
/// Turns shell lines and container commands into HTTP worker or Command worker jobs.
/// </summary>
public static partial class CommandMapping
{
    /// <summary>Job type of the HTTP worker.</summary>
    public const string HttpJobName = "HttpRequestSenderJob";

    /// <summary>Job type of the Command worker.</summary>
    public const string CommandJobName = "CommandExecutionJob";

    /// <summary>Job of the Script worker.</summary>
    public const string ScriptJobName = "ScriptJob";

    /// <summary>Job type of the SQL worker.</summary>
    public const string SqlJobName = "SqlExecutionJob";

    /// <summary>
    /// Job of the built-in e-mail worker.
    /// </summary>
    public const string EmailJobName = "SendEmailJob";

    private static readonly HashSet<string> _quietOptions = ["-s", "-S", "-f", "-L", "--silent", "--show-error", "--fail", "--fail-with-body", "--location", "-sS", "-fsS", "-sSf", "-fsSL", "-sSL", "-fSs", "-sf", "-fs", "-sL", "-Ls", "-q", "--quiet", "-nv", "--no-verbose", "--compressed"];

    /// <summary>
    /// The HTTP job data of a shell line that is nothing but a curl or wget call of one address, or null.
    /// </summary>
    public static JsonObject TryHttp(string line, ImportSecrets secrets, string itemKey, string[] nameParts, List<ImportNote> notes)
    {
        var tokens = Tokenize(StripOutputRedirects(line));

        if (tokens == null || tokens.Count < 2)
            return null;

        var program = Path.GetFileName(tokens[0]);

        if (program is not ("curl" or "wget"))
            return null;

        string url = null;
        string method = null;
        string body = null;
        var headers = new JsonObject();
        JsonObject auth = null;
        int? timeout = null;
        var insecure = false;

        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];

            string Next() => i + 1 < tokens.Count ? tokens[++i] : null;

            (string Name, string Value) Split(string option) => option.Contains('=') ? (option[..option.IndexOf('=')], option[(option.IndexOf('=') + 1)..]) : (option, null);

            var (name, inline) = token.StartsWith("--", StringComparison.Ordinal) ? Split(token) : (token, null);

            switch (name)
            {
                case var q when _quietOptions.Contains(q):
                case "--spider" when program == "wget":
                    if (name == "--spider")
                        method = "HEAD";
                    break;
                case "-O" or "--output-document" or "-o" or "--output":
                    var target = inline ?? Next();
                    if (target is not ("-" or "/dev/null"))
                        return null;
                    break;
                case "-X" or "--request" or "--method":
                    method = (inline ?? Next())?.ToUpperInvariant();
                    break;
                case "-H" or "--header":
                    var header = inline ?? Next();
                    var colon = header?.IndexOf(':') ?? -1;
                    if (colon <= 0)
                        return null;
                    var headerName = header[..colon].Trim();
                    var headerValue = header[(colon + 1)..].Trim();
                    headers[headerName] = ImportSecrets.IsSensitiveKey(headerName) || ImportSecrets.LooksLikeCredential(headerValue)
                        ? secrets.Replace(headerValue, $"the {headerName} header", itemKey, [.. nameParts, headerName])
                        : headerValue;
                    break;
                case "-d" or "--data" or "--data-raw" or "--data-binary" or "--post-data" or "--json" or "--body-data":
                    body = inline ?? Next();
                    method ??= "POST";
                    if (name == "--json")
                        headers["Content-Type"] = "application/json";
                    break;
                case "-u" or "--user":
                    var user = inline ?? Next();
                    var separator = user?.IndexOf(':') ?? -1;
                    if (separator <= 0)
                        return null;
                    auth = new JsonObject
                    {
                        ["type"] = "Basic",
                        ["credential"] = user[..separator],
                        ["secret"] = secrets.Replace(user[(separator + 1)..], "the -u password", itemKey, [.. nameParts, "password"])
                    };
                    break;
                case "-m" or "--max-time" or "--timeout" or "-T":
                    if (int.TryParse(inline ?? Next(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                        timeout = seconds;
                    break;
                case "--retry" or "--tries" or "-t":
                    _ = inline ?? Next();
                    notes.Add(new ImportNote(ImportNoteLevel.Info, "The retry option of the command was dropped; the job's retries apply."));
                    break;
                case "-k" or "--insecure" or "--no-check-certificate":
                    insecure = true;
                    break;
                default:
                    if (token.StartsWith('-') || url != null || !Uri.TryCreate(token, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                        return null;
                    url = token;
                    break;
            }
        }

        if (url == null)
            return null;

        var jobData = new JsonObject
        {
            ["url"] = secrets.ScrubUrl(url, "the address", itemKey, nameParts),
            ["method"] = method ?? "GET",
        };

        if (headers.Count > 0)
            jobData["headers"] = headers;

        if (body != null)
        {
            var isJson = ImportParsing.LooksLikeJson(body);
            JsonNode content = body;

            if (isJson)
            {
                try
                {
                    content = JsonNode.Parse(body);
                    secrets.ScrubObject(content, "the request body", itemKey, nameParts);
                }
                catch (System.Text.Json.JsonException)
                {
                    isJson = false;
                }
            }

            jobData["body"] = new JsonObject { ["type"] = isJson ? "Json" : "Text", ["content"] = content };
        }

        if (auth != null)
            jobData["authentication"] = auth;

        if (timeout != null)
            jobData["timeoutSeconds"] = timeout;

        if (insecure)
        {
            jobData["ignoreSslErrors"] = true;
            notes.Add(new ImportNote(ImportNoteLevel.Attention, "The command skipped TLS certificate checks; the job does too (ignoreSslErrors). Turn it off if the server has a valid certificate."));
        }

        return jobData;
    }

    /// <summary>
    /// A shell line for the Command worker: run with <c>/bin/sh -c</c>. Credentials in the line become parameters
    /// that the job data fills from secrets, and the line reads them from <c>$FULOW_PARAM_…</c>.
    /// </summary>
    public static CommandJob Shell(string commandName, string line, IReadOnlyDictionary<string, string> environment, string description,
                                   ImportSecrets secrets, string itemKey, string[] nameParts)
    {
        var scrubbed = secrets.ScrubCommandLine(line, "the command", itemKey, nameParts);
        var parameters = new JsonObject();
        var definitionParameters = new JsonObject();

        scrubbed = SecretReference().Replace(scrubbed, m =>
        {
            var parameter = ParameterName(LastPart(m.Groups["name"].Value), parameters);

            parameters[parameter] = m.Value;
            definitionParameters[parameter] = new JsonObject { ["Required"] = true, ["Description"] = "Filled from a secret by the job data." };

            return $"\"$FULOW_PARAM_{parameter.ToUpperInvariant()}\"";
        });

        // The worker puts parameters into arguments with {name}; braces of the shell line itself are doubled.
        scrubbed = scrubbed.Replace("{", "{{").Replace("}", "}}");

        var definition = new JsonObject
        {
            ["Description"] = description,
            ["FileName"] = "/bin/sh",
            ["Arguments"] = new JsonArray("-c", scrubbed),
        };

        AddEnvironment(definition, definitionParameters, parameters, environment, secrets, itemKey, nameParts);

        if (definitionParameters.Count > 0)
            definition["Parameters"] = definitionParameters;

        var jobData = new JsonObject { ["command"] = commandName };

        if (parameters.Count > 0)
            jobData["parameters"] = parameters;

        return new CommandJob(commandName, jobData, definition);
    }

    /// <summary>
    /// A program and its arguments for the Command worker, started without a shell (Kubernetes containers).
    /// </summary>
    public static CommandJob Exec(string commandName, IReadOnlyList<string> argv, IReadOnlyDictionary<string, string> environment, string workingDirectory, string description,
                                  ImportSecrets secrets, string itemKey, string[] nameParts)
    {
        var parameters = new JsonObject();
        var definitionParameters = new JsonObject();
        var arguments = new JsonArray();

        foreach (var argument in argv.Skip(1))
        {
            var scrubbed = secrets.ScrubCommandLine(argument, "the arguments", itemKey, nameParts);

            // Inside an argument a parameter is inserted with {name}; literal braces are doubled.
            scrubbed = scrubbed.Replace("{", "{{").Replace("}", "}}");
            scrubbed = SecretReferenceEscaped().Replace(scrubbed, m =>
            {
                var parameter = ParameterName(LastPart(m.Groups["name"].Value), parameters);

                parameters[parameter] = $"{{{{secret:{m.Groups["name"].Value}}}}}";
                definitionParameters[parameter] = new JsonObject { ["Required"] = true, ["Description"] = "Filled from a secret by the job data." };

                return $"{{{parameter}}}";
            });

            arguments.Add(scrubbed);
        }

        var definition = new JsonObject
        {
            ["Description"] = description,
            ["FileName"] = argv[0],
            ["Arguments"] = arguments,
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
            definition["WorkingDirectory"] = workingDirectory;

        AddEnvironment(definition, definitionParameters, parameters, environment, secrets, itemKey, nameParts);

        if (definitionParameters.Count > 0)
            definition["Parameters"] = definitionParameters;

        var jobData = new JsonObject { ["command"] = commandName };

        if (parameters.Count > 0)
            jobData["parameters"] = parameters;

        return new CommandJob(commandName, jobData, definition);
    }

    /// <summary>
    /// The <c>CommandWorker</c> configuration section with the given commands, for appsettings.json.
    /// </summary>
    public static string ConfigurationFile(IEnumerable<CommandJob> commands)
    {
        var map = new JsonObject();

        foreach (var command in commands.GroupBy(c => c.CommandName).Select(g => g.First()))
            map[command.CommandName] = command.Definition.DeepClone();

        var root = new JsonObject { ["CommandWorker"] = new JsonObject { ["Commands"] = map } };

        return root.ToJsonString(ImportNames.Json);
    }

    /// <summary>
    /// A command name: lower case letters, digits and dashes.
    /// </summary>
    public static string CommandName(params string[] parts)
    {
        var name = string.Join('-', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => NonName().Replace(p.ToLowerInvariant(), "-").Trim('-')));

        name = DashRun().Replace(name, "-").Trim('-');

        if (name.Length == 0)
            name = "imported-command";

        return name.Length > 80 ? name[..80].TrimEnd('-') : name;
    }

    /// <summary>
    /// Splits a shell line into words the way sh does for quotes and backslashes. Returns null when the line uses
    /// anything else of the shell: pipes, lists, redirections, substitutions or globbing.
    /// </summary>
    public static List<string> Tokenize(string line)
    {
        if (line == null)
            return null;

        var tokens = new List<string>();
        var current = new StringBuilder();
        var inToken = false;
        char? quote = null;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];

            if (quote == '\'')
            {
                if (c == '\'')
                    quote = null;
                else
                    current.Append(c);

                continue;
            }

            if (quote == '"')
            {
                if (c == '"')
                    quote = null;
                else if (c == '\\' && i + 1 < line.Length && line[i + 1] is '"' or '\\' or '$' or '`')
                    current.Append(line[++i]);
                else if (c is '$' or '`')
                    return null;
                else
                    current.Append(c);

                continue;
            }

            switch (c)
            {
                case '\'' or '"':
                    quote = c;
                    inToken = true;
                    break;
                case '\\' when i + 1 < line.Length:
                    current.Append(line[++i]);
                    inToken = true;
                    break;
                case ' ' or '\t':
                    if (inToken)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                        inToken = false;
                    }

                    break;
                case '|' or '&' or ';' or '<' or '>' or '$' or '`' or '(' or ')':
                    return null;
                case '*' or '?' or '~' or '#' when !inToken:
                    return null;
                default:
                    current.Append(c);
                    inToken = true;
                    break;
            }
        }

        if (quote != null)
            return null;

        if (inToken)
            tokens.Add(current.ToString());

        return tokens;
    }

    private static string StripOutputRedirects(string line) => OutputRedirect().Replace(line.Trim(), string.Empty).Trim();

    private static void AddEnvironment(JsonObject definition, JsonObject definitionParameters, JsonObject parameters, IReadOnlyDictionary<string, string> environment,
                                       ImportSecrets secrets, string itemKey, string[] nameParts)
    {
        if (environment is not { Count: > 0 })
            return;

        var env = new JsonObject();

        foreach (var (name, value) in environment)
        {
            if (value != null && value.StartsWith("{{secret:", StringComparison.Ordinal))
            {
                secrets.Use(value, itemKey);

                var parameter = ParameterName(name, parameters);

                parameters[parameter] = value;
                definitionParameters[parameter] = new JsonObject { ["Required"] = true, ["Description"] = $"Value of {name}, filled from a secret by the job data." };
                env[name] = $"{{{parameter}}}";
            }
            else if (ImportSecrets.IsSensitiveKey(name) || ImportSecrets.LooksLikeCredential(value))
            {
                var parameter = ParameterName(name, parameters);

                parameters[parameter] = secrets.Replace(value, $"the environment variable {name}", itemKey, [.. nameParts, name]);
                definitionParameters[parameter] = new JsonObject { ["Required"] = true, ["Description"] = $"Value of {name}, filled from a secret by the job data." };
                env[name] = $"{{{parameter}}}";
            }
            else
            {
                env[name] = (value ?? string.Empty).Replace("{", "{{").Replace("}", "}}");
            }
        }

        definition["Environment"] = env;
    }

    private static string LastPart(string secretName) => secretName[(secretName.LastIndexOf('-') + 1)..];

    private static string ParameterName(string from, JsonObject taken)
    {
        var name = NonParameter().Replace(from.ToLowerInvariant(), "_").Trim('_');

        if (name.Length == 0 || !char.IsAsciiLetter(name[0]))
            name = "p_" + name;

        if (name.Length > 40)
            name = name[..40];

        var candidate = name;

        for (var i = 2; taken.ContainsKey(candidate); i++)
            candidate = $"{name}_{i}";

        return candidate;
    }

    [GeneratedRegex(@"\{\{secret:(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)\}\}")]
    private static partial Regex SecretReference();

    [GeneratedRegex(@"\{\{\{\{secret:(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)\}\}\}\}")]
    private static partial Regex SecretReferenceEscaped();

    [GeneratedRegex(@"(\s+[12]?>>?\s*/dev/null|\s+2>&1|\s+>\s*/dev/null\s+2>&1|\s+&>\s*/dev/null)+\s*$")]
    private static partial Regex OutputRedirect();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonName();

    [GeneratedRegex(@"-{2,}")]
    private static partial Regex DashRun();

    [GeneratedRegex(@"[^a-z0-9_]+")]
    private static partial Regex NonParameter();
}
