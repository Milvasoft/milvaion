using System.Text.Json.Nodes;

namespace Milvaion.Application.Importing.Sources;

public static partial class N8nImporter
{
    private sealed partial class WorkflowReader
    {
        /// <summary>
        /// Maps an n8n IMAP or queue trigger to an event trigger. Hosts and users are in n8n credentials, which the
        /// export does not include, so the trigger is created off with stand-ins to replace.
        /// </summary>
        private void EventTrigger(ImportWorkflowSpec spec, N8nNode trigger)
        {
            var p = trigger.Parameters ?? [];
            var problems = new List<string>();
            var credential = trigger.Credentials?.Select(c => c.Value).OfType<JsonObject>().FirstOrDefault()?.Text("name") ?? trigger.Credentials?.Select(c => c.Key).FirstOrDefault() ?? trigger.ShortType;
            var name = CommandMapping.CommandName(trigger.Name);

            if (name.Length > 100)
                name = name[..100];

            string Secret(string suffix, string holds)
            {
                var secret = ImportTriggers.SecretName(context.Secrets.Named($"{credential}-{suffix}", $"the n8n credential '{credential}' of '{trigger.Name}'", _item.Key));

                problems.Add($"Create the secret '{secret}' with {holds} of the n8n credential '{credential}'.");

                return secret;
            }

            string Text(string key) => Locator(p[key]).Text() is { } text && !text.StartsWith('=') ? text : null;

            ImportTriggerSpec result;
            string what;

            switch (trigger.ShortType)
            {
                case "emailReadImap":
                {
                    var action = p.Text("postProcessAction") ?? "read";
                    var criteria = p["options"]?["customEmailConfig"]?.Text() ?? "[\"UNSEEN\"]";
                    var config = new JsonObject
                    {
                        ["host"] = ImportTriggers.PlaceholderHost,
                        ["port"] = 993,
                        ["security"] = "ssl",
                        ["username"] = "change-me",
                        ["passwordSecret"] = Secret("password", "the password"),
                        ["folder"] = Text("mailbox") ?? "INBOX",
                        ["unseenOnly"] = criteria.Contains("UNSEEN", StringComparison.OrdinalIgnoreCase),
                        ["afterProcessing"] = action == "nothing" ? "none" : "markRead",
                    };

                    // Reading only unseen mail and leaving it unseen would fire on it again every time.
                    if (config["unseenOnly"]!.GetValue<bool>() && action == "nothing")
                        config["afterProcessing"] = "markRead";

                    problems.Add($"Set the IMAP host, port and user name of the n8n credential '{credential}'.");

                    if (criteria != "[\"UNSEEN\"]")
                        problems.Add($"Its search criteria {criteria} are not imported; filter with the sender and subject settings or the trigger's condition.");

                    (result, what) = (new ImportTriggerSpec { Kind = WorkflowTriggerKind.Email, Config = config }, "mail trigger");
                    break;
                }

                case "rabbitmqTrigger" or "amqpTrigger":
                {
                    var queue = Text(trigger.ShortType == "amqpTrigger" ? "sink" : "queue");
                    var config = new JsonObject
                    {
                        ["broker"] = "rabbitmq",
                        ["queue"] = queue ?? "change-me",
                        ["connectionSecret"] = Secret("uri", "the amqp:// address (user and password in it)"),
                        ["mode"] = "perMessage",
                        ["bodyFormat"] = p["options"]?["contentIsBinary"]?.GetValueKind() == System.Text.Json.JsonValueKind.True ? "text" : "json",
                    };

                    if (queue == null)
                        problems.Add("Name the queue.");

                    if (trigger.ShortType == "amqpTrigger")
                        problems.Add("n8n read it over AMQP 1.0; the queue trigger reads RabbitMQ (AMQP 0-9-1). For Azure Service Bus, change the broker.");

                    (result, what) = (new ImportTriggerSpec { Kind = WorkflowTriggerKind.Queue, Config = config }, "queue trigger");
                    break;
                }

                case "kafkaTrigger":
                {
                    var topic = Text("topic");
                    var config = new JsonObject
                    {
                        ["broker"] = "kafka",
                        ["queue"] = topic ?? "change-me",
                        ["bootstrapServers"] = $"{ImportTriggers.PlaceholderHost}:9092",
                        ["groupId"] = Text("groupId") ?? name,
                        ["mode"] = "perMessage",
                        ["bodyFormat"] = p["options"]?["jsonParseMessage"]?.GetValueKind() == System.Text.Json.JsonValueKind.False ? "text" : "json",
                    };

                    if (topic == null)
                        problems.Add("Name the topic.");

                    problems.Add($"Set the brokers of the n8n credential '{credential}'; if it signed in, set the user name and a secret with the password.");

                    (result, what) = (new ImportTriggerSpec { Kind = WorkflowTriggerKind.Queue, Config = config }, "queue trigger");
                    break;
                }

                default: // awsSqsTrigger
                {
                    var queue = Text("queue") ?? Text("queueUrl");
                    var config = new JsonObject
                    {
                        ["broker"] = "sqs",
                        ["queue"] = queue != null && queue.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? queue : $"https://sqs.{ImportTriggers.PlaceholderHost}/change-me",
                        ["region"] = "us-east-1",
                        ["username"] = "change-me",
                        ["connectionSecret"] = Secret("secret-access-key", "the secret access key"),
                        ["mode"] = "perMessage",
                        ["bodyFormat"] = "json",
                    };

                    if (config.Text("queue") != queue)
                        problems.Add("Set the queue URL.");

                    problems.Add($"Set the region and access key id of the n8n credential '{credential}'.");

                    (result, what) = (new ImportTriggerSpec { Kind = WorkflowTriggerKind.Queue, Config = config }, "queue trigger");
                    break;
                }
            }

            result.Name = name;
            result.NeedsAttention = true;
            problems.AddRange(ImportTriggers.Check(result).Select(e => $"Its settings are not complete: {e}"));
            spec.Triggers.Add(result);

            _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
                $"The trigger '{trigger.Name}' becomes the {what} '{name}', created off until it is finished: {string.Join(" ", problems.Distinct())}"));
        }
    }
}
