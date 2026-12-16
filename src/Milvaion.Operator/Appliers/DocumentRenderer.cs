using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Appliers;

/// <summary>
/// Turns a resource into the <c>milvaion/v1</c> document the CLI reads (<c>docs/portaldocs/29-jobs-as-code.md</c>).
/// </summary>
/// <remarks>
/// The document is JSON, which is also YAML, with keys sorted so the same spec always gives the same text and hash.
/// The resource's spec is passed on as it is: the CLI checks it, with the same messages it gives on the command line.
/// </remarks>
public static class DocumentRenderer
{
    /// <summary>The CLI's document version.</summary>
    public const string ApiVersion = "milvaion/v1";

    private static readonly JsonSerializerOptions _json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The document of a job or workflow resource.
    /// </summary>
    public static string Render(MilvaionResource resource)
    {
        var document = new JsonObject
        {
            ["apiVersion"] = ApiVersion,
            ["kind"] = resource.Kind.DocumentKind,
            ["metadata"] = new JsonObject { ["name"] = resource.MilvaionName },
            ["spec"] = Canonical(resource.Spec),
        };

        return document.ToJsonString(_json);
    }

    /// <summary>
    /// A copy of the node with the keys of every object sorted.
    /// </summary>
    public static JsonNode Canonical(JsonNode node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Canonical(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Canonical)]),
        null => null,
        _ => node.DeepClone(),
    };
}
