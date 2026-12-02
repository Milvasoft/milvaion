using Milvaion.Application.Interfaces.Secrets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Keeps data that comes out of a step from bringing secret references into the job data of another step.
/// </summary>
/// <remarks>
/// References are resolved in the final job data at dispatch, so a <c>{{secret:name}}</c> returned by a job would be
/// resolved like one written by the workflow's author. Only the author may write one. The messages never hold the value.
/// </remarks>
public static class MappedSecretGuard
{
    /// <summary>
    /// Rejects a mapped value with a reference in any of its texts or property names.
    /// </summary>
    /// <param name="value">Mapped value.</param>
    /// <param name="mapping">The mapping, for the message.</param>
    /// <exception cref="FormatException">The value contains a secret reference.</exception>
    public static void CheckValue(JsonNode value, string mapping)
    {
        if (ContainsReference(value))
            throw new FormatException($"Data mapping '{mapping}' brings in a secret reference, which step results may not contain.");
    }

    /// <summary>
    /// Rejects job data in which the mappings created a reference, for example out of a mapped value and the text around it.
    /// </summary>
    /// <param name="before">Job data before the mappings, serialized the same way as <paramref name="after"/>.</param>
    /// <param name="after">Job data after the mappings.</param>
    /// <exception cref="FormatException">There is a reference in <paramref name="after"/> that is not in <paramref name="before"/>.</exception>
    public static void CheckJobData(string before, string after)
    {
        if (SecretReferences.Find(after).Except(SecretReferences.Find(before), StringComparer.Ordinal).Any())
            throw new FormatException("The data mappings create a secret reference that is not written in the job data.");
    }

    private static bool ContainsReference(JsonNode node) => node switch
    {
        JsonObject obj => obj.Any(p => SecretReferences.ContainsReference(p.Key) || ContainsReference(p.Value)),
        JsonArray array => array.Any(ContainsReference),
        JsonValue value => value.GetValueKind() == JsonValueKind.String && SecretReferences.ContainsReference(value.GetValue<string>()),
        _ => false,
    };
}
