using Milvasoft.Interception.Interceptors.Logging;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers;

/// <summary>
/// Settings of a webhook that a known service calls: how its signature is checked and how its body is split into events.
/// Stored as JSON in the webhook's <see cref="WorkflowTrigger.Config"/>; the signing secret is the webhook's
/// <see cref="WorkflowTrigger.SecretName"/>. See docs/v2/app-integrations.md.
/// </summary>
public sealed class WebhookPresetConfig
{
    /// <summary>The services a webhook can be set up for.</summary>
    public static readonly string[] Presets = [WebhookPresets.Meta, WebhookPresets.Stripe, WebhookPresets.GitHub, WebhookPresets.Jira];

    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary><c>meta</c> (WhatsApp, Instagram, Facebook pages), <c>stripe</c>, <c>github</c> or <c>jira</c>.</summary>
    public string Preset { get; set; }

    /// <summary>
    /// For meta: the project secret holding the verify token typed in the app's webhook settings. Meta sends it once,
    /// with a GET, when the address is saved there.
    /// </summary>
    [LogMasked]
    public string VerifyTokenSecret { get; set; }

    /// <summary>
    /// The events that start runs: Stripe event types (such as invoice.paid, or invoice.* for all of them), GitHub events
    /// (such as push or issues), Jira events (such as jira:issue_created or comment_created), or Meta fields (such as
    /// messages or comments). Empty: every event.
    /// </summary>
    public List<string> Events { get; set; } = [];

    /// <summary>
    /// Names of the project secrets the settings use, besides the signing secret.
    /// </summary>
    [JsonIgnore]
    public IEnumerable<string> SecretNames => VerifyTokenSecret == null ? [] : [VerifyTokenSecret];

    /// <summary>
    /// Reads and checks the settings. Null settings (or ones without a preset) are a plain webhook.
    /// </summary>
    /// <returns>The settings, or null for a plain webhook or when they are wrong.</returns>
    public static WebhookPresetConfig Parse(JsonNode json, out List<string> errors)
    {
        errors = [];

        if (json is null || (json is JsonObject empty && empty.Count == 0))
            return null;

        if (json is not JsonObject)
        {
            errors.Add("The settings must be a JSON object.");
            return null;
        }

        WebhookPresetConfig config;

        try
        {
            config = json.Deserialize<WebhookPresetConfig>(_jsonOptions);
        }
        catch (JsonException ex)
        {
            errors.Add($"The settings cannot be read: {ex.Message}");
            return null;
        }

        config.Preset = Presets.FirstOrDefault(p => string.Equals(p, config.Preset?.Trim(), StringComparison.OrdinalIgnoreCase));

        if (config.Preset == null)
        {
            errors.Add($"preset: It must be one of {string.Join(", ", Presets)}.");
            return null;
        }

        config.VerifyTokenSecret = string.IsNullOrWhiteSpace(config.VerifyTokenSecret) ? null : config.VerifyTokenSecret.Trim().ToLowerInvariant();
        config.Events = [.. (config.Events ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).Distinct()];

        if (config.Preset == WebhookPresets.Meta && config.VerifyTokenSecret == null)
            errors.Add("verifyTokenSecret: Meta checks the address with a verify token; choose the secret that holds it.");

        if (config.Preset != WebhookPresets.Meta)
            config.VerifyTokenSecret = null;

        if (config.Events.Count > 50 || config.Events.Any(e => e.Length > 100))
            errors.Add("events: At most 50 names of at most 100 characters.");

        return errors.Count == 0 ? config : null;
    }

    /// <summary>
    /// Reads stored settings; null for a plain webhook.
    /// </summary>
    public static WebhookPresetConfig Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        var config = JsonSerializer.Deserialize<WebhookPresetConfig>(json, _jsonOptions);

        return config?.Preset == null ? null : config;
    }

    /// <summary>
    /// The settings as stored.
    /// </summary>
    public string ToJson() => JsonSerializer.Serialize(this, _jsonOptions);

    /// <summary>
    /// Whether an event of this name starts a run.
    /// </summary>
    public bool Wants(string name)
    {
        if (Events.Count == 0)
            return true;

        if (string.IsNullOrEmpty(name))
            return false;

        return Events.Exists(e => e == "*"
                                  || string.Equals(e, name, StringComparison.Ordinal)
                                  || (e.EndsWith(".*", StringComparison.Ordinal) && name.StartsWith(e[..^1], StringComparison.Ordinal)));
    }
}

/// <summary>
/// Signatures and events of the services a webhook can be set up for.
/// </summary>
public static class WebhookPresets
{
    /// <summary>Meta: WhatsApp Cloud API, Instagram and Facebook pages.</summary>
    public const string Meta = "meta";

    /// <summary>Stripe.</summary>
    public const string Stripe = "stripe";

    /// <summary>GitHub.</summary>
    public const string GitHub = "github";

    /// <summary>Jira (Cloud, and Data Center 10 and later): a webhook with a secret.</summary>
    public const string Jira = "jira";

    /// <summary>The header that carries the signature of a preset that signs like GitHub.</summary>
    public static string HubSignatureHeader(string preset) => preset == Jira ? "X-Hub-Signature" : "X-Hub-Signature-256";

    /// <summary>How old a Stripe signature may be.</summary>
    public static readonly TimeSpan StripeTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// One event of a request: what makes it the same event when it is sent again, its name for the filter, and the input
    /// of its run.
    /// </summary>
    public sealed record WebhookEvent(string Key, string Name, JsonNode Input);

    /// <summary>
    /// Checks <c>X-Hub-Signature-256: sha256=&lt;hex&gt;</c> (<c>X-Hub-Signature</c> for Jira), the HMAC-SHA256 of the
    /// body with the app secret (Meta) or the webhook secret (GitHub, Jira).
    /// </summary>
    public static bool IsValidHubSignature(string secret, string signature, ReadOnlySpan<byte> body)
    {
        const string prefix = "sha256=";

        if (string.IsNullOrEmpty(secret) || signature?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) != true)
            return false;

        return IsSameHex(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body), signature.AsSpan(prefix.Length));
    }

    /// <summary>
    /// Checks <c>Stripe-Signature: t=&lt;unix time&gt;,v1=&lt;hex&gt;[,v1=…]</c>, the HMAC-SHA256 of <c>{t}.{body}</c> with the
    /// endpoint's signing secret (whsec_…), and that it is at most <see cref="StripeTolerance"/> old.
    /// </summary>
    public static bool IsValidStripeSignature(string secret, string header, ReadOnlySpan<byte> body, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(header))
            return false;

        string timestamp = null;
        var signatures = new List<string>();

        foreach (var part in header.Split(','))
        {
            var equals = part.IndexOf('=');

            if (equals <= 0)
                continue;

            var name = part[..equals].Trim();
            var value = part[(equals + 1)..].Trim();

            if (name == "t")
                timestamp = value;
            else if (name == "v1")
                signatures.Add(value);
        }

        if (signatures.Count == 0 || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return false;

        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > StripeTolerance.TotalSeconds)
            return false;

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));

        hmac.AppendData(Encoding.UTF8.GetBytes($"{timestamp}."));
        hmac.AppendData(body);

        var expected = hmac.GetHashAndReset();

        return signatures.Exists(s => IsSameHex(expected, s));
    }

    /// <summary>
    /// The events of a request of a preset.
    /// </summary>
    /// <param name="preset">The preset.</param>
    /// <param name="body">The body, parsed.</param>
    /// <param name="header">Reads a request header.</param>
    /// <exception cref="FormatException">The body is not what the service sends.</exception>
    public static List<WebhookEvent> EventsOf(string preset, JsonNode body, Func<string, string> header)
    {
        switch (preset)
        {
            case Meta:
            {
                // { object, entry: [ { id, time, changes: [ { field, value } ] } ] }; WhatsApp and Instagram send changes.
                if (body is not JsonObject root || root["entry"] is not JsonArray entries)
                    throw new FormatException("The body has no entry list.");

                var events = new List<WebhookEvent>();
                var kind = Text(root["object"]);

                foreach (var entry in entries.OfType<JsonObject>())
                {
                    var changes = entry["changes"] as JsonArray ?? entry["messaging"] as JsonArray;

                    if (changes == null)
                        continue;

                    var isMessaging = entry["changes"] == null;

                    foreach (var change in changes.OfType<JsonObject>())
                    {
                        var field = isMessaging ? "messaging" : Text(change["field"]);
                        var input = new JsonObject
                        {
                            ["object"] = kind,
                            ["entryId"] = entry["id"]?.DeepClone(),
                            ["time"] = entry["time"]?.DeepClone(),
                            ["field"] = field,
                            ["value"] = (isMessaging ? change : change["value"])?.DeepClone(),
                        };

                        events.Add(new WebhookEvent($"meta:{WorkflowTriggerToken.Hash(input.ToJsonString())}", field, input));
                    }
                }

                return events;
            }

            case Stripe:
            {
                // An event object: { id: evt_…, type, data: { object } }.
                if (body is not JsonObject stripeEvent || Text(stripeEvent["id"]) is not { Length: > 0 } id)
                    throw new FormatException("The body is not a Stripe event.");

                return [new WebhookEvent($"stripe:{id}", Text(stripeEvent["type"]), stripeEvent.DeepClone())];
            }

            case GitHub:
            {
                var name = header("X-GitHub-Event");
                var delivery = header("X-GitHub-Delivery");

                if (string.IsNullOrEmpty(name))
                    throw new FormatException("The request has no X-GitHub-Event header.");

                var input = new JsonObject
                {
                    ["event"] = name,
                    ["delivery"] = delivery,
                    ["action"] = (body as JsonObject)?["action"]?.DeepClone(),
                    ["payload"] = body?.DeepClone(),
                };

                return [new WebhookEvent(string.IsNullOrEmpty(delivery) ? $"github:{WorkflowTriggerToken.Hash(input.ToJsonString())}" : $"github:{delivery}", name, input)];
            }

            case Jira:
            {
                // { timestamp, webhookEvent, issue_event_type_name?, user, issue?, changelog?, comment? }
                if (body is not JsonObject jiraEvent || Text(jiraEvent["webhookEvent"]) is not { Length: > 0 } name)
                    throw new FormatException("The body is not a Jira webhook event.");

                var input = new JsonObject
                {
                    ["event"] = name,
                    ["issueKey"] = jiraEvent["issue"]?["key"]?.DeepClone(),
                    ["issue"] = jiraEvent["issue"]?.DeepClone(),
                    ["changelog"] = jiraEvent["changelog"]?.DeepClone(),
                    ["comment"] = jiraEvent["comment"]?.DeepClone(),
                    ["user"] = jiraEvent["user"]?.DeepClone(),
                    ["payload"] = jiraEvent.DeepClone(),
                };

                // Jira sends the same identifier again when it retries a delivery.
                var identifier = header("X-Atlassian-Webhook-Identifier");

                return [new WebhookEvent(string.IsNullOrEmpty(identifier) ? $"jira:{WorkflowTriggerToken.Hash(jiraEvent.ToJsonString())}" : $"jira:{identifier}", name, input)];
            }

            default:
                throw new FormatException($"Unknown preset '{preset}'.");
        }
    }

    private static bool IsSameHex(byte[] expected, ReadOnlySpan<char> hex)
    {
        Span<byte> sent = stackalloc byte[HMACSHA256.HashSizeInBytes];

        if (hex.Length != sent.Length * 2 || Convert.FromHexString(hex, sent, out _, out _) != System.Buffers.OperationStatus.Done)
            return false;

        return CryptographicOperations.FixedTimeEquals(expected, sent);
    }

    private static string Text(JsonNode node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node?.ToJsonString();
}
