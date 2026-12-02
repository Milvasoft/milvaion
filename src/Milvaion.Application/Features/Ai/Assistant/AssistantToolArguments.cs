using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Milvaion.Application.Features.Ai.Assistant;

/// <summary>
/// Tool arguments as they are shown, hashed and run: one text for all three.
/// </summary>
public static class AssistantToolArguments
{
    private static readonly JsonDocumentOptions _strict = new() { AllowDuplicateProperties = false };
    private static readonly JsonWriterOptions _indented = new() { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The arguments as an indented JSON object, or null when they are not one. A repeated property is refused: what is shown
    /// and what is run could differ.
    /// </summary>
    public static string Normalize(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(arguments ?? string.Empty, _strict);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            using var stream = new MemoryStream();

            using (var writer = new Utf8JsonWriter(stream, _indented))
                document.RootElement.WriteTo(writer);

            return Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Binds a call to its tool, arguments, conversation, user and project.
    /// </summary>
    public static string Hash(string toolName, string arguments, Guid conversationId, int userId, int projectId)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{toolName}\n{conversationId:N}\n{userId}\n{projectId}\n{arguments}")));
}
