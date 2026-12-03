using System.IO.Compression;
using System.Text;

namespace Milvaion.Application.Importing;

/// <summary>
/// Writes C# job classes for the job types of ported schedulers (Hangfire, Quartz.NET, Temporal), to be filled in with
/// the original code and run on a Milvaion worker.
/// </summary>
public static class StubGenerator
{
    private static readonly Dictionary<string, string> _types = new(StringComparer.Ordinal)
    {
        ["System.String"] = "string",
        ["System.Int32"] = "int",
        ["System.Int64"] = "long",
        ["System.Int16"] = "short",
        ["System.Boolean"] = "bool",
        ["System.Decimal"] = "decimal",
        ["System.Double"] = "double",
        ["System.Single"] = "float",
        ["System.DateTime"] = "DateTime",
        ["System.DateTimeOffset"] = "DateTimeOffset",
        ["System.TimeSpan"] = "TimeSpan",
        ["System.Guid"] = "Guid",
        ["string"] = "string",
        ["int"] = "int",
        ["long"] = "long",
        ["bool"] = "bool",
        ["decimal"] = "decimal",
        ["double"] = "double",
    };

    /// <summary>
    /// The stub files: one class per job type and a README.
    /// </summary>
    public static List<ImportGeneratedFile> Generate(IReadOnlyCollection<StubJob> stubs, string workerId, string sourceName)
    {
        var files = new List<ImportGeneratedFile>();

        foreach (var stub in stubs.GroupBy(s => s.ClassName).Select(g => g.First()).OrderBy(s => s.ClassName, StringComparer.Ordinal))
            files.Add(new ImportGeneratedFile($"stubs/{stub.ClassName}.cs", $"Job class for {stub.OriginalType}", Class(stub, sourceName)));

        if (files.Count > 0)
            files.Add(new ImportGeneratedFile("stubs/README.md", "How to run the stubs", Readme(stubs, workerId, sourceName)));

        return files;
    }

    /// <summary>
    /// A zip of generated files.
    /// </summary>
    public static byte[] Zip(IEnumerable<ImportGeneratedFile> files)
    {
        using var stream = new MemoryStream();

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                var entry = archive.CreateEntry(file.Path, CompressionLevel.Optimal);

                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(file.Content);
            }
        }

        return stream.ToArray();
    }

    /// <summary>
    /// The C# type of a parameter type name of the source.
    /// </summary>
    public static string CSharpType(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return "System.Text.Json.JsonElement";

        // "System.String, mscorlib, Version=..." → "System.String"
        var name = typeName.Split(',')[0].Trim();
        var nullable = name.StartsWith("System.Nullable`1[[", StringComparison.Ordinal);

        if (nullable)
            name = name["System.Nullable`1[[".Length..].Split(',')[0].Trim();

        return _types.TryGetValue(name, out var type) ? type + (nullable ? "?" : string.Empty) : "System.Text.Json.JsonElement";
    }

    private static string Class(StubJob stub, string sourceName)
    {
        var builder = new StringBuilder();
        var hasData = stub.Parameters.Count > 0;

        builder.AppendLine("using Milvasoft.Milvaion.Sdk.Worker.Abstractions;");
        builder.AppendLine();
        builder.AppendLine("namespace ImportedJobs;");
        builder.AppendLine();
        builder.AppendLine("/// <summary>");
        builder.AppendLine($"/// Ported from {sourceName}: {Escape(stub.OriginalType)}{(stub.Method != null ? $".{Escape(stub.Method)}" : string.Empty)}.");
        builder.AppendLine($"/// {Escape(stub.Description)}");
        builder.AppendLine("/// </summary>");
        builder.AppendLine(hasData ? $"public class {stub.ClassName} : IAsyncJob<{stub.ClassName}Data>" : $"public class {stub.ClassName} : IAsyncJob");
        builder.AppendLine("{");
        builder.AppendLine("    public async Task ExecuteAsync(IJobContext context)");
        builder.AppendLine("    {");

        if (hasData)
            builder.AppendLine($"        var data = context.GetData<{stub.ClassName}Data>();");

        builder.AppendLine();
        builder.AppendLine($"        // TODO: move the body of {Escape(stub.OriginalType)}{(stub.Method != null ? $".{Escape(stub.Method)}" : string.Empty)} here.");
        builder.AppendLine("        // Use context.CancellationToken for cancellation and context.LogInformation for the occurrence log.");
        builder.AppendLine($"        context.LogInformation(\"{stub.ClassName} started.\");");
        builder.AppendLine();
        builder.AppendLine("        await Task.CompletedTask;");
        builder.AppendLine();
        builder.AppendLine($"        throw new NotImplementedException(\"{stub.ClassName} has not been ported yet.\");");
        builder.AppendLine("    }");
        builder.AppendLine("}");

        if (hasData)
        {
            builder.AppendLine();
            builder.AppendLine("/// <summary>");
            builder.AppendLine($"/// Job data of {stub.ClassName}: the arguments the job was scheduled with.");
            builder.AppendLine("/// </summary>");
            builder.AppendLine($"public class {stub.ClassName}Data");
            builder.AppendLine("{");

            foreach (var (name, type) in stub.Parameters)
                builder.AppendLine($"    public {type} {ImportNames.Identifier(name)} {{ get; set; }}");

            builder.AppendLine("}");
        }

        return builder.ToString();
    }

    private static string Readme(IReadOnlyCollection<StubJob> stubs, string workerId, string sourceName) => $"""
        # Jobs ported from {sourceName}

        The import created the jobs disabled, on the worker `{workerId}`, with these job types:

        {string.Join(Environment.NewLine, stubs.Select(s => s.ClassName).Distinct().Order().Select(n => $"- `{n}`"))}

        1. Create a worker (see "Your First Worker" in the Milvaion docs) with the WorkerId `{workerId}`, or change the worker of the jobs.
        2. Copy these classes into it and move the code of the original jobs into `ExecuteAsync`.
        3. Start the worker. It registers the job types, and the jobs get their routing.
        4. Enable the jobs in Milvaion.

        The job data of each job holds the arguments it was scheduled with, as the properties of its `...Data` class.
        Types the import did not know are `JsonElement`; replace them with your own types.
        """;

    private static string Escape(string text) => (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Replace("*/", "* /").Replace("<", "&lt;").Replace(">", "&gt;");
}
