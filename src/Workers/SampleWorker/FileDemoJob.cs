using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.Globalization;
using System.Text;

namespace SampleWorker;

/// <summary>
/// Shows the file store from a job: reads the file chosen in the job form (if any), counts its lines, and writes a CSV
/// report that appears under the occurrence's output files. The report's ref goes into the result, so a workflow step
/// after this one can use it as <c>{{steps.x.output.ReportFile}}</c>.
/// </summary>
public class FileDemoJob : IAsyncJobWithResult<FileDemoJobData, FileDemoJobResult>
{
    public async Task<FileDemoJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<FileDemoJobData>() ?? new FileDemoJobData();

        if (!context.Files.IsAvailable)
            throw new InvalidOperationException("The file store is not configured for this worker (Worker:Files or the HTTP gateway settings).");

        var result = new FileDemoJobResult();
        var rows = new StringBuilder("line,length,text\n");

        if (!string.IsNullOrWhiteSpace(data.InputFile))
        {
            context.LogInformation($"Reading the input file {data.InputFile}");

            await using var input = await context.Files.DownloadAsync(data.InputFile, context.CancellationToken);
            using var reader = new StreamReader(input, Encoding.UTF8);

            var number = 0;
            string line;

            while ((line = await reader.ReadLineAsync(context.CancellationToken)) != null)
            {
                number++;
                result.InputLines = number;
                result.InputCharacters += line.Length;

                if (number <= 1000)
                    rows.Append(number).Append(',').Append(line.Length).Append(',').Append(Csv(line)).Append('\n');
            }

            context.LogInformation($"The input file has {result.InputLines} lines");
        }
        else
        {
            context.LogInformation("No input file was chosen; writing a generated report");

            for (var i = 1; i <= Math.Clamp(data.GeneratedRows, 1, 10_000); i++)
            {
                var text = $"Generated row {i} at {DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)}";
                rows.Append(i).Append(',').Append(text.Length).Append(',').Append(Csv(text)).Append('\n');
            }
        }

        await using var report = new MemoryStream(Encoding.UTF8.GetBytes(rows.ToString()));

        var name = string.IsNullOrWhiteSpace(data.ReportName) ? "file-demo-report.csv" : data.ReportName.Trim();
        var file = await context.Files.UploadAsync(report, name, "text/csv", new FileUploadOptions { RetentionDays = data.RetentionDays }, context.CancellationToken);

        context.LogInformation($"Uploaded {file.Name} ({file.Size} bytes) as {file.Ref}");

        result.ReportFile = file.Ref;
        result.ReportSize = file.Size;

        return result;
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}

/// <summary>
/// Data of <see cref="FileDemoJob"/>.
/// </summary>
public class FileDemoJobData
{
    /// <summary>
    /// A text or CSV file to read. Optional: without it the job writes a generated report.
    /// </summary>
    [FileInput(Accept = ".txt,.csv,text/plain,text/csv", MaxSizeMb = 20)]
    [Description("A text or CSV file to read (optional)")]
    public string InputFile { get; set; }

    /// <summary>
    /// Name of the report file the job writes.
    /// </summary>
    [Description("Name of the report file the job writes")]
    public string ReportName { get; set; } = "file-demo-report.csv";

    /// <summary>
    /// Rows to generate when no input file is given.
    /// </summary>
    [Description("Rows to generate when no input file is chosen")]
    public int GeneratedRows { get; set; } = 25;

    /// <summary>
    /// Days to keep the report; the API's default when empty.
    /// </summary>
    [Description("Days to keep the report (empty: the API default)")]
    public int? RetentionDays { get; set; } = 7;
}

/// <summary>
/// Result of <see cref="FileDemoJob"/>.
/// </summary>
public class FileDemoJobResult
{
    /// <summary>Ref of the report file.</summary>
    public string ReportFile { get; set; }

    /// <summary>Size of the report in bytes.</summary>
    public long ReportSize { get; set; }

    /// <summary>Lines in the input file.</summary>
    public int InputLines { get; set; }

    /// <summary>Characters in the input file.</summary>
    public long InputCharacters { get; set; }
}
