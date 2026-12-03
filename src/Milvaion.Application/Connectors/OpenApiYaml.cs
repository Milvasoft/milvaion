using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Milvaion.Application.Connectors;

/// <summary>
/// Reads a YAML document into the JSON model. Anchors and aliases are refused outright, so a document cannot expand
/// itself; tags other than the standard scalar ones are refused as well.
/// </summary>
public static partial class OpenApiYaml
{
    [GeneratedRegex(@"^[-+]?(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex IntegerPattern();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex FloatPattern();

    /// <summary>
    /// The document as JSON.
    /// </summary>
    /// <exception cref="OpenApiImportException">It is not valid YAML, uses anchors, aliases or other tags, holds more than one document, or is nested too deeply.</exception>
    public static JsonNode Parse(string yaml, int maxDepth)
    {
        var parser = new Parser(new StringReader(yaml));

        try
        {
            parser.Consume<StreamStart>();

            if (parser.Accept<StreamEnd>(out _))
                throw new OpenApiImportException("The document is empty.");

            parser.Consume<DocumentStart>();

            var root = ReadNode(parser, 1, maxDepth);

            parser.Consume<DocumentEnd>();

            if (!parser.Accept<StreamEnd>(out _))
                throw new OpenApiImportException("The file holds more than one YAML document.");

            return root;
        }
        catch (YamlException ex)
        {
            throw new OpenApiImportException($"The document is not valid YAML (line {ex.Start.Line}).");
        }
    }

    private static JsonNode ReadNode(IParser parser, int depth, int maxDepth)
    {
        if (depth > maxDepth)
            throw new OpenApiImportException($"The document is nested deeper than {maxDepth} levels.");

        if (parser.Accept<AnchorAlias>(out _))
            throw new OpenApiImportException("YAML aliases are not accepted. Write the document without anchors and aliases.");

        if (parser.Accept<NodeEvent>(out var node) && !node.Anchor.IsEmpty)
            throw new OpenApiImportException("YAML anchors are not accepted. Write the document without anchors and aliases.");

        if (parser.TryConsume<Scalar>(out var scalar))
            return ReadScalar(scalar);

        if (parser.TryConsume<SequenceStart>(out var sequence))
        {
            CheckTag(sequence.Tag, "tag:yaml.org,2002:seq");

            var array = new JsonArray();

            while (!parser.TryConsume<SequenceEnd>(out _))
                array.Add(ReadNode(parser, depth + 1, maxDepth));

            return array;
        }

        if (parser.TryConsume<MappingStart>(out var mapping))
        {
            CheckTag(mapping.Tag, "tag:yaml.org,2002:map");

            var obj = new JsonObject();

            while (!parser.TryConsume<MappingEnd>(out _))
            {
                if (ReadNode(parser, depth + 1, maxDepth) is not JsonValue keyNode)
                    throw new OpenApiImportException("Only plain keys are accepted in the YAML document.");

                var key = keyNode.ToString();

                // "<<" merges what an alias points to; aliases are refused anyway.
                if (obj.ContainsKey(key) || key == "<<")
                    throw new OpenApiImportException($"The key '{(key.Length > 50 ? key[..50] : key)}' appears twice in one mapping.");

                obj[key] = ReadNode(parser, depth + 1, maxDepth);
            }

            return obj;
        }

        throw new OpenApiImportException("The YAML document has a part that cannot be read.");
    }

    private static void CheckTag(TagName tag, string allowed)
    {
        if (!tag.IsEmpty && !tag.IsNonSpecific && tag.Value != allowed)
            throw new OpenApiImportException("YAML tags are not accepted.");
    }

    private static JsonNode ReadScalar(Scalar scalar)
    {
        var text = scalar.Value;

        if (!scalar.Tag.IsEmpty && !scalar.Tag.IsNonSpecific)
        {
            return scalar.Tag.Value switch
            {
                "tag:yaml.org,2002:str" => JsonValue.Create(text),
                _ => throw new OpenApiImportException("YAML tags are not accepted.")
            };
        }

        // Quoted and block scalars are text; plain ones follow the YAML core schema.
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
}
