using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScriptWorker.Jobs;

/// <summary>
/// Job data for running inline code.
/// </summary>
/// <remarks>
/// Values in <see cref="Environment"/>, <see cref="Arguments"/> and <see cref="InputFiles"/> may hold
/// <c>{{secret:name}}</c> references; Milvaion puts the secret in only when it sends the job to this worker.
/// </remarks>
[JobDataForm("script")]
public class ScriptJobData
{
    /// <summary>
    /// Language of <see cref="Code"/>.
    /// </summary>
    [Required]
    [DefaultValue(ScriptLanguage.Python)]
    [Description("Language of the code: Python, Node, PowerShell, Bash, Sh or CSharp")]
    public ScriptLanguage Language { get; set; } = ScriptLanguage.Python;

    /// <summary>
    /// The code to run. It is saved as <c>main.py</c>, <c>main.js</c>, <c>main.ps1</c>, <c>main.sh</c> or <c>main.cs</c>
    /// in the run's working folder and started with the language's interpreter.
    /// </summary>
    [Description("Code to run. Print a line ::milvaion-output::{\"key\": value} or write $MILVAION_OUTPUTS_FILE (a JSON object) to return outputs.")]
    [CodeEditor(EditorKinds.Python, Selectable = true)]
    public string Code { get; set; }

    /// <summary>
    /// Shell lines run in order instead of starting <see cref="Code"/> directly, like Kestra's Commands tasks. Code, if
    /// set, is still saved, so a line can run it (<c>python main.py --flag</c>). The run stops at the first line that fails.
    /// </summary>
    [Description("Shell lines run in order instead of starting the code directly (optional). The run stops at the first failing line.")]
    public List<string> Commands { get; set; }

    /// <summary>
    /// Packages installed before the code runs: pip requirement specifiers for Python (<c>requests==2.32.3</c>),
    /// npm package specs for Node (<c>lodash@4</c>), NuGet <c>Id@Version</c> for C# (<c>Humanizer@2.14.1</c>).
    /// </summary>
    [Description("Packages to install first: pip specs for Python (requests==2.32.3), npm specs for Node (lodash@4), NuGet Id@Version for C#")]
    public List<string> Dependencies { get; set; }

    /// <summary>
    /// Environment variables of the run. Names starting with <c>MILVAION_</c> are reserved.
    /// </summary>
    [Description("Environment variables, e.g. { \"API_TOKEN\": \"{{secret:api-token}}\" }")]
    public Dictionary<string, string> Environment { get; set; }

    /// <summary>
    /// Files written to the working folder before the run, by relative path. Paths may contain folders
    /// (<c>data/input.csv</c>) but no segment may start with a dot.
    /// </summary>
    [Description("Files written to the working folder before the run, path -> content, e.g. { \"data/input.csv\": \"a,b\\n1,2\" }")]
    public Dictionary<string, string> InputFiles { get; set; }

    /// <summary>
    /// Command-line arguments passed to the code. Each item is one argument; nothing is parsed by a shell.
    /// </summary>
    [Description("Arguments passed to the code, one item per argument (not used with Commands)")]
    public List<string> Arguments { get; set; }

    /// <summary>
    /// Where the code runs: <c>Docker</c> (a new container per run) or <c>Process</c> (directly on the worker, only if
    /// the worker allows it).
    /// </summary>
    [DefaultValue(ScriptRunnerKind.Docker)]
    [Description("Docker: a new container per run (default). Process: directly on the worker's machine, only if the worker allows it.")]
    public ScriptRunnerKind Runner { get; set; } = ScriptRunnerKind.Docker;

    /// <summary>
    /// Container image to use instead of the worker's image for the language. Only accepted if the worker allows
    /// custom images.
    /// </summary>
    [Description("Container image instead of the worker's default for the language (only if the worker allows custom images)")]
    public string Image { get; set; }

    /// <summary>
    /// Whether the container may use the network. Installing dependencies needs it.
    /// </summary>
    [DefaultValue(true)]
    [Description("Give the container network access (needed to install dependencies)")]
    public bool NetworkEnabled { get; set; } = true;

    /// <summary>
    /// CPUs for the container, e.g. 0.5 or 2. 0 = the worker's default.
    /// </summary>
    [DefaultValue(0)]
    [Description("CPUs for the container, e.g. 0.5 or 2 (0 = worker default)")]
    public double CpuLimit { get; set; }

    /// <summary>
    /// Memory for the container, e.g. <c>256m</c> or <c>2g</c>. Empty = the worker's default.
    /// </summary>
    [Description("Memory for the container, e.g. 256m or 2g (empty = worker default)")]
    public string MemoryLimit { get; set; }

    /// <summary>
    /// Seconds the run may take before it is stopped. 0 = only the consumer's execution timeout applies.
    /// </summary>
    [DefaultValue(0)]
    [Description("Seconds before the run is stopped (0 = only the job's execution timeout)")]
    public int TimeoutSeconds { get; set; }
}

/// <summary>
/// Languages a script can be written in.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScriptLanguage
{
    /// <summary>
    /// Python 3, started with <c>python main.py</c>.
    /// </summary>
    Python,

    /// <summary>
    /// Node.js, started with <c>node main.js</c>.
    /// </summary>
    Node,

    /// <summary>
    /// PowerShell 7, started with <c>pwsh -File main.ps1</c>.
    /// </summary>
    PowerShell,

    /// <summary>
    /// Bash, started with <c>bash main.sh</c>.
    /// </summary>
    Bash,

    /// <summary>
    /// POSIX shell, started with <c>sh main.sh</c>.
    /// </summary>
    Sh,

    /// <summary>
    /// C# file-based app, started with <c>dotnet run main.cs</c> (.NET 10 SDK or later).
    /// </summary>
    CSharp
}

/// <summary>
/// Where a script runs.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScriptRunnerKind
{
    /// <summary>
    /// A new container per run.
    /// </summary>
    Docker,

    /// <summary>
    /// Directly on the worker's machine.
    /// </summary>
    Process
}

/// <summary>
/// Result of a script run.
/// </summary>
public class ScriptResult
{
    /// <summary>
    /// Exit code of the script.
    /// </summary>
    public int ExitCode { get; set; }

    /// <summary>
    /// Values the script returned through <c>::milvaion-output::</c> lines or the outputs file. Workflow steps can use them.
    /// </summary>
    public Dictionary<string, JsonElement> Outputs { get; set; } = [];

    /// <summary>
    /// The end of the standard output.
    /// </summary>
    public string Output { get; set; }

    /// <summary>
    /// How long the run took, including installing dependencies.
    /// </summary>
    public long DurationMs { get; set; }

    /// <summary>
    /// Runner the script ran with.
    /// </summary>
    public string Runner { get; set; }

    /// <summary>
    /// Container image, for the Docker runner.
    /// </summary>
    public string Image { get; set; }
}
