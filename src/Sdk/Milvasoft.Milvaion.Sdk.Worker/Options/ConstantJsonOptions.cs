using System.Text.Json;
using System.Text.Json.Serialization;

namespace Milvasoft.Milvaion.Sdk.Worker.Options;

public static class ConstantJsonOptions
{
    public static JsonSerializerOptions PropNameCaseInsensitive { get; } = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Options job data is read with: property names in any case, and enum values by name (as the job data schema
    /// lists them) or by number. A text field takes any JSON value as its JSON text, so a workflow expression that gives
    /// an object or a number can fill it (see <see cref="TextOrJsonConverter"/>).
    /// </summary>
    public static JsonSerializerOptions JobData { get; } = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(), new TextOrJsonConverter() }
    };

    /// <summary>
    /// Write not intended and ignore nulls JSON serializer options.
    /// </summary>
    public static JsonSerializerOptions WriteNotIntendedAndIgnoreNulls { get; } = new JsonSerializerOptions
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
