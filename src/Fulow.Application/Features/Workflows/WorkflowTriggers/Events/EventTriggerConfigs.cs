using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Fulow.Application.Features.Workflows.WorkflowTriggers.Events;

/// <summary>
/// Settings every event trigger has. Each kind adds its own. Stored as JSON (camelCase) in <see cref="WorkflowTrigger.Config"/>.
/// </summary>
/// <remarks>
/// The event a trigger sees is a JSON object. Its <see cref="Condition"/> and <see cref="InputTemplate"/> read it as
/// <c>input</c>, with the expressions workflow conditions use. Without a template the event is the input of the run.
/// Passwords and keys are never in the settings: they name secrets of the project (the fields that end in <c>Secret</c>).
/// </remarks>
public abstract partial class EventTriggerConfig
{
    /// <summary>Fewest seconds between two checks of a polling, mail or file trigger.</summary>
    public const int MinIntervalSeconds = 10;

    /// <summary>Most seconds between two checks.</summary>
    public const int MaxIntervalSeconds = 86_400;

    /// <summary>
    /// JSON options of the settings.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>
    /// One <c>{{ … }}</c> expression over <c>input</c> (the event) that must be true for a run to start. Optional.
    /// </summary>
    public string Condition { get; set; }

    /// <summary>
    /// The input of the run, with <c>{{ … }}</c> expressions over <c>input</c> (the event) in its texts. Optional: without
    /// it the event is the input.
    /// </summary>
    public JsonObject InputTemplate { get; set; }

    /// <summary>
    /// Names of the project secrets the settings use.
    /// </summary>
    [JsonIgnore]
    public virtual IEnumerable<string> SecretNames => [];

    /// <summary>
    /// Adds what is wrong with the settings to <paramref name="errors"/>. Also trims texts and fills defaults.
    /// </summary>
    public virtual void Validate(List<string> errors)
    {
        Condition = Trim(Condition);

        if (Condition != null)
            EventTriggerExpressions.ValidateCondition(Condition, "condition", errors);

        if (InputTemplate != null)
            EventTriggerExpressions.ValidateTemplate(InputTemplate, "inputTemplate", errors);
    }

    /// <summary>
    /// The type of the settings of a kind.
    /// </summary>
    public static Type TypeOf(WorkflowTriggerKind kind) => kind switch
    {
        WorkflowTriggerKind.Flow => typeof(FlowTriggerConfig),
        WorkflowTriggerKind.Polling => typeof(PollingTriggerConfig),
        WorkflowTriggerKind.Email => typeof(EmailTriggerConfig),
        WorkflowTriggerKind.Queue => typeof(QueueTriggerConfig),
        WorkflowTriggerKind.File => typeof(FileTriggerConfig),
        WorkflowTriggerKind.Database => typeof(DatabaseTriggerConfig),
        WorkflowTriggerKind.WebSocket => typeof(WebSocketTriggerConfig),
        _ => null,
    };

    /// <summary>
    /// Reads and checks the settings of a kind.
    /// </summary>
    /// <param name="kind">Kind of the trigger. Not a webhook.</param>
    /// <param name="json">The settings.</param>
    /// <param name="errors">What is wrong; empty when they are good.</param>
    /// <returns>The settings, or null when they cannot be read.</returns>
    public static EventTriggerConfig Parse(WorkflowTriggerKind kind, JsonNode json, out List<string> errors)
    {
        errors = [];

        var type = TypeOf(kind);

        if (type == null)
        {
            errors.Add("A webhook has no settings.");
            return null;
        }

        if (json is not JsonObject)
        {
            errors.Add("The settings must be a JSON object.");
            return null;
        }

        EventTriggerConfig config;

        try
        {
            config = (EventTriggerConfig)json.Deserialize(type, JsonOptions);
        }
        catch (JsonException ex)
        {
            errors.Add($"The settings cannot be read: {ex.Message}");
            return null;
        }

        if (config == null)
        {
            errors.Add("The settings are missing.");
            return null;
        }

        config.Validate(errors);

        return config;
    }

    /// <summary>
    /// Reads stored settings, which were checked when they were saved.
    /// </summary>
    /// <exception cref="FormatException">They cannot be read.</exception>
    public static T Read<T>(string json) where T : EventTriggerConfig
        => JsonSerializer.Deserialize<T>(string.IsNullOrWhiteSpace(json) ? "{}" : json, JsonOptions) ?? throw new FormatException("The trigger has no settings.");

    /// <summary>
    /// The settings as stored.
    /// </summary>
    public string ToJson() => JsonSerializer.Serialize(this, GetType(), JsonOptions);

    /// <summary>
    /// Trimmed text, or null for an empty one.
    /// </summary>
    protected static string Trim(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// Secret names are stored in lower case.
    /// </summary>
    protected static string SecretName(string name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim().ToLowerInvariant();

    /// <summary>
    /// Checks a seconds value.
    /// </summary>
    protected static void CheckRange(int value, int min, int max, string path, List<string> errors)
    {
        if (value < min || value > max)
            errors.Add($"{path}: It must be from {min} to {max}.");
    }

    /// <summary>
    /// Checks that a value is one of a list.
    /// </summary>
    protected static string OneOf(string value, string path, List<string> errors, params string[] allowed)
    {
        var match = allowed.FirstOrDefault(a => string.Equals(a, value?.Trim(), StringComparison.OrdinalIgnoreCase));

        if (match == null)
            errors.Add($"{path}: It must be one of {string.Join(", ", allowed)}.");

        return match ?? value;
    }

    /// <summary>
    /// Checks a host name or address.
    /// </summary>
    protected static string CheckHost(string host, string path, List<string> errors)
    {
        host = Trim(host);

        if (host == null)
            errors.Add($"{path}: A host is needed.");
        else if (host.Length > 255 || !HostPattern().IsMatch(host))
            errors.Add($"{path}: It is not a host name or address.");

        return host;
    }

    [GeneratedRegex(@"^(\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9]([A-Za-z0-9\-_.]*[A-Za-z0-9])?)$")]
    private static partial Regex HostPattern();
}

/// <summary>
/// Settings of a <see cref="WorkflowTriggerKind.Flow"/> trigger: a run starts when a job or a workflow ends.
/// </summary>
/// <remarks>
/// The event: <c>{ source: { type, id, name }, occurrenceId | runId, status, state, result, error, startTime, endTime,
/// durationMs, depth }</c>. For a workflow, <c>result</c> holds the results of its last steps by key.
/// </remarks>
public sealed class FlowTriggerConfig : EventTriggerConfig
{
    /// <summary>What a run of a job or workflow can end as.</summary>
    public static readonly string[] AllStates = ["success", "failure", "timeout", "cancelled", "partial"];

    /// <summary><c>job</c> or <c>workflow</c>.</summary>
    public string SourceType { get; set; }

    /// <summary>Id of the job or workflow.</summary>
    public Guid SourceId { get; set; }

    /// <summary>The ends that start a run: success, failure, timeout, cancelled, partial. Empty: any end.</summary>
    public List<string> States { get; set; } = [];

    /// <inheritdoc/>
    public override void Validate(List<string> errors)
    {
        base.Validate(errors);

        SourceType = OneOf(SourceType, "sourceType", errors, "job", "workflow");

        if (SourceId == Guid.Empty)
            errors.Add("sourceId: Choose the job or workflow to watch.");

        States ??= [];

        var states = new List<string>();

        foreach (var state in States)
        {
            var known = AllStates.FirstOrDefault(s => string.Equals(s, state?.Trim(), StringComparison.OrdinalIgnoreCase));

            if (known == null)
                errors.Add($"states: '{state}' is not one of {string.Join(", ", AllStates)}.");
            else if (!states.Contains(known))
                states.Add(known);
        }

        if (SourceType == "job" && states.Contains("partial"))
            errors.Add("states: A job cannot end partially; only a workflow can.");

        States = states;
    }
}

/// <summary>
/// Settings of a <see cref="WorkflowTriggerKind.Polling"/> trigger: every few seconds an HTTP request is sent, or a job
/// runs, and a run starts when the condition is true.
/// </summary>
/// <remarks>
/// <para>The event of an HTTP request: <c>{ response: { status, headers, body } }</c>; the body is parsed when it is JSON.
/// The event of a job: <c>{ occurrenceId, status, result, error }</c>.</para>
/// <para>The HTTP request is sent by the API: its settings and secrets are in the database, and nothing is left behind
/// for every check. A job runs on its worker, where the worker's own connections are: a SQL query of the SQL worker
/// uses a connection that only the worker knows, and a connector job uses a connector connection.</para>
/// </remarks>
public sealed class PollingTriggerConfig : EventTriggerConfig
{
    /// <summary>Seconds between two checks.</summary>
    public int IntervalSeconds { get; set; } = 60;

    /// <summary><c>http</c>, <c>job</c> or <c>connector</c>.</summary>
    public string Source { get; set; } = "http";

    /// <summary>The request, for <c>http</c>.</summary>
    public HttpProbeConfig Http { get; set; }

    /// <summary>The job to run, for <c>job</c>; its result is the event's <c>result</c>.</summary>
    public Guid? JobId { get; set; }

    /// <summary>The connector action to call, for <c>connector</c>: each new item of its answer starts a run.</summary>
    public ConnectorProbeConfig Connector { get; set; }

    /// <summary>
    /// One <c>{{ … }}</c> expression whose value names what was found, for example the id of the newest row. A run starts
    /// only when it differs from the value of the last run. Optional: without it every check whose condition is true starts one.
    /// </summary>
    public string DedupeKey { get; set; }

    /// <inheritdoc/>
    [JsonIgnore]
    public override IEnumerable<string> SecretNames => Http?.SecretHeaders?.Values.Where(v => !string.IsNullOrWhiteSpace(v)) ?? [];

    /// <inheritdoc/>
    public override void Validate(List<string> errors)
    {
        base.Validate(errors);

        CheckRange(IntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds, "intervalSeconds", errors);

        Source = OneOf(Source ?? "http", "source", errors, "http", "job", "connector");
        DedupeKey = Trim(DedupeKey);

        if (DedupeKey != null)
            EventTriggerExpressions.ValidateValue(DedupeKey, "dedupeKey", errors);

        if (Source == "connector")
        {
            JobId = null;
            Http = null;

            if (Connector == null)
                errors.Add("connector: Choose the connection and what to watch.");
            else
                Connector.Validate(errors);

            if (DedupeKey != null)
                errors.Add("dedupeKey: A connector trigger tells items apart by their id.");
        }
        else if (Source == "http")
        {
            JobId = null;
            Connector = null;

            if (Http == null)
                errors.Add("http: The request is missing.");
            else
                Http.Validate(errors);
        }
        else if (Source == "job")
        {
            Http = null;
            Connector = null;

            if (JobId is null || JobId == Guid.Empty)
                errors.Add("jobId: Choose the job to run.");
        }
    }
}

/// <summary>
/// What a connector polling trigger watches: an action of a connection that lists items, such as new e-mails or new
/// comments. Each item the trigger has not seen starts a run with the item as its event; the first check only notes what
/// is there.
/// </summary>
/// <remarks>
/// The request is sent by the API, like the <c>http</c> source, with the connection's secrets or sign-in. The event is
/// <c>{ item, connection, action }</c>.
/// </remarks>
public sealed partial class ConnectorProbeConfig
{
    /// <summary>Most runs one check starts; the rest start on the next checks.</summary>
    public const int MaxRunsPerCheck = 50;

    /// <summary>Name of the connection, of the trigger's project.</summary>
    public string Connection { get; set; }

    /// <summary>
    /// A trigger the connector describes, such as newMessages. It names the action and where the items and their ids are.
    /// Without it <see cref="Action"/> and <see cref="IdPath"/> are needed.
    /// </summary>
    public string Trigger { get; set; }

    /// <summary>The action to call. Ignored when <see cref="Trigger"/> is set.</summary>
    public string Action { get; set; }

    /// <summary>Input of the action. With a trigger, it is laid over the trigger's own input.</summary>
    public JsonObject Input { get; set; }

    /// <summary>Where the list is in the answer, such as data or messages. Empty: the answer is the list.</summary>
    public string ItemsPath { get; set; }

    /// <summary>Where an item's id is, such as id.</summary>
    public string IdPath { get; set; }

    /// <summary>Seconds to wait for the answer.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Adds what is wrong to <paramref name="errors"/>.
    /// </summary>
    public void Validate(List<string> errors)
    {
        Connection = Connection?.Trim();
        Trigger = string.IsNullOrWhiteSpace(Trigger) ? null : Trigger.Trim();
        Action = string.IsNullOrWhiteSpace(Action) ? null : Action.Trim();
        ItemsPath = string.IsNullOrWhiteSpace(ItemsPath) ? null : ItemsPath.Trim();
        IdPath = string.IsNullOrWhiteSpace(IdPath) ? null : IdPath.Trim();

        if (string.IsNullOrEmpty(Connection) || !NamePattern().IsMatch(Connection))
            errors.Add("connector.connection: Choose a connection.");

        if (Trigger == null)
        {
            if (Action == null)
                errors.Add("connector.action: Choose a trigger of the connector, or an action.");

            if (IdPath == null)
                errors.Add("connector.idPath: Say where the id of an item is.");
        }

        foreach (var (path, name) in new[] { (ItemsPath, "itemsPath"), (IdPath, "idPath") })
        {
            if (path != null && !PathPattern().IsMatch(path))
                errors.Add($"connector.{name}: Use property names joined by dots, such as data or entry.id.");
        }

        if (TimeoutSeconds is < 1 or > 120)
            errors.Add("connector.timeoutSeconds: It must be from 1 to 120.");
    }

    /// <summary>
    /// The value at a dotted path, such as <c>data</c> or <c>$.entry.id</c>; null when it is not there.
    /// </summary>
    public static JsonNode At(JsonNode node, string path)
    {
        if (string.IsNullOrEmpty(path) || path == "$")
            return node;

        foreach (var part in (path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path).Split('.'))
        {
            node = node switch
            {
                JsonObject obj => obj[part],
                JsonArray array when int.TryParse(part, out var index) && index >= 0 && index < array.Count => array[index],
                _ => null
            };

            if (node == null)
                return null;
        }

        return node;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^(\$\.)?[A-Za-z0-9_\-]+(\.[A-Za-z0-9_\-]+)*$")]
    private static partial Regex PathPattern();
}

/// <summary>
/// The HTTP request of a polling trigger.
/// </summary>
public sealed class HttpProbeConfig
{
    private static readonly string[] _methods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"];

    /// <summary>Absolute http or https address.</summary>
    public string Url { get; set; }

    /// <summary>Method. Default GET.</summary>
    public string Method { get; set; } = "GET";

    /// <summary>Headers.</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>Headers whose value is a secret of the project: header name to secret name (for example Authorization).</summary>
    public Dictionary<string, string> SecretHeaders { get; set; } = [];

    /// <summary>Body. Sent as JSON when it is JSON, as text otherwise.</summary>
    public string Body { get; set; }

    /// <summary>Seconds to wait for the answer.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Checks the request.
    /// </summary>
    public void Validate(List<string> errors)
    {
        Url = Url?.Trim();

        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            errors.Add("http.url: It must be an absolute http or https address.");
        else if (!string.IsNullOrEmpty(uri.UserInfo))
            errors.Add("http.url: Put credentials in a secret header, not in the address.");

        Method = (Method ?? "GET").Trim().ToUpperInvariant();

        if (!_methods.Contains(Method))
            errors.Add($"http.method: It must be one of {string.Join(", ", _methods)}.");

        Headers ??= [];
        SecretHeaders ??= [];

        // The headers a connector may set; besides, the body's type, and credentials when they come from a secret.
        foreach (var name in Headers.Keys)
        {
            if (!Fulow.Application.Connectors.ConnectorRequestBuilder.IsHeaderAllowed(name) && !string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                errors.Add($"http.headers: '{name}' cannot be set.");
        }

        foreach (var name in SecretHeaders.Keys)
        {
            if (!Fulow.Application.Connectors.ConnectorRequestBuilder.IsHeaderAllowed(name) && !string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase))
                errors.Add($"http.secretHeaders: '{name}' cannot be set.");
        }

        if (Headers.Keys.Intersect(SecretHeaders.Keys, StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } both)
            errors.Add($"http.headers: '{both}' is set both as a header and from a secret.");

        SecretHeaders = SecretHeaders.ToDictionary(h => h.Key, h => h.Value?.Trim().ToLowerInvariant());

        foreach (var (name, secret) in SecretHeaders)
        {
            if (string.IsNullOrEmpty(secret))
                errors.Add($"http.secretHeaders: '{name}' names no secret.");
        }

        if (TimeoutSeconds is < 1 or > 120)
            errors.Add("http.timeoutSeconds: It must be from 1 to 120.");

        if (Body?.Length > 64 * 1024)
            errors.Add("http.body: It may have at most 65536 characters.");
    }
}

/// <summary>
/// Settings of an <see cref="WorkflowTriggerKind.Email"/> trigger: a run starts for every new mail in an IMAP folder.
/// </summary>
/// <remarks>
/// The event: <c>{ messageId, uid, folder, from, to, cc, replyTo, subject, date, headers, text, html, attachments }</c>;
/// addresses are <c>{ name, address }</c>, attachments <c>{ fileName, contentType, size }</c> (their content is not read).
/// </remarks>
public sealed class EmailTriggerConfig : EventTriggerConfig
{
    /// <summary>IMAP server.</summary>
    public string Host { get; set; }

    /// <summary>Port. Default 993.</summary>
    public int Port { get; set; } = 993;

    /// <summary><c>ssl</c>, <c>starttls</c> or <c>none</c>.</summary>
    public string Security { get; set; } = "ssl";

    /// <summary>User name.</summary>
    public string Username { get; set; }

    /// <summary>Secret of the project with the password.</summary>
    [Milvasoft.Interception.Interceptors.Logging.LogMasked]
    public string PasswordSecret { get; set; }

    /// <summary>Folder. Default INBOX.</summary>
    public string Folder { get; set; } = "INBOX";

    /// <summary>Only mail whose sender contains this text.</summary>
    public string FromContains { get; set; }

    /// <summary>Only mail whose subject contains this text.</summary>
    public string SubjectContains { get; set; }

    /// <summary>Only unread mail. When false, only mail that arrives after the trigger starts.</summary>
    public bool UnseenOnly { get; set; } = true;

    /// <summary><c>markRead</c>, <c>move</c>, <c>delete</c> or <c>none</c>.</summary>
    public string AfterProcessing { get; set; } = "markRead";

    /// <summary>Folder to move mail to, for <c>move</c>.</summary>
    public string MoveToFolder { get; set; }

    /// <summary>Seconds between two checks.</summary>
    public int IntervalSeconds { get; set; } = 60;

    /// <summary>Most mail handled in one check.</summary>
    public int MaxMessagesPerCheck { get; set; } = 20;

    /// <summary>Whether the HTML body is in the event.</summary>
    public bool IncludeHtml { get; set; } = true;

    /// <summary>Longest text and HTML body; longer ones are cut.</summary>
    public int MaxBodyChars { get; set; } = 100_000;

    /// <inheritdoc/>
    [JsonIgnore]
    public override IEnumerable<string> SecretNames => PasswordSecret == null ? [] : [PasswordSecret];

    /// <inheritdoc/>
    public override void Validate(List<string> errors)
    {
        base.Validate(errors);

        Host = CheckHost(Host, "host", errors);
        CheckRange(Port, 1, 65535, "port", errors);
        Security = OneOf(Security ?? "ssl", "security", errors, "ssl", "starttls", "none");
        Username = Trim(Username);
        PasswordSecret = SecretName(PasswordSecret);

        if (Username == null)
            errors.Add("username: A user name is needed.");

        if (PasswordSecret == null)
            errors.Add("passwordSecret: Choose the secret with the password.");

        Folder = Trim(Folder) ?? "INBOX";
        FromContains = Trim(FromContains);
        SubjectContains = Trim(SubjectContains);
        AfterProcessing = OneOf(AfterProcessing ?? "markRead", "afterProcessing", errors, "markRead", "move", "delete", "none");
        MoveToFolder = Trim(MoveToFolder);

        if (AfterProcessing == "move" && MoveToFolder == null)
            errors.Add("moveToFolder: Name the folder to move mail to.");

        if (AfterProcessing == "none" && UnseenOnly)
            errors.Add("afterProcessing: With only unread mail, mail must be marked read, moved or deleted, or it would start runs again.");

        CheckRange(IntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds, "intervalSeconds", errors);
        CheckRange(MaxMessagesPerCheck, 1, 100, "maxMessagesPerCheck", errors);
        CheckRange(MaxBodyChars, 100, 1_000_000, "maxBodyChars", errors);
    }
}

/// <summary>
/// Settings of a trigger that stays connected to a stream of events and starts a run for every event (or batch):
/// a queue, a database's change stream or a WebSocket.
/// </summary>
public interface IStreamTriggerConfig
{
    /// <summary><c>perMessage</c>: a run for every event; <c>batch</c>: a run for every batch.</summary>
    string Mode { get; }

    /// <summary>Most events received at a time (a batch).</summary>
    int BatchSize { get; }

    /// <summary>Most runs it started that may be active at a time; nothing is received while they are.</summary>
    int MaxConcurrentRuns { get; }

    /// <summary><c>json</c> or <c>text</c>: how a message body is read.</summary>
    string BodyFormat { get; }

    /// <summary>Name of the source in events, such as the broker.</summary>
    [JsonIgnore]
    string SourceName { get; }

    /// <summary>Queue, topic, tables or address, as events name it.</summary>
    [JsonIgnore]
    string StreamName { get; }
}

/// <summary>
/// Settings of a <see cref="WorkflowTriggerKind.Queue"/> trigger: a run starts for every message (or batch of messages)
/// of a queue or topic. A message is acknowledged once its run is created.
/// </summary>
/// <remarks>
/// <para>The event of one message: <c>{ messageId, body, headers, broker, queue, receivedAt }</c>; a batch is
/// <c>{ messages: [...], count }</c>. The body is parsed when <see cref="BodyFormat"/> is json and it is JSON.</para>
/// <para>Where things are, by broker. RabbitMQ: <see cref="ConnectionSecret"/> is the amqp(s) URI, <see cref="Queue"/>
/// the queue. Kafka: <see cref="BootstrapServers"/>, <see cref="Queue"/> the topic, <see cref="GroupId"/>; with a
/// <see cref="Username"/>, <see cref="ConnectionSecret"/> is the SASL password. SQS: <see cref="Queue"/> is the queue
/// URL, <see cref="Username"/> the access key id, <see cref="ConnectionSecret"/> the secret access key,
/// <see cref="Region"/>, and <see cref="ServiceUrl"/> for another endpoint. Azure Service Bus: <see cref="ConnectionSecret"/>
/// is the connection string, <see cref="Queue"/> the queue or topic, <see cref="Subscription"/> the subscription of a topic.</para>
/// <para>MQTT: <see cref="Url"/> is <c>mqtt://host:1883</c> or <c>mqtts://</c>, <see cref="Queue"/> the topic filter
/// (<c>+</c> and <c>#</c> allowed), <see cref="Qos"/>; with a <see cref="Username"/>, <see cref="ConnectionSecret"/> is the
/// password. The session is kept by the broker under the trigger's client id, so QoS 1 and 2 messages sent while the
/// trigger was away arrive when it is back. NATS: <see cref="Url"/> is <c>nats://host:4222</c>, <see cref="Queue"/> the
/// subject; with <see cref="Stream"/> it is a durable JetStream consumer (<see cref="GroupId"/> its name) whose messages
/// are acknowledged, without it a core NATS subscription (at most once, <see cref="GroupId"/> its queue group);
/// <see cref="ConnectionSecret"/> is the password with a <see cref="Username"/>, the token without. Redis Streams:
/// <see cref="ConnectionSecret"/> is the connection string (<c>host:6379,password=…</c> or <c>redis://</c>),
/// <see cref="Queue"/> the stream key, <see cref="GroupId"/> the consumer group, made at the end of the stream when it
/// is not there. Google Pub/Sub: <see cref="Queue"/> the subscription id, <see cref="ProjectId"/> the Google Cloud
/// project, <see cref="ConnectionSecret"/> the service account key (JSON); <see cref="ServiceUrl"/> an emulator
/// (<c>http://host:8085</c>), which needs no key.</para>
/// </remarks>
public sealed partial class QueueTriggerConfig : EventTriggerConfig, IStreamTriggerConfig
{
    /// <summary>The brokers.</summary>
    public static readonly string[] Brokers = ["rabbitmq", "kafka", "sqs", "serviceBus", "mqtt", "nats", "redisStreams", "pubsub"];

    /// <summary>One of <see cref="Brokers"/>.</summary>
    public string Broker { get; set; }

    /// <summary>Secret of the project: the URI, connection string, password, token or key, by broker.</summary>
    [Milvasoft.Interception.Interceptors.Logging.LogMasked]
    public string ConnectionSecret { get; set; }

    /// <summary>Queue, topic, subject, stream key, subscription or queue URL, by broker.</summary>
    public string Queue { get; set; }

    /// <summary>Subscription of a Service Bus topic.</summary>
    public string Subscription { get; set; }

    /// <summary>Kafka bootstrap servers.</summary>
    public string BootstrapServers { get; set; }

    /// <summary>Kafka consumer group, NATS durable consumer or queue group, Redis consumer group, MQTT client id. Default: one of its own for the trigger.</summary>
    public string GroupId { get; set; }

    /// <summary>Kafka SASL user name, SQS access key id, MQTT or NATS user name.</summary>
    public string Username { get; set; }

    /// <summary>Kafka SASL mechanism: plain, scramSha256 or scramSha512.</summary>
    public string SaslMechanism { get; set; }

    /// <summary>SQS region.</summary>
    public string Region { get; set; }

    /// <summary>SQS endpoint other than AWS (LocalStack), or a Pub/Sub emulator.</summary>
    public string ServiceUrl { get; set; }

    /// <summary>Address of an MQTT or NATS server: <c>mqtt://</c>, <c>mqtts://</c>, <c>nats://</c> or <c>tls://</c>.</summary>
    public string Url { get; set; }

    /// <summary>NATS JetStream stream; empty for a core NATS subscription.</summary>
    public string Stream { get; set; }

    /// <summary>MQTT quality of service of the subscription: 0, 1 or 2. Default 1.</summary>
    public int Qos { get; set; } = 1;

    /// <summary>Google Cloud project of a Pub/Sub subscription.</summary>
    public string ProjectId { get; set; }

    /// <inheritdoc/>
    public string Mode { get; set; } = "perMessage";

    /// <inheritdoc/>
    public int BatchSize { get; set; } = 10;

    /// <inheritdoc/>
    public int MaxConcurrentRuns { get; set; } = 5;

    /// <inheritdoc/>
    public string BodyFormat { get; set; } = "json";

    /// <inheritdoc/>
    [JsonIgnore]
    public string SourceName => Broker;

    /// <inheritdoc/>
    [JsonIgnore]
    public string StreamName => Queue;

    /// <inheritdoc/>
    [JsonIgnore]
    public override IEnumerable<string> SecretNames => ConnectionSecret == null ? [] : [ConnectionSecret];

    /// <inheritdoc/>
    public override void Validate(List<string> errors)
    {
        base.Validate(errors);

        Broker = OneOf(Broker, "broker", errors, Brokers);
        ConnectionSecret = SecretName(ConnectionSecret);
        Queue = Trim(Queue);
        Subscription = Trim(Subscription);
        BootstrapServers = Trim(BootstrapServers);
        GroupId = Trim(GroupId);
        Username = Trim(Username);
        Region = Trim(Region);
        ServiceUrl = Trim(ServiceUrl);
        SaslMechanism = Trim(SaslMechanism);
        Url = Trim(Url);
        Stream = Trim(Stream);
        ProjectId = Trim(ProjectId);

        if (Queue == null)
            errors.Add("queue: Name the queue or topic.");
        else if (Queue.Length > 500)
            errors.Add("queue: It may have at most 500 characters.");

        switch (Broker)
        {
            case "rabbitmq":
            case "serviceBus":
            case "redisStreams":
                if (ConnectionSecret == null)
                    errors.Add("connectionSecret: Choose the secret with the connection.");
                break;

            case "kafka":
                if (BootstrapServers == null)
                    errors.Add("bootstrapServers: Name the bootstrap servers.");
                else
                {
                    foreach (var server in BootstrapServers.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (server.LastIndexOf(':') is var colon && (colon <= 0 || !int.TryParse(server[(colon + 1)..], out var port) || port is < 1 or > 65535))
                            errors.Add($"bootstrapServers: '{server}' is not host:port.");
                    }
                }

                if (Username != null && ConnectionSecret == null)
                    errors.Add("connectionSecret: Choose the secret with the SASL password.");

                if (SaslMechanism != null)
                    SaslMechanism = OneOf(SaslMechanism, "saslMechanism", errors, "plain", "scramSha256", "scramSha512");
                break;

            case "sqs":
                if (Queue != null && (!Uri.TryCreate(Queue, UriKind.Absolute, out var queueUrl) || queueUrl.Scheme is not ("http" or "https")))
                    errors.Add("queue: For SQS it is the queue URL.");

                if (Username == null || ConnectionSecret == null)
                    errors.Add("username: SQS needs an access key id, and connectionSecret the secret access key.");

                if (Region == null && ServiceUrl == null)
                    errors.Add("region: Name the region of the queue.");

                CheckHttpUrl(ServiceUrl, "serviceUrl", errors);
                break;

            case "mqtt":
                CheckUrl(Url, "url", errors, "mqtt", "mqtts");
                CheckRange(Qos, 0, 2, "qos", errors);

                if (Username != null && ConnectionSecret == null)
                    errors.Add("connectionSecret: Choose the secret with the password.");

                if (Queue != null && (Queue.Contains('#') && !Queue.EndsWith('#') || Queue.Split('/').Any(level => level.Length > 1 && (level.Contains('+') || level.Contains('#')))))
                    errors.Add("queue: In an MQTT topic filter + stands for a whole level and # only for the last one.");
                break;

            case "nats":
                // Several servers of a cluster may be listed, joined with commas.
                if (Url == null)
                    CheckUrl(null, "url", errors, "nats", "tls");
                else
                {
                    var servers = Url.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

                    foreach (var server in servers)
                        CheckUrl(server, "url", errors, "nats", "tls");

                    Url = string.Join(',', servers);
                }

                if (Queue != null && Queue.Any(char.IsWhiteSpace))
                    errors.Add("queue: A NATS subject has no spaces.");

                if (Stream != null && !NatsName().IsMatch(Stream))
                    errors.Add("stream: A JetStream stream name has letters, digits, - and _ only.");

                if (Stream != null && GroupId != null && !NatsName().IsMatch(GroupId))
                    errors.Add("groupId: A JetStream consumer name has letters, digits, - and _ only.");
                break;

            case "pubsub":
                if (ProjectId == null)
                    errors.Add("projectId: Name the Google Cloud project of the subscription.");

                if (ServiceUrl == null && ConnectionSecret == null)
                    errors.Add("connectionSecret: Choose the secret with the service account key (JSON).");

                CheckHttpUrl(ServiceUrl, "serviceUrl", errors);
                break;
        }

        // Fields of other brokers are dropped, so the stored settings say only what is used.
        if (Broker != "mqtt")
            Qos = 1;

        if (Broker is not ("mqtt" or "nats"))
            Url = null;

        if (Broker != "nats")
            Stream = null;

        if (Broker != "pubsub")
            ProjectId = null;

        if (Broker != "sqs")
            Region = null;

        if (Broker is not ("sqs" or "pubsub"))
            ServiceUrl = null;

        if (Broker != "serviceBus")
            Subscription = null;

        if (Broker != "kafka")
            (BootstrapServers, SaslMechanism) = (null, null);

        if (Broker is not ("kafka" or "sqs" or "mqtt" or "nats"))
            Username = null;

        if (Broker is not ("kafka" or "nats" or "redisStreams" or "mqtt"))
            GroupId = null;

        Mode = OneOf(Mode ?? "perMessage", "mode", errors, "perMessage", "batch");
        BodyFormat = OneOf(BodyFormat ?? "json", "bodyFormat", errors, "json", "text");
        CheckRange(BatchSize, 1, Broker == "sqs" ? 10 : 100, "batchSize", errors);
        CheckRange(MaxConcurrentRuns, 1, 100, "maxConcurrentRuns", errors);
    }

    /// <summary>
    /// Checks an address whose scheme must be one of <paramref name="schemes"/>.
    /// </summary>
    internal static void CheckUrl(string url, string path, List<string> errors, params string[] schemes)
    {
        if (url == null)
            errors.Add($"{path}: The address of the server is needed, such as {schemes[0]}://host.");
        else if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !schemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase) || string.IsNullOrEmpty(uri.Host))
            errors.Add($"{path}: It must be a {string.Join(" or ", schemes.Select(s => s + "://"))} address.");
        else if (!string.IsNullOrEmpty(uri.UserInfo))
            errors.Add($"{path}: Put credentials in the user name and the secret, not in the address.");
    }

    internal static void CheckHttpUrl(string url, string path, List<string> errors)
    {
        if (url != null && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
            errors.Add($"{path}: It must be an absolute http or https address.");
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,200}$")]
    private static partial Regex NatsName();
}

/// <summary>
/// Settings of a <see cref="WorkflowTriggerKind.Database"/> trigger: a run starts for every row inserted, updated or
/// deleted in the chosen tables of a PostgreSQL database, read from its logical replication stream (pgoutput).
/// </summary>
/// <remarks>
/// <para>The server needs <c>wal_level = logical</c>, and the user the REPLICATION attribute (or the
/// <c>rds_replication</c> role) and the right to create a publication on the tables. The trigger makes its publication
/// and its replication slot when they are not there. The slot keeps the position of the last change whose run was
/// created, so the trigger goes on from there after a restart; changes made while it was away are not lost. A slot
/// keeps WAL on the server until it is read, so it is dropped when the trigger is deleted.</para>
/// <para>The event of one change: <c>{ operation, schema, table, row, oldRow, lsn, commitLsn, transactionId,
/// commitTime, receivedAt }</c>. <c>row</c> is the new row (null for a delete), <c>oldRow</c> the old one when the table's
/// REPLICA IDENTITY sends it (FULL for every column, the key otherwise). Values come as their text, except numbers,
/// booleans and JSON, which keep their type. A batch is <c>{ messages: [...], count }</c>.</para>
/// <para>The changes of one transaction are held until it commits; the position moves on once all of them started their runs.</para>
/// </remarks>
public sealed partial class DatabaseTriggerConfig : EventTriggerConfig, IStreamTriggerConfig
{
    /// <summary>The operations.</summary>
    public static readonly string[] AllOperations = ["insert", "update", "delete", "truncate"];

    /// <summary>Only <c>postgres</c> for now.</summary>
    public string Engine { get; set; } = "postgres";

    /// <summary>Secret of the project with the connection string (<c>Host=…;Database=…;Username=…;Password=…</c>).</summary>
    [Milvasoft.Interception.Interceptors.Logging.LogMasked]
    public string ConnectionSecret { get; set; }

    /// <summary>Tables, as <c>table</c> or <c>schema.table</c>.</summary>
    public List<string> Tables { get; set; } = [];

    /// <summary>The operations that start a run. Empty: insert, update and delete.</summary>
    public List<string> Operations { get; set; } = [];

    /// <summary>Publication to read. Default: one of its own for the trigger, made with the tables.</summary>
    public string Publication { get; set; }

    /// <summary>Replication slot. Default: one of its own for the trigger.</summary>
    public string Slot { get; set; }

    /// <inheritdoc/>
    public string Mode { get; set; } = "perMessage";

    /// <inheritdoc/>
    public int BatchSize { get; set; } = 10;

    /// <inheritdoc/>
    public int MaxConcurrentRuns { get; set; } = 5;

    /// <inheritdoc/>
    [JsonIgnore]
    public string BodyFormat => "json";

    /// <inheritdoc/>
    [JsonIgnore]
    public string SourceName => Engine;

    /// <inheritdoc/>
    [JsonIgnore]
    public string StreamName => string.Join(',', Tables ?? []);

    /// <inheritdoc/>
    [JsonIgnore]
    public override IEnumerable<string> SecretNames => ConnectionSecret == null ? [] : [ConnectionSecret];

    /// <summary>The publication of a trigger: its own, or the one named.</summary>
    // Named as before Milvaion was renamed Fulow, so the triggers made then find their publication and slot.
    public string PublicationFor(Guid triggerId) => Publication ?? $"milvaion_{triggerId:N}";

    /// <summary>The slot of a trigger: its own, or the one named.</summary>
    public string SlotFor(Guid triggerId) => Slot ?? $"milvaion_{triggerId:N}";

    /// <summary>The operations that start a run.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> EffectiveOperations => Operations is { Count: > 0 } ? Operations : ["insert", "update", "delete"];

    /// <inheritdoc/>
    public override void Validate(List<string> errors)
    {
        base.Validate(errors);

        Engine = OneOf(Engine ?? "postgres", "engine", errors, "postgres");
        ConnectionSecret = SecretName(ConnectionSecret);
        Publication = Trim(Publication)?.ToLowerInvariant();
        Slot = Trim(Slot)?.ToLowerInvariant();

        if (ConnectionSecret == null)
            errors.Add("connectionSecret: Choose the secret with the connection string.");

        var tables = new List<string>();

        foreach (var table in Tables ?? [])
        {
            var name = Trim(table);

            if (name == null || !TableName().IsMatch(name))
                errors.Add($"tables: '{table}' is not a table name; write table or schema.table.");
            else if (!tables.Contains(name, StringComparer.OrdinalIgnoreCase))
                tables.Add(name);
        }

        if (tables.Count == 0)
            errors.Add("tables: Name at least one table.");
        else if (tables.Count > 100)
            errors.Add("tables: At most 100 tables.");

        Tables = tables;

        var operations = new List<string>();

        foreach (var operation in Operations ?? [])
        {
            var known = AllOperations.FirstOrDefault(o => string.Equals(o, operation?.Trim(), StringComparison.OrdinalIgnoreCase));

            if (known == null)
                errors.Add($"operations: '{operation}' is not one of {string.Join(", ", AllOperations)}.");
            else if (!operations.Contains(known))
                operations.Add(known);
        }

        Operations = operations;

        if (Publication != null && !Identifier().IsMatch(Publication))
            errors.Add("publication: Use lower-case letters, digits and _, starting with a letter.");

        if (Slot != null && !Identifier().IsMatch(Slot))
            errors.Add("slot: Use lower-case letters, digits and _, starting with a letter.");

        Mode = OneOf(Mode ?? "perMessage", "mode", errors, "perMessage", "batch");
        CheckRange(BatchSize, 1, 100, "batchSize", errors);
        CheckRange(MaxConcurrentRuns, 1, 100, "maxConcurrentRuns", errors);
    }

    /// <summary>
    /// The schema and name of a table as written in the settings (the schema is public when it is not written).
    /// </summary>
    public static (string Schema, string Name) SplitTable(string table)
    {
        var dot = table.IndexOf('.');

        return dot < 0 ? ("public", table) : (table[..dot], table[(dot + 1)..]);
    }

    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_$]{0,62}\.)?[A-Za-z_][A-Za-z0-9_$]{0,62}$")]
    private static partial Regex TableName();

    [GeneratedRegex(@"^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex Identifier();
}

/// <summary>
/// Settings of a <see cref="WorkflowTriggerKind.WebSocket"/> trigger: the trigger stays connected to a WebSocket of
/// another service and every message (or batch) starts a run. When the connection drops it connects again, waiting
/// longer each time up to <see cref="ReconnectMaxSeconds"/>.
/// </summary>
/// <remarks>
/// The event of a message: <c>{ body, url, receivedAt, connectedAt }</c>. A WebSocket has no acknowledgements: a message
/// that arrives while the trigger is not connected, or that could not start its run before the trigger stopped, is lost.
/// </remarks>
public sealed class WebSocketTriggerConfig : EventTriggerConfig, IStreamTriggerConfig
{
    /// <summary>The ws:// or wss:// address.</summary>
    public string Url { get; set; }

    /// <summary>Headers of the connection request.</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>Headers whose value is a secret of the project: header name to secret name (for example Authorization).</summary>
    public Dictionary<string, string> SecretHeaders { get; set; } = [];

    /// <summary>Messages sent after every connect, such as a subscription request. Sent as text.</summary>
    public List<string> InitialMessages { get; set; } = [];

    /// <summary>Subprotocol to ask for. Optional.</summary>
    public string Subprotocol { get; set; }

    /// <summary>Seconds waited before the first reconnect; doubled after every failure.</summary>
    public int ReconnectMinSeconds { get; set; } = 1;

    /// <summary>Most seconds waited between two reconnects.</summary>
    public int ReconnectMaxSeconds { get; set; } = 60;

    /// <inheritdoc/>
    public string Mode { get; set; } = "perMessage";

    /// <inheritdoc/>
    public int BatchSize { get; set; } = 10;

    /// <inheritdoc/>
    public int MaxConcurrentRuns { get; set; } = 5;

    /// <inheritdoc/>
    public string BodyFormat { get; set; } = "json";

    /// <inheritdoc/>
    [JsonIgnore]
    public string SourceName => "websocket";

    /// <inheritdoc/>
    [JsonIgnore]
    public string StreamName => Url;

    /// <inheritdoc/>
    [JsonIgnore]
    public override IEnumerable<string> SecretNames => SecretHeaders?.Values.Where(v => !string.IsNullOrWhiteSpace(v)) ?? [];

    /// <inheritdoc/>
    public override void Validate(List<string> errors)
    {
        base.Validate(errors);

        Url = Trim(Url);

        if (Url == null || !Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("ws" or "wss"))
            errors.Add("url: It must be an absolute ws:// or wss:// address.");
        else if (!string.IsNullOrEmpty(uri.UserInfo))
            errors.Add("url: Put credentials in a secret header, not in the address.");

        Headers ??= [];
        SecretHeaders ??= [];

        foreach (var name in Headers.Keys.Concat(SecretHeaders.Keys))
        {
            if (string.IsNullOrWhiteSpace(name) || name.Any(c => c <= ' ' || c == ':' || c > '~'))
                errors.Add($"headers: '{name}' is not a header name.");
            else if (name.Equals("Host", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Sec-WebSocket", StringComparison.OrdinalIgnoreCase)
                     || name.Equals("Connection", StringComparison.OrdinalIgnoreCase) || name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase))
                errors.Add($"headers: '{name}' is set by the connection itself.");
        }

        if (Headers.Keys.Intersect(SecretHeaders.Keys, StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } both)
            errors.Add($"headers: '{both}' is set both as a header and from a secret.");

        SecretHeaders = SecretHeaders.ToDictionary(h => h.Key, h => SecretName(h.Value));

        foreach (var (name, secret) in SecretHeaders)
        {
            if (secret == null)
                errors.Add($"secretHeaders: '{name}' names no secret.");
        }

        InitialMessages = [.. (InitialMessages ?? []).Where(m => !string.IsNullOrEmpty(m))];

        if (InitialMessages.Count > 20)
            errors.Add("initialMessages: At most 20 messages.");

        if (InitialMessages.Any(m => m.Length > 64 * 1024))
            errors.Add("initialMessages: A message may have at most 65536 characters.");

        Subprotocol = Trim(Subprotocol);
        CheckRange(ReconnectMinSeconds, 1, 300, "reconnectMinSeconds", errors);
        CheckRange(ReconnectMaxSeconds, 1, 3600, "reconnectMaxSeconds", errors);

        if (ReconnectMaxSeconds < ReconnectMinSeconds)
            errors.Add("reconnectMaxSeconds: It cannot be less than reconnectMinSeconds.");

        Mode = OneOf(Mode ?? "perMessage", "mode", errors, "perMessage", "batch");
        BodyFormat = OneOf(BodyFormat ?? "json", "bodyFormat", errors, "json", "text");
        CheckRange(BatchSize, 1, 100, "batchSize", errors);
        CheckRange(MaxConcurrentRuns, 1, 100, "maxConcurrentRuns", errors);
    }
}

/// <summary>
/// Settings of a <see cref="WorkflowTriggerKind.File"/> trigger: a run starts for every new file on an SFTP server, in
/// an S3 compatible bucket, an Azure Blob Storage container or a Google Cloud Storage bucket whose name matches a
/// pattern. A file is new when its path, size and time (or ETag) were not seen.
/// </summary>
/// <remarks>
/// <para>The event: <c>{ protocol, host | bucket, path, name, size, modifiedAt, etag }</c>.</para>
/// <para>Azure Blob: <see cref="Bucket"/> is the container, <see cref="ConnectionSecret"/> the storage account's
/// connection string. Google Cloud Storage: <see cref="Bucket"/> is the bucket, <see cref="ConnectionSecret"/> the
/// service account key (JSON), <see cref="ServiceUrl"/> another endpoint (an emulator), which needs no key.</para>
/// </remarks>
public sealed class FileTriggerConfig : EventTriggerConfig
{
    /// <summary>The protocols.</summary>
    public static readonly string[] Protocols = ["sftp", "s3", "azureBlob", "gcs"];

    /// <summary>One of <see cref="Protocols"/>.</summary>
    public string Protocol { get; set; }

    /// <summary>Secret of the project with the Azure Storage connection string, or the Google service account key (JSON).</summary>
    [Milvasoft.Interception.Interceptors.Logging.LogMasked]
    public string ConnectionSecret { get; set; }

    /// <summary>SFTP server.</summary>
    public string Host { get; set; }

    /// <summary>SFTP port. Default 22.</summary>
    public int Port { get; set; } = 22;

    /// <summary>SFTP user name.</summary>
    public string Username { get; set; }

    /// <summary>Secret of the project with the SFTP password.</summary>
    [Milvasoft.Interception.Interceptors.Logging.LogMasked]
    public string PasswordSecret { get; set; }

    /// <summary>Secret of the project with the SFTP private key (OpenSSH or PEM).</summary>
    [Milvasoft.Interception.Interceptors.Logging.LogMasked]
    public string PrivateKeySecret { get; set; }

    /// <summary>SFTP directory.</summary>
    public string Path { get; set; }

    /// <summary>S3 bucket.</summary>
    public string Bucket { get; set; }

    /// <summary>S3 key prefix.</summary>
    public string Prefix { get; set; }

    /// <summary>S3 region.</summary>
    public string Region { get; set; }

    /// <summary>S3 compatible endpoint other than AWS (MinIO, R2, …).</summary>
    public string ServiceUrl { get; set; }

    /// <summary>S3 access key id.</summary>
    public string AccessKeyId { get; set; }

    /// <summary>Secret of the project with the S3 secret access key.</summary>
    [Milvasoft.Interception.Interceptors.Logging.LogMasked]
    public string SecretKeySecret { get; set; }

    /// <summary>Address buckets by path instead of by host name, as most S3 compatible servers need.</summary>
    public bool ForcePathStyle { get; set; } = true;

    /// <summary>Glob the path below the directory or prefix must match: <c>*</c>, <c>?</c>, <c>**</c>, <c>[abc]</c>. Default <c>*</c>.</summary>
    public string Pattern { get; set; } = "*";

    /// <summary>Whether files in subdirectories count.</summary>
    public bool Recursive { get; set; }

    /// <summary>Seconds between two checks.</summary>
    public int IntervalSeconds { get; set; } = 60;

    /// <summary>Most files handled in one check.</summary>
    public int MaxFilesPerCheck { get; set; } = 50;

    /// <summary><c>none</c>, <c>delete</c> or <c>move</c>, once the run is created.</summary>
    public string AfterProcessing { get; set; } = "none";

    /// <summary>Directory or prefix to move files to, for <c>move</c>.</summary>
    public string MoveTo { get; set; }

    /// <inheritdoc/>
    [JsonIgnore]
    public override IEnumerable<string> SecretNames => new[] { PasswordSecret, PrivateKeySecret, SecretKeySecret, ConnectionSecret }.Where(s => s != null);

    /// <inheritdoc/>
    public override void Validate(List<string> errors)
    {
        base.Validate(errors);

        Protocol = OneOf(Protocol, "protocol", errors, Protocols);
        PasswordSecret = SecretName(PasswordSecret);
        ConnectionSecret = SecretName(ConnectionSecret);
        PrivateKeySecret = SecretName(PrivateKeySecret);
        SecretKeySecret = SecretName(SecretKeySecret);
        Username = Trim(Username);
        Path = Trim(Path);
        Bucket = Trim(Bucket);
        Prefix = Prefix?.Trim() ?? string.Empty;
        Region = Trim(Region);
        ServiceUrl = Trim(ServiceUrl);
        AccessKeyId = Trim(AccessKeyId);
        MoveTo = Trim(MoveTo);
        Pattern = Trim(Pattern) ?? "*";

        if (Protocol == "sftp")
        {
            Host = CheckHost(Host, "host", errors);
            CheckRange(Port, 1, 65535, "port", errors);

            if (Username == null)
                errors.Add("username: A user name is needed.");

            if (PasswordSecret == null && PrivateKeySecret == null)
                errors.Add("passwordSecret: Choose the secret with the password or the private key.");

            if (Path == null || !Path.StartsWith('/'))
                errors.Add("path: Name the directory, from /.");

            Bucket = null;
            SecretKeySecret = null;
            AccessKeyId = null;
            ConnectionSecret = null;
        }
        else if (Protocol == "s3")
        {
            Host = null;
            PasswordSecret = null;
            PrivateKeySecret = null;

            if (Bucket == null || Bucket.Length > 255)
                errors.Add("bucket: Name the bucket.");

            if (AccessKeyId == null || SecretKeySecret == null)
                errors.Add("accessKeyId: S3 needs an access key id, and secretKeySecret the secret access key.");

            if (Region == null && ServiceUrl == null)
                errors.Add("region: Name the region of the bucket.");

            if (ServiceUrl != null && (!Uri.TryCreate(ServiceUrl, UriKind.Absolute, out var serviceUrl) || serviceUrl.Scheme is not ("http" or "https")))
                errors.Add("serviceUrl: It must be an absolute http or https address.");

            ConnectionSecret = null;
        }
        else if (Protocol is "azureBlob" or "gcs")
        {
            Host = null;
            PasswordSecret = null;
            PrivateKeySecret = null;
            SecretKeySecret = null;
            AccessKeyId = null;
            Region = null;

            if (Bucket == null || Bucket.Length > 255)
                errors.Add(Protocol == "azureBlob" ? "bucket: Name the container." : "bucket: Name the bucket.");

            if (Protocol == "azureBlob")
            {
                ServiceUrl = null;

                if (ConnectionSecret == null)
                    errors.Add("connectionSecret: Choose the secret with the storage account's connection string.");
            }
            else
            {
                if (ConnectionSecret == null && ServiceUrl == null)
                    errors.Add("connectionSecret: Choose the secret with the service account key (JSON).");

                QueueTriggerConfig.CheckHttpUrl(ServiceUrl, "serviceUrl", errors);
            }
        }

        if (!GlobPattern.TryCreate(Pattern, out _))
            errors.Add("pattern: It is not a valid pattern.");

        AfterProcessing = OneOf(AfterProcessing ?? "none", "afterProcessing", errors, "none", "delete", "move");

        if (AfterProcessing == "move" && MoveTo == null)
            errors.Add("moveTo: Name where to move files to.");

        CheckRange(IntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds, "intervalSeconds", errors);
        CheckRange(MaxFilesPerCheck, 1, 1000, "maxFilesPerCheck", errors);
    }
}
