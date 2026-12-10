using CloudJobsWorker.Jobs;
using CloudJobsWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CloudJobsWorker.Services;

/// <summary>
/// Request building and result mapping shared by the cloud jobs. Free of the cloud SDKs so it can be tested on its own.
/// </summary>
public static class CloudJobMapping
{
    /// <summary>
    /// Poll settings of a job: its own interval and timeout, held to the worker's minimum interval and maximum wait.
    /// </summary>
    /// <exception cref="PermanentJobException">The timeout is not positive.</exception>
    public static PollSettings PollSettingsFor(WaitableJobDataBase data, CloudJobsWorkerOptions options)
    {
        if (data.TimeoutMinutes < 1)
            throw new PermanentJobException("TimeoutMinutes must be at least 1.");

        var interval = data.PollIntervalSeconds is > 0 ? data.PollIntervalSeconds.Value : options.DefaultPollIntervalSeconds;

        return new PollSettings
        {
            Interval = TimeSpan.FromSeconds(Math.Max(interval, options.MinPollIntervalSeconds)),
            Timeout = TimeSpan.FromMinutes(Math.Min(data.TimeoutMinutes, options.MaxWaitMinutes)),
            CancelRemoteOnTimeout = data.CancelOnTimeout
        };
    }

    /// <summary>
    /// A response or output as a result value: parsed JSON when it is JSON, the text otherwise; cut to
    /// <paramref name="maxBytes"/> (and then always text) when longer.
    /// </summary>
    public static (object Value, bool Truncated) ParseOutput(string text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text))
            return (null, false);

        if (Encoding.UTF8.GetByteCount(text) > maxBytes)
            return (CutToBytes(text, maxBytes), true);

        var trimmed = text.TrimStart();

        if (trimmed.Length > 0 && (trimmed[0] is '{' or '[' or '"' || trimmed is "true" or "false" or "null" || char.IsDigit(trimmed[0]) || trimmed[0] == '-'))
        {
            try
            {
                using var document = JsonDocument.Parse(text);

                return (document.RootElement.Clone(), false);
            }
            catch (JsonException)
            {
                // Not JSON: returned as text.
            }
        }

        return (text, false);
    }

    /// <summary>
    /// The longest prefix of <paramref name="text"/> that fits in <paramref name="maxBytes"/> UTF-8 bytes.
    /// </summary>
    public static string CutToBytes(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
            return text;

        var bytes = 0;
        var i = 0;

        while (i < text.Length)
        {
            var width = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(text.AsSpan(i, width));

            if (bytes + size > maxBytes)
                break;

            bytes += size;
            i += width;
        }

        return text[..i];
    }

    /// <summary>
    /// JSON payload text of a job data value: a string is sent as is, anything else as JSON. Null is null.
    /// </summary>
    public static string ToPayload(object value) => value switch
    {
        null => null,
        string text => text,
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        JsonElement element => element.GetRawText(),
        JsonNode node => node.ToJsonString(),
        _ => JsonSerializer.Serialize(value)
    };

    /// <summary>
    /// JSON text of a job data value meant to be JSON: a string must itself be JSON. Null is null.
    /// </summary>
    /// <exception cref="PermanentJobException">A string value is not JSON.</exception>
    public static string ToJson(object value, string field)
    {
        var text = ToPayload(value);

        // Objects and arrays are JSON already; only a string has to be checked.
        if (text == null || value is not (string or JsonElement { ValueKind: JsonValueKind.String }))
            return text;

        try
        {
            using var _ = JsonDocument.Parse(text);
            return text;
        }
        catch (JsonException)
        {
            throw new PermanentJobException($"{field} must be JSON.");
        }
    }

    /// <summary>
    /// Whether an Athena row repeats the column names, as the first row of a SELECT result does.
    /// </summary>
    public static bool IsAthenaHeaderRow(IReadOnlyList<(string Name, string Type)> columns, IReadOnlyList<string> row)
        => row.Count == columns.Count && columns.Select((c, i) => string.Equals(c.Name, row[i], StringComparison.Ordinal)).All(same => same);

    /// <summary>
    /// Athena rows as objects keyed by column name. With <paramref name="convertTypes"/>, numbers and booleans become JSON
    /// numbers and booleans; everything else (dates, decimals beyond double, arrays, maps) stays text.
    /// </summary>
    public static List<Dictionary<string, object>> AthenaRows(IReadOnlyList<(string Name, string Type)> columns, IEnumerable<IReadOnlyList<string>> rows, bool convertTypes)
    {
        var result = new List<Dictionary<string, object>>();

        foreach (var row in rows)
        {
            var item = new Dictionary<string, object>(columns.Count);

            for (var i = 0; i < columns.Count; i++)
            {
                var raw = i < row.Count ? row[i] : null;

                item[columns[i].Name] = convertTypes ? ConvertAthenaValue(raw, columns[i].Type) : raw;
            }

            result.Add(item);
        }

        return result;
    }

    /// <summary>
    /// One Athena value converted by its column type.
    /// </summary>
    public static object ConvertAthenaValue(string raw, string type)
    {
        if (raw == null)
            return null;

        switch (type?.ToLowerInvariant())
        {
            case "tinyint" or "smallint" or "integer" or "int" or "bigint":
                return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) ? whole : raw;

            case "double" or "float" or "real":
                return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) ? real : raw;

            case "boolean":
                return bool.TryParse(raw, out var flag) ? flag : raw;

            default:
                if (type?.StartsWith("decimal", StringComparison.OrdinalIgnoreCase) == true && decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact))
                    return exact;

                return raw;
        }
    }

    /// <summary>
    /// Body of a Databricks jobs/run-now request.
    /// </summary>
    public static JsonObject DatabricksRunNow(long jobId, Dictionary<string, string> jobParameters, Dictionary<string, string> notebookParameters, string idempotencyToken)
    {
        var body = new JsonObject { ["job_id"] = jobId };

        if (jobParameters is { Count: > 0 })
            body["job_parameters"] = ToJsonObject(jobParameters);

        if (notebookParameters is { Count: > 0 })
            body["notebook_params"] = ToJsonObject(notebookParameters);

        if (!string.IsNullOrWhiteSpace(idempotencyToken))
            body["idempotency_token"] = idempotencyToken.Length > 64 ? idempotencyToken[..64] : idempotencyToken;

        return body;
    }

    /// <summary>
    /// Address of an Azure Function: the job's full URL, or the app's base URL with /api/{function}; the query appended.
    /// </summary>
    /// <exception cref="PermanentJobException">Neither gives an absolute http(s) address.</exception>
    public static Uri FunctionUri(string baseUrl, string functionName, string url, IReadOnlyDictionary<string, string> query)
    {
        string address;

        if (!string.IsNullOrWhiteSpace(url))
            address = url.Trim();
        else if (!string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(functionName))
            address = $"{baseUrl.Trim().TrimEnd('/')}/api/{Uri.EscapeDataString(functionName.Trim().Trim('/'))}";
        else
            throw new PermanentJobException("Give Url, or FunctionName with a connection that has a BaseUrl.");

        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new PermanentJobException("The function address must be an absolute http(s) URL.");

        if (query is not { Count: > 0 })
            return uri;

        var builder = new StringBuilder(uri.Query.Length > 1 ? uri.Query[1..] : "");

        foreach (var (name, value) in query)
        {
            if (builder.Length > 0)
                builder.Append('&');

            builder.Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value ?? ""));
        }

        return new UriBuilder(uri) { Query = builder.ToString() }.Uri;
    }

    /// <summary>
    /// Resource path of an Azure Container Apps job.
    /// </summary>
    public static string ContainerAppsJobPath(string subscriptionId, string resourceGroup, string jobName)
    {
        if (string.IsNullOrWhiteSpace(subscriptionId) || string.IsNullOrWhiteSpace(resourceGroup) || string.IsNullOrWhiteSpace(jobName))
            throw new PermanentJobException("SubscriptionId, ResourceGroup and JobName are required.");

        return $"/subscriptions/{Uri.EscapeDataString(subscriptionId.Trim())}/resourceGroups/{Uri.EscapeDataString(resourceGroup.Trim())}/providers/Microsoft.App/jobs/{Uri.EscapeDataString(jobName.Trim())}";
    }

    private static JsonObject ToJsonObject(Dictionary<string, string> values)
    {
        var obj = new JsonObject();

        foreach (var (key, value) in values)
            obj[key] = value;

        return obj;
    }
}
