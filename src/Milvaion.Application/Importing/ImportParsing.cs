using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Milvaion.Application.Importing;

/// <summary>
/// An import that cannot be read at all. The message is shown to the user and never holds file content.
/// </summary>
public sealed class ImportException(string key, string message, object[] args) : Exception(message)
{
    /// <summary>The resx key of the message; see <see cref="ImportMessages"/>.</summary>
    public string Key { get; } = key;

    /// <summary>The values of its placeholders.</summary>
    public object[] Args { get; } = args;
}

/// <summary>
/// Limits on what an import reads. Imported files are untrusted: nothing in them is executed, and these keep a file
/// from using up memory or time.
/// </summary>
public static class ImportLimits
{
    /// <summary>All files together.</summary>
    public const int MaxTotalBytes = 5 * 1024 * 1024;

    /// <summary>Files in one import.</summary>
    public const int MaxFiles = 200;

    /// <summary>Items of one plan.</summary>
    public const int MaxItems = 1000;

    /// <summary>Nodes or tasks of one workflow.</summary>
    public const int MaxSteps = 500;

    /// <summary>Nesting of JSON, YAML and XML.</summary>
    public const int MaxDepth = 64;

    /// <summary>
    /// Checks the files of an import.
    /// </summary>
    /// <exception cref="ImportException">There are none, too many, or they are too large.</exception>
    public static void Check(IReadOnlyCollection<ImportFile> files)
    {
        if (files is not { Count: > 0 } || files.All(f => string.IsNullOrWhiteSpace(f?.Content)))
            throw ImportMessages.Error(ImportMessages.NoFiles);

        if (files.Count > MaxFiles)
            throw ImportMessages.Error(ImportMessages.TooManyFiles, MaxFiles);

        long total = files.Sum(f => (long)Encoding.UTF8.GetByteCount(f?.Content ?? string.Empty));

        if (total > MaxTotalBytes)
            throw ImportMessages.Error(ImportMessages.TooLarge, MaxTotalBytes / 1024 / 1024);
    }
}

/// <summary>
/// Safe readers for JSON, YAML and XML.
/// </summary>
public static partial class ImportParsing
{
    private static readonly JsonDocumentOptions _jsonOptions = new() { MaxDepth = ImportLimits.MaxDepth, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// Parses JSON with a depth limit.
    /// </summary>
    /// <exception cref="ImportException">It is not valid JSON.</exception>
    public static JsonNode Json(string text, string fileName)
    {
        try
        {
            return JsonNode.Parse(text.TrimStart('﻿'), documentOptions: _jsonOptions);
        }
        catch (JsonException ex)
        {
            throw ImportMessages.Error(ImportMessages.InvalidJson, ImportMessages.FileName(fileName), (ex.LineNumber ?? 0) + 1);
        }
    }

    /// <summary>
    /// Whether the text looks like JSON rather than YAML or XML.
    /// </summary>
    public static bool LooksLikeJson(string text)
    {
        var trimmed = text.TrimStart('﻿', ' ', '\t', '\r', '\n');

        return trimmed.StartsWith('{') || trimmed.StartsWith('[');
    }

    /// <summary>
    /// Reads every YAML document of a stream into JSON. Anchors, aliases and tags other than the standard ones are
    /// refused, so a document cannot expand itself or create objects.
    /// </summary>
    /// <exception cref="ImportException">It is not valid YAML, or uses what is refused.</exception>
    public static List<JsonNode> YamlDocuments(string yaml, string fileName)
    {
        var parser = new Parser(new StringReader(yaml.TrimStart('﻿')));
        var documents = new List<JsonNode>();

        try
        {
            parser.Consume<StreamStart>();

            while (parser.TryConsume<DocumentStart>(out _))
            {
                // An empty document ("---" with nothing after it) is a null scalar.
                var node = ReadYaml(parser, 1, fileName);

                parser.Consume<DocumentEnd>();

                if (node != null)
                    documents.Add(node);
            }

            parser.Consume<StreamEnd>();
        }
        catch (YamlException ex)
        {
            throw ImportMessages.Error(ImportMessages.InvalidYaml, ImportMessages.FileName(fileName), ex.Start.Line);
        }

        return documents;
    }

    private static JsonNode ReadYaml(IParser parser, int depth, string fileName)
    {
        if (depth > ImportLimits.MaxDepth)
            throw ImportMessages.Error(ImportMessages.TooDeep, ImportMessages.FileName(fileName), ImportLimits.MaxDepth);

        if (parser.Accept<AnchorAlias>(out _))
            throw ImportMessages.Error(ImportMessages.YamlAliases, ImportMessages.FileName(fileName));

        if (parser.Accept<NodeEvent>(out var node) && !node.Anchor.IsEmpty)
            throw ImportMessages.Error(ImportMessages.YamlAliases, ImportMessages.FileName(fileName));

        if (parser.TryConsume<Scalar>(out var scalar))
            return ReadScalar(scalar, fileName);

        if (parser.TryConsume<SequenceStart>(out var sequence))
        {
            CheckTag(sequence.Tag, "tag:yaml.org,2002:seq", fileName);

            var array = new JsonArray();

            while (!parser.TryConsume<SequenceEnd>(out _))
                array.Add(ReadYaml(parser, depth + 1, fileName));

            return array;
        }

        if (parser.TryConsume<MappingStart>(out var mapping))
        {
            CheckTag(mapping.Tag, "tag:yaml.org,2002:map", fileName);

            var obj = new JsonObject();

            while (!parser.TryConsume<MappingEnd>(out _))
            {
                if (ReadYaml(parser, depth + 1, fileName) is not JsonValue keyNode)
                    throw ImportMessages.Error(ImportMessages.YamlKey, ImportMessages.FileName(fileName));

                var key = keyNode.ToString();

                if (key == "<<")
                    throw ImportMessages.Error(ImportMessages.YamlAliases, ImportMessages.FileName(fileName));

                // The last one wins, as in most YAML readers; a duplicate is not worth refusing a whole import for.
                obj[key] = ReadYaml(parser, depth + 1, fileName);
            }

            return obj;
        }

        throw ImportMessages.Error(ImportMessages.YamlUnreadable, ImportMessages.FileName(fileName));
    }

    private static void CheckTag(TagName tag, string allowed, string fileName)
    {
        if (!tag.IsEmpty && !tag.IsNonSpecific && tag.Value != allowed)
            throw ImportMessages.Error(ImportMessages.YamlTags, ImportMessages.FileName(fileName));
    }

    private static JsonNode ReadScalar(Scalar scalar, string fileName)
    {
        var text = scalar.Value;

        if (!scalar.Tag.IsEmpty && !scalar.Tag.IsNonSpecific)
        {
            return scalar.Tag.Value switch
            {
                "tag:yaml.org,2002:str" => JsonValue.Create(text),
                _ => throw ImportMessages.Error(ImportMessages.YamlTags, ImportMessages.FileName(fileName))
            };
        }

        if (scalar.Style != ScalarStyle.Plain || scalar.Tag.IsNonSpecific)
            return JsonValue.Create(text);

        switch (text)
        {
            case "" or "~" or "null" or "Null" or "NULL":
                return null;
            case "true" or "True" or "TRUE":
                return JsonValue.Create(true);
            case "false" or "False" or "FALSE":
                return JsonValue.Create(false);
        }

        if (IntegerPattern().IsMatch(text) && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
            return JsonValue.Create(integer);

        if (FloatPattern().IsMatch(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
            return JsonValue.Create(number);

        return JsonValue.Create(text);
    }

    /// <summary>
    /// Parses XML without DTDs, external entities or resolvers.
    /// </summary>
    /// <exception cref="ImportException">It is not valid XML or has a DTD.</exception>
    public static XDocument Xml(string text, string fileName)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = ImportLimits.MaxTotalBytes,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true,
        };

        try
        {
            using var reader = XmlReader.Create(new StringReader(text.TrimStart('﻿')), settings);

            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw ImportMessages.Error(ImportMessages.InvalidXml, ImportMessages.FileName(fileName), ex.LineNumber);
        }
    }

    /// <summary>
    /// Reads a CSV text with a header row. Quoted fields may hold commas, quotes ("") and line breaks.
    /// </summary>
    public static List<Dictionary<string, string>> Csv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        text = text.TrimStart('﻿');

        // Semicolons separate the fields of exports from some locales; take whichever the header uses.
        var firstLine = text.Split('\n', 2)[0];
        var separator = firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"' when field.Length == 0:
                    quoted = true;
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    break;
                default:
                    if (c == separator)
                    {
                        row.Add(field.ToString());
                        field.Clear();
                    }
                    else
                    {
                        field.Append(c);
                    }

                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        rows.RemoveAll(r => r.Count == 1 && string.IsNullOrWhiteSpace(r[0]));

        if (rows.Count == 0)
            return [];

        var header = rows[0].Select(h => h.Trim()).ToList();

        return [.. rows.Skip(1).Select(r => header.Select((h, i) => (h, v: i < r.Count ? r[i] : null)).GroupBy(p => p.h, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().v, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>
    /// Text of a JSON value, or null.
    /// </summary>
    public static string Text(this JsonNode node)
    {
        if (node is not JsonValue value)
            return null;

        return value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    /// <summary>
    /// Text of a property, or null.
    /// </summary>
    public static string Text(this JsonNode node, string property) => (node as JsonObject)?[property].Text();

    /// <summary>
    /// A boolean property; true, "true" and 1 count as true.
    /// </summary>
    public static bool Bool(this JsonNode node, string property, bool fallback = false)
    {
        var text = node.Text(property);

        return text == null ? fallback : text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1";
    }

    /// <summary>
    /// A whole number property, or null.
    /// </summary>
    public static long? Long(this JsonNode node, string property)
        => long.TryParse(node.Text(property), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>
    /// How a file is named in messages: by its name, never by its content.
    /// </summary>
    public static string Describe(string fileName) => string.IsNullOrWhiteSpace(fileName) ? "The pasted text" : $"'{Shorten(fileName, 80)}'";

    /// <summary>
    /// Text cut to <paramref name="max"/> characters.
    /// </summary>
    public static string Shorten(string text, int max) => text == null || text.Length <= max ? text : text[..(max - 1)] + "…";

    [GeneratedRegex(@"^[-+]?(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex IntegerPattern();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex FloatPattern();
}
