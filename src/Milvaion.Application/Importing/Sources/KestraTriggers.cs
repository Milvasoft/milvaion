using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Importing.Sources;

public static partial class KestraImporter
{
    private sealed partial class FlowReader
    {
        /// <summary>
        /// Maps a Kestra trigger to an event trigger. False when the type is not one that maps.
        /// </summary>
        private bool EventTrigger(ImportWorkflowSpec spec, JsonObject trigger, string type, string id)
        {
            var full = trigger.Text("type") ?? string.Empty;
            var problems = new List<string>();
            var name = CommandMapping.CommandName(id);

            if (name.Length > 100)
                name = name[..100];

            bool In(string plugin) => full.Contains(plugin, StringComparison.Ordinal);

            var isTrigger = type.EndsWith("Trigger", StringComparison.Ordinal);
            var realtime = type is "RealtimeTrigger" or "RealTimeTrigger";
            ImportTriggerSpec result;
            string what;

            if (type == "Flow")
            {
                (result, what) = (FlowTrigger(trigger, id, problems), "flow trigger");
            }
            else if (!isTrigger)
            {
                return false;
            }
            else if (In(".http."))
            {
                (result, what) = (HttpTrigger(trigger, id, problems), "polling trigger");
            }
            else if (In(".jdbc."))
            {
                (result, what) = (JdbcTrigger(spec, trigger, id, type, problems), "polling trigger");
            }
            else if (In(".email.") || In(".mail.") || type == "MailReceivedTrigger")
            {
                (result, what) = (MailTrigger(trigger, id, problems), "mail trigger");
            }
            else if (In(".kafka.") || In(".amqp.") || In(".aws.sqs.") || In(".servicebus."))
            {
                (result, what) = (QueueTrigger(trigger, id, full, realtime, problems), "queue trigger");
            }
            else if (In(".fs.sftp.") || In(".aws.s3.") || In(".minio."))
            {
                (result, what) = (FileTrigger(trigger, id, full, problems), "file trigger");
            }
            else if (In(".nats.") || In(".mqtt.") || In(".gcp.pubsub.") || In(".pulsar.") || In(".eventhubs.") || In(".redis."))
            {
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
                    $"The trigger '{id}' ({full}) read a broker Milvaion's queue triggers do not support yet (RabbitMQ, Kafka, SQS and Azure Service Bus are). Have a job forward its messages to a webhook trigger instead."));
                return true;
            }
            else if (In(".mongodb."))
            {
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
                    $"The trigger '{id}' polled MongoDB. Milvaion has no MongoDB probe: create a job that runs the query and a polling trigger that runs that job, with a condition on its result."));
                return true;
            }
            else
            {
                return false;
            }

            if (result == null)
                return true;

            result.Name = name;

            foreach (var secret in SecretsOf(result).Where(s => !Context.Environment.SecretNames.Contains(s)))
                problems.Add($"Create the secret '{secret}'.");

            if (trigger["conditions"] is JsonArray { Count: > 0 } && type != "Flow")
                problems.Add("The trigger had conditions; they are not imported. Put them in the trigger's condition.");

            var errors = ImportTriggers.Check(result);

            problems.AddRange(errors.Select(e => $"Its settings are not complete: {e}"));

            result.NeedsAttention = problems.Count > 0 || errors.Count > 0;
            spec.Triggers.Add(result);

            _item.Notes.Add(new ImportNote(result.NeedsAttention ? ImportNoteLevel.Attention : ImportNoteLevel.Info,
                $"The trigger '{id}' becomes the {what} '{name}'" + (result.NeedsAttention ? ", created off until it is finished:" : ".")
                + (problems.Count > 0 ? " " + string.Join(" ", problems.Distinct()) : string.Empty)));

            return true;
        }

        /// <summary>
        /// Names of the secrets the settings read.
        /// </summary>
        private static IEnumerable<string> SecretsOf(ImportTriggerSpec trigger)
        {
            var config = trigger.Config ?? [];
            var names = config.Where(p => p.Key.EndsWith("Secret", StringComparison.Ordinal)).Select(p => p.Value.Text());

            if (config["http"]?["secretHeaders"] is JsonObject headers)
                names = names.Concat(headers.Select(h => h.Value.Text()));

            return names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        #region Flow

        private ImportTriggerSpec FlowTrigger(JsonObject trigger, string id, List<string> problems)
        {
            string source = null;
            var states = new List<string>();

            foreach (var condition in Conditions(trigger["conditions"]))
            {
                switch (ShortType(condition.Text("type")))
                {
                    case "ExecutionFlow" or "ExecutionFlowCondition":
                        source = $"{condition.Text("namespace") ?? _namespace}.{condition.Text("flowId")}";
                        break;

                    case "ExecutionStatus" or "ExecutionStatusCondition":
                        states.AddRange(States(condition["in"] as JsonArray, problems));

                        if (condition["notIn"] is JsonArray notIn)
                        {
                            var excluded = States(notIn, problems).ToHashSet();
                            states.AddRange(FlowTriggerConfig.AllStates.Where(s => !excluded.Contains(s)));
                        }

                        break;

                    case "ExecutionNamespace" or "ExecutionNamespaceCondition":
                        if (source == null)
                            problems.Add($"It watched every flow of the namespace '{condition.Text("namespace")}'; a flow trigger watches one workflow.");
                        break;

                    default:
                        problems.Add($"Its condition {condition.Text("type")} is not imported; put it in the trigger's condition.");
                        break;
                }
            }

            // Kestra 0.19+: preconditions.flows.
            if (trigger["preconditions"]?["flows"] is JsonArray flows && flows.OfType<JsonObject>().ToList() is { Count: > 0 } list)
            {
                source ??= $"{list[0].Text("namespace") ?? _namespace}.{list[0].Text("flowId")}";
                states.AddRange(States(list[0]["states"] as JsonArray, problems));

                if (list.Count > 1)
                    problems.Add($"It waited for {list.Count} flows together; this trigger watches '{source}' only. Add one flow trigger per flow, and a WaitForEvent step to join them.");
            }

            if (source == null || source.EndsWith('.'))
            {
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The trigger '{id}' started this flow when other flows ended, but names no flow, so it is not imported. Add a flow trigger on the workflow to watch."));
                return null;
            }

            if (source == _id)
            {
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The trigger '{id}' started this flow when it ended itself. A workflow cannot start itself, so it is not imported."));
                return null;
            }

            if (!ImportIds.Contains(source))
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The flow '{source}' that '{id}' watches is not in this import. On apply it is looked up among earlier imports and by name; if it is not found, the trigger is created off."));

            var config = new JsonObject
            {
                ["sourceType"] = "workflow",
                ["states"] = new JsonArray([.. states.Distinct().Select(s => (JsonNode)s)]),
            };

            if (trigger["inputs"] is JsonObject inputs && TriggerTemplate(inputs, FlowReferences, "inputs", problems) is JsonObject template)
                config["inputTemplate"] = template;

            return new ImportTriggerSpec { Kind = WorkflowTriggerKind.Flow, Config = config, SourceWorkflowRef = source };
        }

        private static IEnumerable<JsonObject> Conditions(JsonNode conditions) => conditions switch
        {
            JsonArray list => list.OfType<JsonObject>(),
            JsonObject map => map.Select(p => p.Value).OfType<JsonObject>(),
            _ => [],
        };

        private static IEnumerable<string> States(JsonArray states, List<string> problems)
        {
            foreach (var state in (states ?? []).Select(s => s.Text()?.ToUpperInvariant()).Where(s => s != null))
            {
                var mapped = state switch
                {
                    "SUCCESS" => "success",
                    "FAILED" => "failure",
                    "WARNING" => "partial",
                    "KILLED" or "CANCELLED" => "cancelled",
                    _ => null,
                };

                if (mapped == null)
                    problems.Add($"The state {state} is not an end Milvaion fires on (success, failure, partial, cancelled, timeout).");
                else
                    yield return mapped;
            }
        }

        private static readonly (Regex Pattern, string Replacement)[] FlowReferences =
        [
            (new Regex(@"\btrigger\.outputs\b"), "input.result"),
            (new Regex(@"\btrigger\.executionId\b"), "input.runId"),
            (new Regex(@"\btrigger\.state\b"), "input.status"),
            (new Regex(@"\btrigger\.(flowId|namespace)\b"), "input.source.name"),
        ];

        private static readonly (Regex Pattern, string Replacement)[] ResponseReferences =
        [
            (new Regex(@"\bresponse\.statusCode\b"), "input.response.status"),
            (new Regex(@"\bresponse\.body\b"), "input.response.body"),
            (new Regex(@"\bresponse\.headers\b"), "input.response.headers"),
        ];

        /// <summary>
        /// A template whose Kestra trigger variables are read from the event. Null when it cannot be used.
        /// </summary>
        private static JsonNode TriggerTemplate(JsonNode node, (Regex Pattern, string Replacement)[] references, string path, List<string> problems)
        {
            var converted = Rewrite(node.DeepClone(), references);
            var errors = new List<string>();

            EventTriggerExpressions.ValidateTemplate(converted, path, errors);

            if (errors.Count > 0)
            {
                problems.Add($"The {path} could not be converted ({string.Join(' ', errors)}); write the input template again.");
                return null;
            }

            if (node.ToJsonString().Contains("trigger.outputs", StringComparison.Ordinal))
                problems.Add("Flow outputs are not imported: input.result holds the results of the watched workflow's last steps by step key. Check the input template.");

            return converted;
        }

        private static JsonNode Rewrite(JsonNode node, (Regex Pattern, string Replacement)[] references)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (key, value) in obj.ToList())
                        obj[key] = Rewrite(value?.DeepClone(), references);
                    return obj;

                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                        array[i] = Rewrite(array[i]?.DeepClone(), references);
                    return array;

                case JsonValue value when value.Text() is { } text && text.Contains("{{", StringComparison.Ordinal):
                    return JsonValue.Create(Expressions().Replace(text, m => references.Aggregate(m.Value, (current, r) => r.Pattern.Replace(current, r.Replacement))));

                default:
                    return node;
            }
        }

        [GeneratedRegex(@"\{\{.*?\}\}", RegexOptions.Singleline)]
        private static partial Regex Expressions();

        #endregion

        #region Polling

        private KestraScope TriggerScope => new(new Dictionary<string, (string, string)>(), _variables, _flowId, _namespace, false);

        private string Translated(JsonNode value, List<string> problems) => KestraExpressions.Translate(value, TriggerScope, Context.Secrets, _item.Key, problems).Text();

        private ImportTriggerSpec HttpTrigger(JsonObject trigger, string id, List<string> problems)
        {
            var nameParts = new[] { _id, id };
            var url = Context.Secrets.ScrubUrl(Translated(trigger["uri"] ?? trigger["url"], problems) ?? string.Empty, $"the address of the trigger '{id}'", _item.Key, nameParts);

            if (url.Contains("{{", StringComparison.Ordinal))
                problems.Add("The address had expressions or a secret; a polling trigger sends a fixed address.");

            var headers = new JsonObject();
            var secretHeaders = new JsonObject();

            if (trigger["headers"] is JsonObject sourceHeaders)
            {
                var translated = (JsonObject)KestraExpressions.Translate(sourceHeaders.DeepClone(), TriggerScope, Context.Secrets, _item.Key, problems);

                Context.Secrets.ScrubObject(translated, $"the headers of the trigger '{id}'", _item.Key, nameParts);

                foreach (var (header, value) in translated)
                {
                    var text = value.Text() ?? string.Empty;

                    if (ImportTriggers.SecretName(text) is { } secret)
                    {
                        secretHeaders[header] = secret;
                    }
                    else if (Regex.Match(text, @"\{\{secret:(?<name>[^}]+)\}\}") is { Success: true } partial)
                    {
                        secretHeaders[header] = partial.Groups["name"].Value;
                        problems.Add($"The secret '{partial.Groups["name"].Value}' is sent as the whole '{header}' header: make it hold '{text.Replace(partial.Value, "…", StringComparison.Ordinal)}' with the value in it.");
                    }
                    else
                    {
                        headers[header] = text;
                    }
                }
            }

            if (trigger["options"]?["auth"] is JsonObject || trigger["auth"] is JsonObject || trigger["options"]?["basicAuthUser"] != null)
                problems.Add("The request's authentication is not imported; add an Authorization secret header.");

            var http = new JsonObject
            {
                ["url"] = url,
                ["method"] = (trigger.Text("method") ?? "GET").ToUpperInvariant(),
                ["headers"] = headers,
                ["secretHeaders"] = secretHeaders,
            };

            if (trigger["body"] != null)
                http["body"] = Translated(trigger["body"], problems);

            var config = new JsonObject
            {
                ["source"] = "http",
                ["intervalSeconds"] = ImportTriggers.Interval(ImportTriggers.Seconds(trigger.Text("interval"))),
                ["http"] = http,
                ["condition"] = "{{ input.response.status < 400 }}",
            };

            if (trigger.Text("responseCondition") is { } condition)
            {
                var converted = Rewrite(JsonValue.Create(condition.Trim()), ResponseReferences).Text();
                var errors = new List<string>();

                EventTriggerExpressions.ValidateCondition(converted, "responseCondition", errors);

                if (errors.Count == 0)
                    config["condition"] = converted;
                else
                    problems.Add($"The response condition '{condition}' could not be converted; the trigger fires on any answer below 400. Write the condition again (the answer is input.response with status, headers and body).");
            }

            return new ImportTriggerSpec { Kind = WorkflowTriggerKind.Polling, Config = config };
        }

        private ImportTriggerSpec JdbcTrigger(ImportWorkflowSpec spec, JsonObject trigger, string id, string type, List<string> problems)
        {
            var data = SqlJobData(trigger, trigger.Text("type"), TriggerScope, problems);

            // The trigger fires on rows, so it reads them.
            data["queryType"] = "Reader";

            var job = Context.NewJob($"{_id}/trigger:{id}", $"{_id} / {id} (trigger query)");

            job.Description = $"Query of the trigger '{id}' of the imported Kestra flow '{_id}'. The polling trigger runs it.";
            job.StepOnly = true;
            job.WorkerId = Context.Workers.Sql ?? "sql-worker";
            job.JobName = CommandMapping.SqlJobName;
            job.JobData = data;

            if (Context.Workers.Sql == null)
                problems.Add($"No worker that runs {CommandMapping.SqlJobName} is registered. The job is assigned to '{job.WorkerId}'; start that worker or pick another one.");

            spec.Jobs.Add(job);

            var config = new JsonObject
            {
                ["source"] = "job",
                ["intervalSeconds"] = ImportTriggers.Interval(ImportTriggers.Seconds(trigger.Text("interval"))),
                ["condition"] = "{{ input.result != null && input.result.rowCount > 0 }}",
            };

            return new ImportTriggerSpec { Kind = WorkflowTriggerKind.Polling, Config = config, JobRef = job.Ref };
        }

        #endregion

        #region Mail, queues and files

        /// <summary>
        /// A secret for a credential of the trigger: the value goes into a new secret, a Kestra secret keeps its name,
        /// and a missing one gets a name to create.
        /// </summary>
        private string Credential(JsonNode value, string id, string what, List<string> problems)
        {
            var text = value == null ? null : Translated(value, problems);

            if (string.IsNullOrEmpty(text))
            {
                var reference = Context.Secrets.Named($"{_flowId}-{id}-{what}", $"the {what} of the trigger '{id}'", _item.Key);

                problems.Add($"The export has no {what}; put it in the secret.");

                return ImportTriggers.SecretName(reference);
            }

            return ImportTriggers.Secret(Context.Secrets, text, $"the {what} of the trigger '{id}'", _item.Key, _id, id, what);
        }

        private string Required(JsonNode value, string what, List<string> problems, string placeholder)
        {
            var text = value == null ? null : Translated(value, problems);

            if (string.IsNullOrWhiteSpace(text) || text.Contains("{{", StringComparison.Ordinal))
            {
                problems.Add($"Set the {what}.");
                return placeholder;
            }

            return text;
        }

        private ImportTriggerSpec MailTrigger(JsonObject trigger, string id, List<string> problems)
        {
            var protocol = (trigger.Text("protocol") ?? "IMAPS").ToUpperInvariant();

            if (protocol.StartsWith("POP", StringComparison.Ordinal))
                problems.Add("It read POP3; the mail trigger reads IMAP. Use the IMAP server of the mailbox.");

            var ssl = protocol.EndsWith('S') || trigger.Bool("ssl");
            var config = new JsonObject
            {
                ["host"] = Required(trigger["host"], "IMAP host", problems, ImportTriggers.PlaceholderHost),
                ["port"] = (int)(trigger.Long("port") ?? (ssl ? 993 : 143)),
                ["security"] = ssl ? "ssl" : "starttls",
                ["username"] = Required(trigger["username"], "user name", problems, "change-me"),
                ["passwordSecret"] = Credential(trigger["password"], id, "password", problems),
                ["folder"] = trigger.Text("folder") ?? "INBOX",
                // Kestra fires on mail newer than what it saw, and leaves the mail as it is.
                ["unseenOnly"] = false,
                ["afterProcessing"] = "none",
                ["intervalSeconds"] = ImportTriggers.Interval(ImportTriggers.Seconds(trigger.Text("interval"))),
            };

            return new ImportTriggerSpec { Kind = WorkflowTriggerKind.Email, Config = config };
        }

        private ImportTriggerSpec QueueTrigger(JsonObject trigger, string id, string full, bool realtime, List<string> problems)
        {
            var batch = (int?)trigger.Long("maxRecords");
            var config = new JsonObject
            {
                ["mode"] = realtime ? "perMessage" : "batch",
                ["bodyFormat"] = "json",
            };

            if (full.Contains(".kafka.", StringComparison.Ordinal))
            {
                var properties = trigger["properties"] as JsonObject ?? [];
                var topic = trigger["topic"] is JsonArray topics ? topics.FirstOrDefault()?.Text() : trigger.Text("topic");

                if (trigger["topic"] is JsonArray { Count: > 1 })
                    problems.Add("It read several topics; this trigger reads the first. Add one trigger per topic.");

                if (trigger["topicPattern"] != null)
                    problems.Add("It read topics by pattern; name the topic.");

                config["broker"] = "kafka";
                config["queue"] = topic ?? "change-me";
                config["bootstrapServers"] = properties.Text("bootstrap.servers") ?? $"{ImportTriggers.PlaceholderHost}:9092";
                config["groupId"] = trigger.Text("groupId");

                if (topic == null)
                    problems.Add("Name the topic.");

                if (properties.Text("bootstrap.servers") == null)
                    problems.Add("Set the bootstrap servers.");

                if (properties.Text("sasl.jaas.config") is { } jaas)
                {
                    var user = Regex.Match(jaas, "username=\"(?<v>[^\"]*)\"").Groups["v"].Value;
                    var password = Regex.Match(jaas, "password=\"(?<v>[^\"]*)\"").Groups["v"].Value;

                    config["username"] = user.Length > 0 ? user : "change-me";
                    config["connectionSecret"] = Credential(password.Length > 0 ? JsonValue.Create(password) : null, id, "sasl-password", problems);
                    config["saslMechanism"] = (properties.Text("sasl.mechanism") ?? "PLAIN").ToUpperInvariant() switch
                    {
                        "SCRAM-SHA-256" => "scramSha256",
                        "SCRAM-SHA-512" => "scramSha512",
                        _ => "plain",
                    };
                }
            }
            else if (full.Contains(".amqp.", StringComparison.Ordinal))
            {
                var uri = trigger.Text("url") ?? trigger.Text("uri");

                if (uri == null && trigger.Text("host") is { } host)
                    uri = $"amqp://{trigger.Text("username") ?? "guest"}:{trigger.Text("password") ?? string.Empty}@{host}:{trigger.Text("port") ?? "5672"}/{Uri.EscapeDataString(trigger.Text("virtualHost") ?? "/")}";

                config["broker"] = "rabbitmq";
                config["queue"] = Required(trigger["queue"], "queue", problems, "change-me");
                config["connectionSecret"] = Credential(uri == null ? null : JsonValue.Create(uri), id, "amqp-uri", problems);
            }
            else if (full.Contains(".aws.sqs.", StringComparison.Ordinal))
            {
                config["broker"] = "sqs";
                config["queue"] = Required(trigger["queueUrl"], "queue URL", problems, $"https://sqs.{ImportTriggers.PlaceholderHost}/change-me");
                config["region"] = trigger.Text("region");
                config["serviceUrl"] = trigger.Text("endpointOverride");
                config["username"] = Required(trigger["accessKeyId"], "access key id", problems, "change-me");
                config["connectionSecret"] = Credential(trigger["secretKeyId"] ?? trigger["secretAccessKey"], id, "secret-access-key", problems);
                batch = batch is > 10 ? 10 : batch;
            }
            else
            {
                config["broker"] = "serviceBus";
                config["connectionSecret"] = Credential(trigger["connectionString"], id, "connection-string", problems);
                config["queue"] = Required(trigger["queueName"] ?? trigger["topicName"], "queue or topic", problems, "change-me");
                config["subscription"] = trigger.Text("subscriptionName");
            }

            if (batch is > 0)
                config["batchSize"] = Math.Clamp(batch.Value, 1, 100);

            if (trigger["maxDuration"] != null)
                problems.Add("Kestra waited up to maxDuration to fill a batch; the trigger takes what is there when it looks.");

            Clean(config);

            return new ImportTriggerSpec { Kind = WorkflowTriggerKind.Queue, Config = config };
        }

        private ImportTriggerSpec FileTrigger(JsonObject trigger, string id, string full, List<string> problems)
        {
            var sftp = full.Contains(".fs.sftp.", StringComparison.Ordinal);
            var recursive = trigger.Bool("recursive") || (!sftp && trigger["delimiter"] == null);
            var regex = trigger.Text("regExp") ?? trigger.Text("regexp");
            var pattern = ImportTriggers.GlobOf(regex);

            if (pattern == null)
            {
                problems.Add($"The pattern '{regex}' is a regular expression that could not be turned into a file name pattern; every file matches until it is set.");
                pattern = "*";
            }

            if (recursive && !pattern.Contains('/'))
                pattern = $"**/{pattern}";

            var config = new JsonObject
            {
                ["protocol"] = sftp ? "sftp" : "s3",
                ["pattern"] = pattern,
                ["recursive"] = recursive,
                ["intervalSeconds"] = ImportTriggers.Interval(ImportTriggers.Seconds(trigger.Text("interval"))),
            };

            if (sftp)
            {
                config["host"] = Required(trigger["host"], "SFTP host", problems, ImportTriggers.PlaceholderHost);
                config["port"] = (int)(trigger.Long("port") ?? 22);
                config["username"] = Required(trigger["username"], "user name", problems, "change-me");
                config["path"] = Required(trigger["from"], "directory", problems, "/");

                if (trigger["keyfile"] != null || trigger["keyfileContent"] != null)
                    config["privateKeySecret"] = Credential(trigger["keyfile"] ?? trigger["keyfileContent"], id, "private-key", problems);
                else
                    config["passwordSecret"] = Credential(trigger["password"], id, "password", problems);
            }
            else
            {
                var minio = full.Contains(".minio.", StringComparison.Ordinal);

                config["bucket"] = Required(trigger["bucket"], "bucket", problems, "change-me");
                config["prefix"] = trigger.Text("prefix") ?? string.Empty;
                config["region"] = trigger.Text("region");
                config["serviceUrl"] = minio ? trigger.Text("endpoint") : trigger.Text("endpointOverride");
                config["forcePathStyle"] = minio || trigger["endpointOverride"] != null;
                config["accessKeyId"] = Required(trigger["accessKeyId"], "access key id", problems, "change-me");
                config["secretKeySecret"] = Credential(trigger["secretKeyId"] ?? trigger["secretAccessKey"], id, "secret-access-key", problems);

                if (config.Text("region") == null && config.Text("serviceUrl") == null)
                {
                    problems.Add("Set the region of the bucket.");
                    config["region"] = "us-east-1";
                }
            }

            switch ((trigger.Text("action") ?? "NONE").ToUpperInvariant())
            {
                case "MOVE":
                    config["afterProcessing"] = "move";
                    config["moveTo"] = trigger.Text("moveDirectory") ?? trigger["moveTo"]?.Text("key") ?? "processed/";

                    if (trigger["moveTo"]?.Text("bucket") is { } bucket && bucket != config.Text("bucket"))
                        problems.Add($"Files were moved to the bucket '{bucket}'; the trigger moves them within the same bucket.");
                    break;

                case "DELETE":
                    config["afterProcessing"] = "delete";
                    break;

                default:
                    config["afterProcessing"] = "none";
                    break;
            }

            Clean(config);

            return new ImportTriggerSpec { Kind = WorkflowTriggerKind.File, Config = config };
        }

        private static void Clean(JsonObject config)
        {
            foreach (var key in config.Where(p => p.Value == null).Select(p => p.Key).ToList())
                config.Remove(key);
        }

        #endregion
    }
}
