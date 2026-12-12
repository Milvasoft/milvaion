using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using ScriptWorker.Jobs;
using ScriptWorker.Options;
using System.Text;
using System.Text.RegularExpressions;

namespace ScriptWorker.Services;

/// <summary>
/// One step of a run: a program with its arguments, or a shell line from the job's Commands.
/// </summary>
/// <param name="Tool">Tool key (<c>python</c>, <c>node</c>, <c>npm</c>, <c>pwsh</c>, <c>bash</c>, <c>sh</c>, <c>dotnet</c>); null for a shell line.</param>
/// <param name="Arguments">Arguments of the tool, one item per argument.</param>
/// <param name="ShellLine">A shell line, run as written.</param>
public sealed record ScriptStep(string Tool, IReadOnlyList<string> Arguments, string ShellLine)
{
    /// <summary>
    /// Whether this is a shell line.
    /// </summary>
    public bool IsShellLine => ShellLine != null;
}

/// <summary>
/// Everything a runner needs: the files to write, the steps to run and the environment.
/// </summary>
public sealed class ScriptPlan
{
    /// <summary>
    /// Folder of the run, as the code sees it (<c>/work</c> in a container).
    /// </summary>
    public string WorkDir { get; init; }

    /// <summary>
    /// Whether paths use <c>/</c> (always true in a container).
    /// </summary>
    public bool Posix { get; init; }

    /// <summary>
    /// Language of the code.
    /// </summary>
    public ScriptLanguage Language { get; init; }

    /// <summary>
    /// File the code is saved as, relative to <see cref="WorkDir"/>.
    /// </summary>
    public string MainFile { get; init; }

    /// <summary>
    /// Files to write, by path relative to <see cref="WorkDir"/> with <c>/</c> separators.
    /// </summary>
    public Dictionary<string, string> Files { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Steps, run in order; the run stops at the first that fails.
    /// </summary>
    public List<ScriptStep> Steps { get; init; } = [];

    /// <summary>
    /// Environment variables of every step.
    /// </summary>
    public Dictionary<string, string> Environment { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Full path of the outputs file.
    /// </summary>
    public string OutputsFile { get; init; }

    /// <summary>
    /// Whether packages are installed before the code runs, which needs network access.
    /// </summary>
    public bool HasDependencies { get; init; }

    /// <summary>
    /// Full path of a path relative to <see cref="WorkDir"/>.
    /// </summary>
    public string PathOf(string relative) => ScriptPlanBuilder.Combine(WorkDir, relative, Posix);
}

/// <summary>
/// Turns script job data into a <see cref="ScriptPlan"/>, refusing data the worker does not allow. Invalid job data
/// throws <see cref="PermanentJobException"/>, since retrying cannot fix it.
/// </summary>
public static partial class ScriptPlanBuilder
{
    /// <summary>
    /// Name of the outputs file in the working folder.
    /// </summary>
    public const string OutputsFileName = "outputs.json";

    /// <summary>
    /// Folder of the worker's own files (dependencies, run script, home) in the working folder.
    /// </summary>
    public const string InternalFolder = ".milvaion";

    /// <summary>
    /// Folder inside <see cref="InternalFolder"/> packages are installed into.
    /// </summary>
    public const string DependencyFolder = InternalFolder + "/deps";

    /// <summary>
    /// Home folder of the run inside a container.
    /// </summary>
    public const string HomeFolder = InternalFolder + "/home";

    private const int _maxDependencies = 100;
    private const int _maxArguments = 1000;
    private const int _maxCommands = 200;
    private const int _maxInputFiles = 500;

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*(/[A-Za-z0-9_][A-Za-z0-9_.\-]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex RelativePathRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VariableNameRegex();

    // No whitespace or control characters, and no leading dash, so a spec can never be read as an option.
    [GeneratedRegex(@"^[^\s\-][^\s]{0,255}$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageSpecRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]{0,127}(@[A-Za-z0-9_.*+\-]{1,64})?$", RegexOptions.CultureInvariant)]
    private static partial Regex NuGetSpecRegex();

    /// <summary>
    /// File the code of <paramref name="language"/> is saved as.
    /// </summary>
    public static string MainFileOf(ScriptLanguage language) => language switch
    {
        ScriptLanguage.Python => "main.py",
        ScriptLanguage.Node => "main.js",
        ScriptLanguage.PowerShell => "main.ps1",
        ScriptLanguage.Bash => "main.sh",
        ScriptLanguage.Sh => "main.sh",
        ScriptLanguage.CSharp => "main.cs",
        _ => throw new PermanentJobException($"Language '{language}' is not supported.")
    };

    /// <summary>
    /// Whether packages can be installed for <paramref name="language"/>.
    /// </summary>
    public static bool SupportsDependencies(ScriptLanguage language) => language is ScriptLanguage.Python or ScriptLanguage.Node or ScriptLanguage.CSharp;

    /// <summary>
    /// Builds the plan of a run in <paramref name="workDir"/>.
    /// </summary>
    /// <param name="data">Job data.</param>
    /// <param name="options">Worker options.</param>
    /// <param name="workDir">Folder of the run as the code sees it.</param>
    /// <param name="posix">Whether paths use <c>/</c>.</param>
    /// <param name="isContainer">Whether the run is in a container, which gets its own home folder.</param>
    public static ScriptPlan Build(ScriptJobData data, ScriptWorkerOptions options, string workDir, bool posix, bool isContainer)
    {
        if (data == null)
            throw new PermanentJobException("Job data is required.");

        if (!Enum.IsDefined(data.Language))
            throw new PermanentJobException($"Language '{data.Language}' is not supported.");

        var hasCode = !string.IsNullOrWhiteSpace(data.Code);
        var commands = (data.Commands ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();

        if (!hasCode && commands.Count == 0)
            throw new PermanentJobException("Set Code, Commands or both.");

        if (commands.Count > _maxCommands)
            throw new PermanentJobException($"At most {_maxCommands} commands are allowed.");

        if (commands.Count > 0 && data.Arguments?.Count > 0)
            throw new PermanentJobException("Arguments are passed to Code only; with Commands, put them in the command lines.");

        if (data.Arguments?.Count > _maxArguments)
            throw new PermanentJobException($"At most {_maxArguments} arguments are allowed.");

        if (data.Arguments?.Any(a => a == null) == true)
            throw new PermanentJobException("Arguments cannot be null.");

        foreach (var command in commands)
        {
            if (command.Contains('\0'))
                throw new PermanentJobException("Commands cannot contain NUL characters.");
        }

        var language = data.Language;
        var mainFile = MainFileOf(language);
        var dependencies = ValidateDependencies(data, options, language);
        var files = ValidateInputFiles(data, options, mainFile);
        var environment = BuildEnvironment(data, workDir, posix, isContainer, language, dependencies.Count > 0);

        var code = data.Code ?? string.Empty;

        // C# file-based apps take their packages and build properties as directives at the top of the file.
        if (language == ScriptLanguage.CSharp && (hasCode || dependencies.Count > 0))
        {
            var header = new StringBuilder();

            // A file-based app is published native (AOT) by default, which turns off reflection: JsonSerializer.Serialize
            // of an anonymous object, the usual way to print outputs, would fail at run time. A script sets it itself to keep AOT.
            if (!code.Contains("#:property PublishAot", StringComparison.OrdinalIgnoreCase))
                header.Append("#:property PublishAot=false\n");

            foreach (var dependency in dependencies)
            {
                var at = dependency.IndexOf('@');
                header.Append("#:package ").Append(at < 0 ? dependency + "@*" : dependency).Append('\n');
            }

            // A shebang has to stay the first line.
            var shebang = code.StartsWith("#!", StringComparison.Ordinal) ? code[..(code.IndexOf('\n') is var end and >= 0 ? end + 1 : code.Length)] : string.Empty;

            code = shebang + header + code[shebang.Length..];
        }

        if (hasCode || language == ScriptLanguage.CSharp && dependencies.Count > 0)
            files[mainFile] = code;

        var size = files.Sum(f => (long)Encoding.UTF8.GetByteCount(f.Value) + f.Key.Length);

        if (options.MaxInputBytes > 0 && size > options.MaxInputBytes)
            throw new PermanentJobException($"Code and input files take {size} bytes, more than the worker's limit of {options.MaxInputBytes}.");

        var steps = new List<ScriptStep>();

        switch (language)
        {
            case ScriptLanguage.Python when dependencies.Count > 0:
                steps.Add(new ScriptStep("python", ["-m", "pip", "install", "--quiet", "--disable-pip-version-check", "--no-input", "--target", Combine(workDir, DependencyFolder, posix), "--", .. dependencies], null));
                break;
            case ScriptLanguage.Node when dependencies.Count > 0:
                steps.Add(new ScriptStep("npm", ["install", "--no-audit", "--no-fund", "--no-save", "--loglevel=error", "--prefix", workDir, "--", .. dependencies], null));
                break;
        }

        if (commands.Count > 0)
        {
            steps.AddRange(commands.Select(c => new ScriptStep(null, [], c)));
        }
        else
        {
            var arguments = data.Arguments ?? [];

            steps.Add(language switch
            {
                ScriptLanguage.Python => new ScriptStep("python", [mainFile, .. arguments], null),
                ScriptLanguage.Node => new ScriptStep("node", [mainFile, .. arguments], null),
                ScriptLanguage.PowerShell => new ScriptStep("pwsh", ["-NoLogo", "-NoProfile", "-NonInteractive", "-File", mainFile, .. arguments], null),
                ScriptLanguage.Bash => new ScriptStep("bash", [mainFile, .. arguments], null),
                ScriptLanguage.Sh => new ScriptStep("sh", [mainFile, .. arguments], null),
                ScriptLanguage.CSharp => new ScriptStep("dotnet", ["run", mainFile, "--", .. arguments], null),
                _ => throw new PermanentJobException($"Language '{language}' is not supported.")
            });
        }

        return new ScriptPlan
        {
            WorkDir = workDir,
            Posix = posix,
            Language = language,
            MainFile = mainFile,
            Files = files,
            Steps = steps,
            Environment = environment,
            OutputsFile = Combine(workDir, OutputsFileName, posix),
            HasDependencies = dependencies.Count > 0,
        };
    }

    /// <summary>
    /// Joins a folder and a relative path with <c>/</c> separators.
    /// </summary>
    public static string Combine(string folder, string relative, bool posix)
    {
        if (posix)
            return folder.TrimEnd('/') + "/" + relative;

        return Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>
    /// Quotes <paramref name="value"/> for a POSIX shell: wraps it in single quotes, inside which nothing is special.
    /// </summary>
    public static string ShellQuote(string value) => "'" + (value ?? string.Empty).Replace("'", "'\\''") + "'";

    /// <summary>
    /// Renders the plan's steps as a POSIX shell script, for the container runner. Program steps are quoted word by
    /// word; command lines are written as the job gave them.
    /// </summary>
    public static string RenderShellScript(ScriptPlan plan)
    {
        var script = new StringBuilder();
        script.Append("set -e\n");
        script.Append("cd ").Append(ShellQuote(plan.WorkDir)).Append('\n');

        foreach (var step in plan.Steps)
        {
            if (step.IsShellLine)
            {
                script.Append(step.ShellLine.Replace("\r\n", "\n")).Append('\n');
                continue;
            }

            script.Append(ShellQuote(step.Tool));

            foreach (var argument in step.Arguments)
                script.Append(' ').Append(ShellQuote(argument));

            script.Append('\n');
        }

        return script.ToString();
    }

    private static List<string> ValidateDependencies(ScriptJobData data, ScriptWorkerOptions options, ScriptLanguage language)
    {
        var dependencies = (data.Dependencies ?? []).Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()).ToList();

        if (dependencies.Count == 0)
            return dependencies;

        if (!options.AllowDependencies)
            throw new PermanentJobException("This worker does not allow installing dependencies (Script:AllowDependencies is off).");

        if (!SupportsDependencies(language))
            throw new PermanentJobException($"Dependencies are supported for Python, Node and CSharp, not {language}. Install tools in a custom image instead.");

        if (dependencies.Count > _maxDependencies)
            throw new PermanentJobException($"At most {_maxDependencies} dependencies are allowed.");

        var pattern = language == ScriptLanguage.CSharp ? NuGetSpecRegex() : PackageSpecRegex();

        foreach (var dependency in dependencies)
        {
            if (!pattern.IsMatch(dependency))
            {
                throw new PermanentJobException(language == ScriptLanguage.CSharp
                    ? $"Dependency '{dependency}' is not a NuGet package as Id or Id@Version."
                    : $"Dependency '{dependency}' is not allowed: it may not start with '-' or contain spaces.");
            }
        }

        return dependencies;
    }

    private static Dictionary<string, string> ValidateInputFiles(ScriptJobData data, ScriptWorkerOptions options, string mainFile)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);

        if (data.InputFiles == null)
            return files;

        if (data.InputFiles.Count > _maxInputFiles)
            throw new PermanentJobException($"At most {_maxInputFiles} input files are allowed.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (path, content) in data.InputFiles)
        {
            var name = path?.Trim().Replace('\\', '/');

            if (string.IsNullOrEmpty(name) || name.Length > 255 || !RelativePathRegex().IsMatch(name))
                throw new PermanentJobException($"Input file '{path}' has an invalid path. Use a relative path of letters, digits, '.', '-', '_' and '/', with no segment starting with a dot.");

            if (string.Equals(name, mainFile, StringComparison.OrdinalIgnoreCase) || string.Equals(name, OutputsFileName, StringComparison.OrdinalIgnoreCase))
                throw new PermanentJobException($"Input file '{name}' would replace the worker's own '{name}'.");

            // Folders and files are compared case-insensitively, so the run behaves the same on every file system.
            if (!seen.Add(name))
                throw new PermanentJobException($"Input file '{name}' is given twice.");

            files[name] = content ?? string.Empty;
        }

        // A file cannot also be a folder of another file.
        foreach (var name in files.Keys)
        {
            if (files.Keys.Any(other => other.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)))
                throw new PermanentJobException($"Input file '{name}' is also used as a folder.");
        }

        return files;
    }

    private static Dictionary<string, string> BuildEnvironment(ScriptJobData data, string workDir, bool posix, bool isContainer, ScriptLanguage language, bool hasDependencies)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (name, value) in data.Environment ?? [])
        {
            if (string.IsNullOrEmpty(name) || !VariableNameRegex().IsMatch(name))
                throw new PermanentJobException($"Environment variable name '{name}' is invalid. Use letters, digits and '_', not starting with a digit.");

            if (name.StartsWith("MILVAION_", StringComparison.OrdinalIgnoreCase))
                throw new PermanentJobException($"Environment variable '{name}' is reserved; names starting with MILVAION_ are set by the worker.");

            if (value != null && value.Contains('\0'))
                throw new PermanentJobException($"Environment variable '{name}' contains a NUL character.");

            environment[name] = value ?? string.Empty;
        }

        environment["MILVAION_WORK_DIR"] = workDir;
        environment["MILVAION_OUTPUTS_FILE"] = Combine(workDir, OutputsFileName, posix);

        if (isContainer)
            environment["HOME"] = Combine(workDir, HomeFolder, posix);

        switch (language)
        {
            case ScriptLanguage.Python:
                environment["PYTHONUNBUFFERED"] = "1";
                environment["PYTHONDONTWRITEBYTECODE"] = "1";

                if (hasDependencies)
                {
                    var deps = Combine(workDir, DependencyFolder, posix);
                    environment["PYTHONPATH"] = environment.TryGetValue("PYTHONPATH", out var existing) && existing.Length > 0
                        ? deps + (posix ? ":" : ";") + existing
                        : deps;
                }

                break;
            case ScriptLanguage.Node:
                environment["NO_UPDATE_NOTIFIER"] = "1";
                environment["npm_config_update_notifier"] = "false";
                break;
            case ScriptLanguage.PowerShell:
                environment["POWERSHELL_TELEMETRY_OPTOUT"] = "1";
                break;
            case ScriptLanguage.CSharp:
                environment["DOTNET_NOLOGO"] = "1";
                environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
                environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";

                if (isContainer)
                    environment["DOTNET_CLI_HOME"] = Combine(workDir, HomeFolder, posix);

                break;
        }

        return environment;
    }
}
