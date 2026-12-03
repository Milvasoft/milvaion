namespace Milvaion.Application.Importing;

/// <summary>
/// The messages an import answers with when it cannot go on: resx keys, with their English text. The API translates
/// them into the language of the request; outside the API (tests, tools) the English text is the message.
/// </summary>
/// <remarks>
/// The notes of plan items are data of the plan (they are reported per item and stored in nothing that is translated
/// later) and stay English.
/// </remarks>
public static class ImportMessages
{
    public const string NoFiles = "Import.NoFiles";
    public const string TooManyFiles = "Import.TooManyFiles";
    public const string TooLarge = "Import.TooLarge";
    public const string TooManyItems = "Import.TooManyItems";
    public const string InvalidJson = "Import.InvalidJson";
    public const string InvalidYaml = "Import.InvalidYaml";
    public const string InvalidXml = "Import.InvalidXml";
    public const string TooDeep = "Import.TooDeep";
    public const string YamlAliases = "Import.YamlAliases";
    public const string YamlTags = "Import.YamlTags";
    public const string YamlKey = "Import.YamlKey";
    public const string YamlUnreadable = "Import.YamlUnreadable";
    public const string UnknownSource = "Import.UnknownSource";
    public const string NothingFound = "Import.NothingFound";
    public const string NotN8n = "Import.NotN8n";
    public const string NoN8nWorkflow = "Import.NoN8nWorkflow";
    public const string TooManyNodes = "Import.TooManyNodes";
    public const string NotKestra = "Import.NotKestra";
    public const string NoKestraFlow = "Import.NoKestraFlow";
    public const string NoHangfireJob = "Import.NoHangfireJob";
    public const string NotQuartzTable = "Import.NotQuartzTable";
    public const string NoQuartzJob = "Import.NoQuartzJob";
    public const string NoTemporalSchedule = "Import.NoTemporalSchedule";
    public const string MissingDependency = "Import.MissingDependency";
    public const string UnknownItems = "Import.UnknownItems";
    public const string MissingPermissions = "Import.MissingPermissions";
    public const string NoGeneratedFiles = "Import.NoGeneratedFiles";

    /// <summary>
    /// English text of every key, with <c>{0}</c>-style placeholders. The en-US resx holds the same texts.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>
    {
        [NoFiles] = "Upload or paste at least one file.",
        [TooManyFiles] = "An import takes at most {0} files.",
        [TooLarge] = "The files are larger than {0} MB together.",
        [TooManyItems] = "An import plans at most {0} items. Split the source into smaller files.",
        [InvalidJson] = "'{0}' is not valid JSON (line {1}).",
        [InvalidYaml] = "'{0}' is not valid YAML (line {1}).",
        [InvalidXml] = "'{0}' is not valid XML, or it has a DTD (line {1}).",
        [TooDeep] = "'{0}' is nested deeper than {1} levels.",
        [YamlAliases] = "'{0}' uses YAML anchors, aliases or merge keys. Write it without them.",
        [YamlTags] = "'{0}' uses YAML tags. They are not accepted.",
        [YamlKey] = "'{0}' has a key that is not plain text.",
        [YamlUnreadable] = "'{0}' has a YAML part that cannot be read.",
        [UnknownSource] = "'{0}' is not a source Milvaion imports from.",
        [NothingFound] = "Nothing to import was found in the files.",
        [NotN8n] = "'{0}' is not an n8n workflow export: it has no 'nodes'.",
        [NoN8nWorkflow] = "No n8n workflow was found in the files.",
        [TooManyNodes] = "The workflow '{0}' has more than {1} nodes or tasks.",
        [NotKestra] = "'{0}' is not a Kestra flow: a flow has an id and tasks.",
        [NoKestraFlow] = "No Kestra flow was found in the files.",
        [NoHangfireJob] = "No Hangfire recurring job was found. Export the rows of the Hash table whose key starts with 'recurring-job:', or a JSON list of recurring jobs.",
        [NotQuartzTable] = "'{0}' is not a QRTZ table export. Name the file after the table, for example QRTZ_TRIGGERS.csv.",
        [NoQuartzJob] = "No Quartz job was found. Upload quartz_jobs.xml, or the QRTZ_JOB_DETAILS and QRTZ_TRIGGERS tables with QRTZ_CRON_TRIGGERS and QRTZ_SIMPLE_TRIGGERS.",
        [NoTemporalSchedule] = "No Temporal schedule was found. Use the output of 'temporal schedule list --output json' or 'temporal schedule describe --output json'.",
        [MissingDependency] = "'{0}' runs the workflow '{1}', which is neither selected nor imported before. Select it too.",
        [UnknownItems] = "The plan has no item {0}. Plan the import again.",
        [MissingPermissions] = "Applying this import also needs the permission(s) {0}.",
        [NoGeneratedFiles] = "This import generates no files.",
    };

    /// <summary>
    /// An exception for a message.
    /// </summary>
    public static ImportException Error(string key, params object[] args) => new(key, Format(key, args), args);

    /// <summary>
    /// The English text of a message.
    /// </summary>
    public static string Format(string key, params object[] args)
        => string.Format(System.Globalization.CultureInfo.InvariantCulture, English[key], args);

    /// <summary>
    /// How a file is named in messages: by its name, never its content.
    /// </summary>
    public static string FileName(string name) => string.IsNullOrWhiteSpace(name) ? "pasted text" : ImportParsing.Shorten(name, 80);
}
