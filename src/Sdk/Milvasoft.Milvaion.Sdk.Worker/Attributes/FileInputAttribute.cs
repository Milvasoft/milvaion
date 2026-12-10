namespace Milvasoft.Milvaion.Sdk.Worker.Attributes;

/// <summary>
/// Marks a job data property that holds a file: a <c>milvaion://</c> ref (or a list of refs). The dashboard shows a file
/// picker that uploads the chosen file and writes its ref into the job data. The hint is written into the property's JSON
/// schema as <c>"x-milvaion-file": { "accept": ".csv,text/csv", "maxSizeMb": 50 }</c>.
/// </summary>
/// <remarks>
/// The value stays a plain string, so it can also come from a workflow step output (<c>{{steps.export.output.file}}</c>).
/// In the job, read the file with <c>context.Files</c>:
/// <code>
/// public class ImportData
/// {
///     [FileInput(Accept = ".csv,text/csv")]
///     public string Source { get; set; }
/// }
///
/// var data = context.GetData&lt;ImportData&gt;();
/// await using var csv = await context.Files.DownloadAsync(data.Source, context.CancellationToken);
/// </code>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public class FileInputAttribute : Attribute
{
    /// <summary>
    /// File types the picker offers, as in an HTML <c>accept</c> attribute: extensions and MIME types separated by commas,
    /// such as <c>.csv,text/csv</c> or <c>image/*</c>. Empty allows any file.
    /// </summary>
    public string Accept { get; set; }

    /// <summary>
    /// Largest file the picker accepts, in megabytes. 0 leaves it to the API's limit.
    /// </summary>
    public int MaxSizeMb { get; set; }
}
