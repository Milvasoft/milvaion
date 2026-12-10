using MessagingWorker.Jobs;
using MessagingWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MessagingWorker.Services;

/// <summary>
/// Turns job data into the bytes, keys and headers the transports send, and received bytes back into result values.
/// Free of any client library so it can be tested on its own.
/// </summary>
public static partial class MessageMapper
{
    /// <summary>Header that carries the content type on transports without a field for it.</summary>
    public const string ContentTypeHeader = "content-type";

    /// <summary>Header that carries the message id on transports without a field for it.</summary>
    public const string MessageIdHeader = "message-id";

    /// <summary>Header that carries the correlation id on transports without a field for it.</summary>
    public const string CorrelationIdHeader = "correlation-id";

    /// <summary>JSON content type, the default for JSON bodies.</summary>
    public const string JsonContentType = "application/json";

    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// The messages of a publish job: its Messages list, or the single message of its top-level fields.
    /// </summary>
    /// <exception cref="PermanentJobException">There is no message, too many, or one is too large or malformed.</exception>
    public static IReadOnlyList<OutgoingMessage> Collect(PublishJobDataBase data, MessagingWorkerOptions options)
    {
        if (data == null)
            throw new PermanentJobException("Job data is required but was null.");

        List<OutgoingMessage> messages;

        if (data.Messages is { Count: > 0 })
        {
            if (data.Messages.Any(m => m == null))
                throw new PermanentJobException("Messages contains an empty entry.");

            messages = data.Messages;
        }
        else if (data.Body != null || data.Headers is { Count: > 0 } || !string.IsNullOrEmpty(data.Key))
        {
            messages =
            [
                new OutgoingMessage
                {
                    Body = data.Body,
                    BodyEncoding = data.BodyEncoding,
                    Key = data.Key,
                    Headers = data.Headers,
                    ContentType = data.ContentType,
                    MessageId = data.MessageId,
                    CorrelationId = data.CorrelationId
                }
            ];
        }
        else
        {
            throw new PermanentJobException("Nothing to publish: give Messages, or Body for a single message.");
        }

        if (messages.Count > options.MaxMessagesPerJob)
            throw new PermanentJobException($"{messages.Count} messages exceed the worker's limit of {options.MaxMessagesPerJob} per job (MessagingWorker:MaxMessagesPerJob).");

        for (var i = 0; i < messages.Count; i++)
        {
            var size = GetBody(messages[i], i).Length;

            if (size > options.MaxMessageBytes)
                throw new PermanentJobException($"Message {i} is {size} bytes, more than the worker's limit of {options.MaxMessageBytes} (MessagingWorker:MaxMessageBytes).");

            if (messages[i].Headers != null && messages[i].Headers.Keys.Any(string.IsNullOrWhiteSpace))
                throw new PermanentJobException($"Message {i} has a header without a name.");
        }

        return messages;
    }

    /// <summary>
    /// Body bytes of a message. Null body is empty.
    /// </summary>
    /// <exception cref="PermanentJobException">A Base64 body is not valid Base64.</exception>
    public static byte[] GetBody(OutgoingMessage message, int index = 0)
    {
        switch (message.Body)
        {
            case null:
                return [];

            case string text:
                return DecodeString(text, message.BodyEncoding, index);

            case JsonElement element when element.ValueKind == JsonValueKind.String:
                return DecodeString(element.GetString(), message.BodyEncoding, index);

            case JsonElement element when element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined:
                return [];

            case JsonElement element:
                return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(element));

            case byte[] bytes:
                return bytes;

            default:
                return JsonSerializer.SerializeToUtf8Bytes(message.Body);
        }
    }

    /// <summary>
    /// Body as text, for transports whose body is a string (SQS). Base64 bodies stay Base64 text.
    /// </summary>
    public static string GetBodyText(OutgoingMessage message) => message.Body switch
    {
        null => "",
        string text => text,
        JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString(),
        JsonElement element when element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined => "",
        JsonElement element => JsonSerializer.Serialize(element),
        byte[] bytes => Convert.ToBase64String(bytes),
        _ => JsonSerializer.Serialize(message.Body)
    };

    /// <summary>
    /// Content type to send: the message's own, application/json for a JSON object or array body, otherwise none.
    /// </summary>
    public static string ResolveContentType(OutgoingMessage message)
    {
        if (!string.IsNullOrWhiteSpace(message.ContentType))
            return message.ContentType.Trim();

        return IsStructuredJson(message.Body) ? JsonContentType : null;
    }

    /// <summary>
    /// Headers to send. User headers come first; content type, message id and correlation id are added as headers only when
    /// asked, for transports that have no native field for them, and never replace a user header of the same name.
    /// </summary>
    public static List<KeyValuePair<string, string>> BuildHeaders(OutgoingMessage message, bool contentTypeAsHeader, bool idsAsHeaders)
    {
        var headers = new List<KeyValuePair<string, string>>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (message.Headers != null)
        {
            foreach (var (name, value) in message.Headers)
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                headers.Add(new(name.Trim(), value ?? ""));
                names.Add(name.Trim());
            }
        }

        void AddIfMissing(string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value) && names.Add(name))
                headers.Add(new(name, value));
        }

        if (contentTypeAsHeader)
            AddIfMissing(ContentTypeHeader, ResolveContentType(message));

        if (idsAsHeaders)
        {
            AddIfMissing(MessageIdHeader, message.MessageId);
            AddIfMissing(CorrelationIdHeader, message.CorrelationId);
        }

        return headers;
    }

    /// <summary>
    /// Headers as UTF-8 bytes (Kafka).
    /// </summary>
    public static List<KeyValuePair<string, byte[]>> ToByteHeaders(IEnumerable<KeyValuePair<string, string>> headers)
        => [.. headers.Select(h => new KeyValuePair<string, byte[]>(h.Key, Encoding.UTF8.GetBytes(h.Value ?? "")))];

    /// <summary>
    /// Why SQS would refuse these message attributes, or null when it accepts them: at most 10, names of letters, digits,
    /// '_', '-' and '.', up to 256 characters, not starting with "AWS." or "Amazon.", not starting or ending with '.', no "..".
    /// </summary>
    public static string ValidateSqsAttributes(IReadOnlyCollection<KeyValuePair<string, string>> attributes)
    {
        if (attributes.Count > 10)
            return $"SQS allows at most 10 message attributes; the message has {attributes.Count}.";

        foreach (var (name, value) in attributes)
        {
            if (name.Length > 256 || !SqsAttributeName().IsMatch(name) || name.StartsWith('.') || name.EndsWith('.') || name.Contains("..", StringComparison.Ordinal))
                return $"'{name}' is not a valid SQS message attribute name.";

            if (name.StartsWith("AWS.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Amazon.", StringComparison.OrdinalIgnoreCase))
                return $"SQS message attribute names cannot start with AWS. or Amazon. ('{name}').";

            if (string.IsNullOrEmpty(value))
                return $"SQS message attribute '{name}' has no value.";
        }

        return null;
    }

    /// <summary>
    /// Why Pub/Sub would refuse these attributes, or null: names up to 256 bytes not starting with "goog", values up to 1024 bytes.
    /// </summary>
    public static string ValidatePubSubAttributes(IEnumerable<KeyValuePair<string, string>> attributes)
    {
        foreach (var (name, value) in attributes)
        {
            if (Encoding.UTF8.GetByteCount(name) > 256)
                return $"Pub/Sub attribute name '{name[..Math.Min(name.Length, 40)]}...' is longer than 256 bytes.";

            if (name.StartsWith("goog", StringComparison.OrdinalIgnoreCase))
                return $"Pub/Sub attribute names cannot start with 'goog' ('{name}').";

            if (Encoding.UTF8.GetByteCount(value ?? "") > 1024)
                return $"Pub/Sub attribute '{name}' has a value longer than 1024 bytes.";
        }

        return null;
    }

    /// <summary>
    /// Splits items into batches of at most <paramref name="maxCount"/> items and <paramref name="maxBytes"/> bytes. An item
    /// larger than maxBytes on its own gets a batch of its own.
    /// </summary>
    public static List<List<T>> Batch<T>(IReadOnlyList<T> items, int maxCount, long maxBytes, Func<T, long> size)
    {
        var batches = new List<List<T>>();
        var current = new List<T>();
        long currentBytes = 0;

        foreach (var item in items)
        {
            var itemBytes = size(item);

            if (current.Count > 0 && (current.Count >= maxCount || currentBytes + itemBytes > maxBytes))
            {
                batches.Add(current);
                current = [];
                currentBytes = 0;
            }

            current.Add(item);
            currentBytes += itemBytes;
        }

        if (current.Count > 0)
            batches.Add(current);

        return batches;
    }

    /// <summary>
    /// A received body as the job's result wants it, and the encoding it ended up in.
    /// </summary>
    public static (object Body, string Encoding) DecodeReceivedBody(ReadOnlySpan<byte> body, ConsumedBodyFormat format)
    {
        if (format == ConsumedBodyFormat.Base64)
            return (Convert.ToBase64String(body), nameof(ConsumedBodyFormat.Base64));

        string text;

        try
        {
            text = _strictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return (Convert.ToBase64String(body), nameof(ConsumedBodyFormat.Base64));
        }

        if (format == ConsumedBodyFormat.Json && text.Length > 0)
        {
            try
            {
                using var document = JsonDocument.Parse(text);

                return (document.RootElement.Clone(), nameof(ConsumedBodyFormat.Json));
            }
            catch (JsonException)
            {
                // Not JSON: returned as text.
            }
        }

        return (text, nameof(ConsumedBodyFormat.Text));
    }

    /// <summary>
    /// A received text body (SQS) as the job's result wants it.
    /// </summary>
    public static (object Body, string Encoding) DecodeReceivedText(string body, ConsumedBodyFormat format)
        => format == ConsumedBodyFormat.Text ? (body ?? "", nameof(ConsumedBodyFormat.Text)) : DecodeReceivedBody(Encoding.UTF8.GetBytes(body ?? ""), format);

    /// <summary>
    /// Header bytes as text; values that are not UTF-8 come back as Base64.
    /// </summary>
    public static string HeaderText(byte[] value)
    {
        if (value == null)
            return null;

        try
        {
            return _strictUtf8.GetString(value);
        }
        catch (DecoderFallbackException)
        {
            return Convert.ToBase64String(value);
        }
    }

    private static byte[] DecodeString(string text, MessageBodyEncoding encoding, int index)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        if (encoding != MessageBodyEncoding.Base64)
            return Encoding.UTF8.GetBytes(text);

        try
        {
            return Convert.FromBase64String(text.Trim());
        }
        catch (FormatException)
        {
            throw new PermanentJobException($"Message {index} has BodyEncoding Base64 but its body is not valid Base64.");
        }
    }

    private static bool IsStructuredJson(object body) => body is JsonElement { ValueKind: JsonValueKind.Object or JsonValueKind.Array }
        || (body != null && body is not string && body is not JsonElement && body is not byte[]);

    [GeneratedRegex("^[A-Za-z0-9_.-]+$")]
    private static partial Regex SqsAttributeName();
}
