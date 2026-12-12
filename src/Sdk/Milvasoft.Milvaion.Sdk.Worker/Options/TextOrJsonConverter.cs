using System.Text.Json;
using System.Text.Json.Serialization;

namespace Milvasoft.Milvaion.Sdk.Worker.Options;

/// <summary>
/// Reads a text field of job data from any JSON value. A workflow fills a field with what an expression gives, and
/// <c>{{ steps.read.result.rows }}</c> gives an array: a text field such as the content of an input file or an
/// environment variable takes it as its JSON text (<c>[{"name":"Ada"}]</c>, <c>42</c>, <c>true</c>) instead of failing the job.
/// </summary>
public sealed class TextOrJsonConverter : JsonConverter<string>
{
    /// <inheritdoc/>
    public override bool HandleNull => false;

    /// <inheritdoc/>
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return reader.GetString();

        using var document = JsonDocument.ParseValue(ref reader);

        return document.RootElement.GetRawText();
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
