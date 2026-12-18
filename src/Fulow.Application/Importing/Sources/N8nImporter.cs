using System.Globalization;
using System.Text.Json.Nodes;

namespace Fulow.Application.Importing.Sources;

/// <summary>
/// Reads n8n workflow exports (the JSON of "Download" in the editor, <c>n8n export:workflow</c>, or a list of them) and
/// maps them to Fulow workflows.
/// </summary>
public static partial class N8nImporter
{
    private const string Base = "n8n-nodes-base.";
    private const string LangChain = "@n8n/n8n-nodes-langchain.";

    private static readonly HashSet<string> _passThrough = ["if", "switch", "merge", "noOp", "filter", "wait", "respondToWebhook", "splitInBatches"];

    /// <summary>
    /// Reads the files into the context.
    /// </summary>
    public static void Read(IReadOnlyList<ImportFile> files, ImportContext context)
    {
        var workflows = new List<JsonObject>();

        foreach (var file in files.Where(f => !string.IsNullOrWhiteSpace(f.Content)))
        {
            var root = ImportParsing.Json(file.Content, file.Name);

            switch (root)
            {
                case JsonArray list:
                    workflows.AddRange(list.OfType<JsonObject>().Where(w => w["nodes"] is JsonArray));
                    break;
                case JsonObject { } obj when obj["nodes"] is JsonArray:
                    workflows.Add(obj);
                    break;
                case JsonObject { } obj when obj["data"] is JsonArray data:
                    workflows.AddRange(data.OfType<JsonObject>().Where(w => w["nodes"] is JsonArray));
                    break;
                default:
                    throw ImportMessages.Error(ImportMessages.NotN8n, ImportMessages.FileName(file.Name));
            }
        }

        if (workflows.Count == 0)
            throw ImportMessages.Error(ImportMessages.NoN8nWorkflow);

        var ids = workflows.Select(WorkflowId).ToHashSet(StringComparer.Ordinal);

        foreach (var workflow in workflows)
            new WorkflowReader(workflow, context, ids).Read();

        context.Notes.Add(new ImportNote(ImportNoteLevel.Info,
            "n8n runs a node once for every item it receives; a Fulow step runs once per run. Where a node worked on a list of items, use a ForEach step or read the list in one request."));
    }

    private static string WorkflowId(JsonObject workflow) => workflow.Text("id") is { Length: > 0 } id ? id : CommandMapping.CommandName(workflow.Text("name") ?? "workflow");

    /// <summary>
    /// The value of an n8n resource locator (<c>{ __rl: true, value }</c>) or of a plain parameter.
    /// </summary>
    internal static JsonNode Locator(JsonNode node) => node is JsonObject obj && obj.ContainsKey("__rl") ? obj["value"] : node;

    private sealed class N8nNode
    {
        public string Name { get; init; }
        public string Type { get; init; }
        public string ShortType { get; init; }
        public double TypeVersion { get; init; }
        public JsonObject Parameters { get; init; }
        public JsonObject Credentials { get; init; }
        public JsonObject Raw { get; init; }
        public double? X { get; init; }
        public double? Y { get; init; }
        public bool Disabled { get; init; }
        public string Key { get; set; }
        public bool IsTrigger { get; set; }
        public bool InLoop { get; set; }
        public string LoopOwner { get; set; }
    }

    private sealed record Link(string From, int Output, string To, int Input);

    private sealed partial class WorkflowReader(JsonObject workflow, ImportContext context, HashSet<string> importIds)
    {
        private readonly Dictionary<string, N8nNode> _nodes = new(StringComparer.Ordinal);
        private readonly List<Link> _main = [];
        private readonly List<Link> _ai = [];
        private readonly Dictionary<(string From, int Output, string To), string> _aiType = [];
        private string _id;
        private string _name;
        private ImportPlanItem _item;

        public void Read()
        {
            _id = WorkflowId(workflow);
            _name = workflow.Text("name") ?? _id;
            _item = context.Add(ImportItemKind.Workflow, _id, _name);

            ReadGraph();

            var spec = new ImportWorkflowSpec
            {
                OriginalId = _id,
                Name = _item.Name,
                Description = $"Imported from n8n workflow {_id}.",
                Tags = [$"imported:{context.SourceName}", .. Tags()],
                TimeZoneId = CronConversion.NormalizeTimeZone(workflow["settings"].Text("timezone")) ?? context.DefaultTimeZone,
            };

            ReadTriggers(spec);
            MarkLoops();

            BuildSteps(spec, _nodes.Values.Where(n => !n.IsTrigger && !n.InLoop && !IsSubNode(n) && n.ShortType != "stickyNote").ToList(), loopOwner: null);

            spec.Notes = StickyNotes();

            if (spec.Steps.Count == 0)
            {
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported, "The workflow has no nodes other than triggers and notes."));
                return;
            }

            var errors = ImportWorkflows.Check(spec);

            if (errors.Count > 0)
            {
                _item.Notes.AddRange(errors.Select(e => new ImportNote(ImportNoteLevel.Unsupported, e)));
                return;
            }

            spec.IsActive = workflow.Bool("active");

            if (!spec.IsActive)
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The workflow was not active in n8n, so it is created disabled."));

            _item.Workflow = spec;
            _item.Summary = $"{spec.Steps.Count} steps" + (spec.Cron != null ? $", cron {spec.Cron}" : string.Empty) + ImportTriggers.Summary(spec.Triggers);
        }

        private IEnumerable<string> Tags() => (workflow["tags"] as JsonArray ?? []).Select(t => t is JsonObject o ? o.Text("name") : t.Text()).Where(t => !string.IsNullOrWhiteSpace(t));

        private void ReadGraph()
        {
            var nodes = workflow["nodes"] as JsonArray ?? [];

            if (nodes.Count > ImportLimits.MaxSteps)
                throw ImportMessages.Error(ImportMessages.TooManyNodes, _name, ImportLimits.MaxSteps);

            var taken = new HashSet<string>(StringComparer.Ordinal);

            foreach (var raw in nodes.OfType<JsonObject>())
            {
                var type = raw.Text("type") ?? string.Empty;
                var name = raw.Text("name") ?? type;
                var position = raw["position"] as JsonArray;

                var node = new N8nNode
                {
                    Name = name,
                    Type = type,
                    ShortType = type.StartsWith(Base, StringComparison.Ordinal) ? type[Base.Length..] : type.StartsWith(LangChain, StringComparison.Ordinal) ? "lc." + type[LangChain.Length..] : type,
                    TypeVersion = double.TryParse(raw.Text("typeVersion"), NumberStyles.Float, CultureInfo.InvariantCulture, out var version) ? version : 1,
                    Parameters = raw["parameters"] as JsonObject ?? [],
                    Credentials = raw["credentials"] as JsonObject,
                    Raw = raw,
                    X = position?.Count == 2 ? Number(position[0]) : null,
                    Y = position?.Count == 2 ? Number(position[1]) : null,
                    Disabled = raw.Bool("disabled"),
                };

                node.IsTrigger = IsTriggerType(node);

                if (!_nodes.TryAdd(name, node))
                    continue;

                if (!node.IsTrigger && node.ShortType != "stickyNote")
                    node.Key = ImportNames.StepKey(name, taken);
            }

            foreach (var (from, outputs) in workflow["connections"] as JsonObject ?? [])
            {
                if (outputs is not JsonObject byType)
                    continue;

                foreach (var (connectionType, lists) in byType)
                {
                    if (lists is not JsonArray outputLists)
                        continue;

                    for (var output = 0; output < outputLists.Count; output++)
                    {
                        foreach (var target in outputLists[output] as JsonArray ?? [])
                        {
                            var to = target.Text("node");

                            if (to == null || !_nodes.ContainsKey(from) || !_nodes.ContainsKey(to))
                                continue;

                            var link = new Link(from, output, to, (int)(target.Long("index") ?? 0));

                            if (connectionType == "main")
                            {
                                _main.Add(link);
                            }
                            else
                            {
                                _ai.Add(link);
                                _aiType[(from, output, to)] = connectionType;
                            }
                        }
                    }
                }
            }
        }

        private static double? Number(JsonNode node) => double.TryParse(node.Text(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

        private static bool IsTriggerType(N8nNode node)
            => node.ShortType is "webhook" or "manualTrigger" or "scheduleTrigger" or "cron" or "interval" or "executeWorkflowTrigger" or "errorTrigger" or "start" or "emailReadImap"
               || node.ShortType.EndsWith("Trigger", StringComparison.Ordinal);

        private bool IsSubNode(N8nNode node) => _ai.Any(l => l.From == node.Name) && !_main.Any(l => l.From == node.Name || l.To == node.Name);

        #region Triggers

        private void ReadTriggers(ImportWorkflowSpec spec)
        {
            var triggers = _nodes.Values.Where(n => n.IsTrigger && !n.Disabled).ToList();
            var schedules = 0;
            var triggerTargets = new HashSet<string>(StringComparer.Ordinal);

            foreach (var trigger in triggers)
            {
                foreach (var link in _main.Where(l => l.From == trigger.Name))
                    triggerTargets.Add(link.To);

                switch (trigger.ShortType)
                {
                    case "scheduleTrigger" or "cron" or "interval":
                        if (schedules++ > 0)
                        {
                            _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The schedule of '{trigger.Name}' is not imported: a Fulow workflow has one schedule. Create another workflow or job for it."));
                            break;
                        }

                        var cron = ScheduleCron(trigger);

                        _item.Notes.AddRange(cron.Notes);

                        if (cron.Ok)
                        {
                            spec.Cron = cron.Cron;
                            spec.TimeZoneId = cron.TimeZoneId ?? spec.TimeZoneId;
                        }

                        break;

                    case "webhook":
                        var path = trigger.Parameters.Text("path");
                        var triggerName = CommandMapping.CommandName(string.IsNullOrWhiteSpace(path) || Guid.TryParse(path, out _) ? trigger.Name : path);

                        spec.Triggers.Add(new ImportTriggerSpec { Name = triggerName.Length > 100 ? triggerName[..100] : triggerName });

                        _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
                            $"The webhook '{trigger.Name}' becomes the webhook trigger '{triggerName}' with a new address, shown once after the import. Point the callers at it; they send POST with a JSON body."));

                        var method = trigger.Parameters.Text("httpMethod") ?? "GET";

                        if (!method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                            _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The n8n webhook took {method} requests; Fulow webhook triggers take POST."));

                        if (trigger.Parameters.Text("authentication") is { } auth && auth != "none")
                            _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The n8n webhook checked {auth}. A Fulow trigger is called with its secret token and can also check an HMAC signature."));

                        if (trigger.Parameters.Text("responseMode") is "lastNode" or "responseNode")
                            _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "The n8n webhook answered with workflow data. Set a response timeout on the trigger to answer with the run's result."));

                        break;

                    case "manualTrigger" or "start":
                        break;

                    case "executeWorkflowTrigger":
                        spec.InputSchema = InputSchema(trigger);
                        break;

                    case "errorTrigger":
                        _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "This is an n8n error workflow. Fulow has no error trigger; use alert rules, or an 'error' edge in the workflows that failed."));
                        break;

                    case "emailReadImap" or "rabbitmqTrigger" or "amqpTrigger" or "kafkaTrigger" or "awsSqsTrigger":
                        EventTrigger(spec, trigger);
                        break;

                    default:
                        // Services such as WhatsApp, Telegram or Stripe deliver their events to a webhook; n8n's node only
                        // registered it. A webhook trigger keeps the workflow startable and the nodes after it readable.
                        var serviceTrigger = CommandMapping.CommandName(trigger.Name);

                        spec.Triggers.Add(new ImportTriggerSpec { Name = serviceTrigger.Length > 100 ? serviceTrigger[..100] : serviceTrigger });

                        _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
                            $"The trigger '{trigger.Name}' ({trigger.Type}) becomes the webhook trigger '{serviceTrigger}'. Set its address, shown once after the import, as the webhook URL in the service's settings. "
                            + "The run input is the body the service sends, which can differ from what the n8n node gave; check the paths the next steps read."));

                        if (trigger.ShortType == "whatsAppTrigger")
                            _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
                                "Meta checks a WhatsApp webhook with a GET request that echoes 'hub.challenge' before it sends events; Fulow webhook triggers take POST, so put a small relay in front of the trigger for that check."));

                        break;
                }
            }

            if (triggers.Count(t => t.ShortType is "webhook" or "scheduleTrigger" or "cron" or "manualTrigger") > 1 && triggers.Select(t => string.Join(',', _main.Where(l => l.From == t.Name).Select(l => l.To).Order())).Distinct().Count() > 1)
            {
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
                    "The triggers lead to different nodes. In n8n each trigger starts its own branch; in Fulow every run starts all first steps. Split the workflow, or start the branches with a Condition on the input."));
            }
        }

        private static JsonObject InputSchema(N8nNode trigger)
        {
            var values = trigger.Parameters["workflowInputs"]?["values"] as JsonArray;

            if (values is not { Count: > 0 })
                return null;

            var properties = new JsonObject();

            foreach (var value in values.OfType<JsonObject>())
            {
                var name = value.Text("name");

                if (string.IsNullOrWhiteSpace(name))
                    continue;

                properties[name] = new JsonObject
                {
                    ["type"] = value.Text("type") switch
                    {
                        "number" => "number",
                        "boolean" => "boolean",
                        "array" => "array",
                        "object" => "object",
                        _ => "string"
                    }
                };
            }

            return properties.Count == 0 ? null : new JsonObject { ["type"] = "object", ["properties"] = properties };
        }

        private CronResult ScheduleCron(N8nNode trigger)
        {
            var p = trigger.Parameters;

            if (trigger.ShortType == "cron")
            {
                var item = (p["triggerTimes"]?["item"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault() ?? [];
                var hour = item.Long("hour") ?? 14;
                var minute = item.Long("minute") ?? 0;

                return item.Text("mode") switch
                {
                    "everyMinute" => CronConversion.FromUnix("* * * * *", vixieDays: false),
                    "everyHour" => CronConversion.FromUnix($"{minute} * * * *", vixieDays: false),
                    "everyDay" => CronConversion.FromUnix($"{minute} {hour} * * *", vixieDays: false),
                    "everyWeek" => CronConversion.FromUnix($"{minute} {hour} * * {item.Long("weekday") ?? 1}", vixieDays: false),
                    "everyMonth" => CronConversion.FromUnix($"{minute} {hour} {item.Long("dayOfMonth") ?? 1} * *", vixieDays: false),
                    "everyX" => item.Text("unit") == "hours"
                        ? CronConversion.FromInterval(TimeSpan.FromHours(item.Long("value") ?? 2), TimeSpan.Zero)
                        : CronConversion.FromInterval(TimeSpan.FromMinutes(item.Long("value") ?? 2), TimeSpan.Zero),
                    "custom" => CronConversion.FromUnix(item.Text("cronExpression"), allowSeconds: true),
                    _ => CronConversion.FromUnix("0 14 * * *", vixieDays: false)
                };
            }

            if (trigger.ShortType == "interval")
            {
                var interval = p.Long("interval") ?? 1;

                return CronConversion.FromInterval(p.Text("unit") switch
                {
                    "hours" => TimeSpan.FromHours(interval),
                    "minutes" => TimeSpan.FromMinutes(interval),
                    _ => TimeSpan.FromSeconds(interval)
                }, TimeSpan.Zero);
            }

            var rules = (p["rule"]?["interval"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            var rule = rules.FirstOrDefault() ?? [];

            if (rules.Count > 1)
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"'{trigger.Name}' has {rules.Count} schedule rules; only the first is imported."));

            var at = $"{rule.Long("triggerAtMinute") ?? 0} {rule.Long("triggerAtHour") ?? 0}";

            switch (rule.Text("field") ?? "days")
            {
                case "cronExpression":
                    return CronConversion.FromUnix(rule.Text("expression"), allowSeconds: true);
                case "seconds":
                    return CronConversion.FromInterval(TimeSpan.FromSeconds(rule.Long("secondsInterval") ?? 30), TimeSpan.Zero);
                case "minutes":
                    return CronConversion.FromInterval(TimeSpan.FromMinutes(rule.Long("minutesInterval") ?? 5), TimeSpan.Zero);
                case "hours":
                    var hours = rule.Long("hoursInterval") ?? 1;
                    return CronConversion.FromUnix($"{rule.Long("triggerAtMinute") ?? 0} {(hours == 1 ? "*" : $"*/{hours}")} * * *", vixieDays: false);
                case "weeks":
                    var days = (rule["triggerAtDay"] as JsonArray)?.Select(d => d.Text()).Where(d => d != null).ToList() is { Count: > 0 } list ? string.Join(',', list) : "0";
                    var weekly = CronConversion.FromUnix($"{at} * * {days}", vixieDays: false);

                    if ((rule.Long("weeksInterval") ?? 1) > 1)
                        weekly.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"n8n ran it every {rule.Long("weeksInterval")} weeks; cron cannot skip weeks, so it runs every week."));

                    return weekly;
                case "months":
                    var months = rule.Long("monthsInterval") ?? 1;
                    return CronConversion.FromUnix($"{at} {rule.Long("triggerAtDayOfMonth") ?? 1} {(months == 1 ? "*" : $"*/{months}")} *", vixieDays: false);
                default:
                    var every = rule.Long("daysInterval") ?? 1;
                    var daily = CronConversion.FromUnix($"{at} {(every == 1 ? "*" : $"*/{every}")} * *", vixieDays: false);

                    if (every > 1)
                        daily.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"Every {every} days counts from the first of the month in cron, so the gap at the end of a month can be shorter."));

                    return daily;
            }
        }

        #endregion

        #region Loops

        /// <summary>
        /// Marks the bodies of "Loop Over Items" (Split in Batches v3) nodes: the nodes its loop output reaches before
        /// they come back to it.
        /// </summary>
        private void MarkLoops()
        {
            foreach (var loop in _nodes.Values.Where(n => n.ShortType == "splitInBatches" && n.TypeVersion >= 3 && !n.InLoop).ToList())
            {
                var queue = new Queue<string>(_main.Where(l => l.From == loop.Name && l.Output == 1).Select(l => l.To));
                var seen = new HashSet<string>(StringComparer.Ordinal);

                while (queue.Count > 0)
                {
                    var name = queue.Dequeue();

                    if (name == loop.Name || !seen.Add(name))
                        continue;

                    var node = _nodes[name];

                    node.InLoop = true;
                    node.LoopOwner = loop.Name;

                    foreach (var next in _main.Where(l => l.From == name))
                        queue.Enqueue(next.To);
                }
            }
        }

        #endregion

        #region Steps

        private void BuildSteps(ImportWorkflowSpec spec, List<N8nNode> nodes, string loopOwner)
        {
            var names = nodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);

            foreach (var node in nodes)
            {
                var step = Step(node, spec, loopOwner);

                spec.Steps.Add(step);
            }

            foreach (var link in _main.Where(l => names.Contains(l.From) && names.Contains(l.To)))
            {
                var from = _nodes[link.From];

                // The loop output of a ForEach is its body, which runs in the child workflow.
                if (from.ShortType == "splitInBatches" && from.TypeVersion >= 3 && link.Output == 1)
                    continue;

                var step = spec.Steps.First(s => s.Key == from.Key);
                var ports = Ports(from, step, link.Output);

                foreach (var port in ports)
                {
                    var edge = new ImportEdgeSpec(from.Key, _nodes[link.To].Key, port);

                    if (!spec.Edges.Contains(edge))
                        spec.Edges.Add(edge);
                }
            }

            foreach (var step in spec.Steps)
                step.Config?.Remove("n8nPorts");
        }

        private List<string> Ports(N8nNode node, ImportStepSpec step, int output)
        {
            if (step.NodeType == WorkflowNodeType.Delay && step.Status != ImportItemStatus.Converted)
                return [null];

            var errorOutput = node.Raw.Text("onError") == "continueErrorOutput";

            return step.NodeType switch
            {
                WorkflowNodeType.Condition when node.ShortType == "filter" => output == 0 ? ["true"] : ["false"],
                WorkflowNodeType.Condition => [output == 0 ? "true" : "false"],
                WorkflowNodeType.Switch => step.Config["n8nPorts"] is JsonArray ports && output < ports.Count ? [.. (ports[output] as JsonArray ?? []).Select(p => p.Text())] : ["default"],
                WorkflowNodeType.ForEach => [output == 0 ? "done" : "error"],
                WorkflowNodeType.Task or WorkflowNodeType.SubWorkflow or WorkflowNodeType.Agent when errorOutput && output == 1 => ["error"],
                _ => [null]
            };
        }

        private ImportStepSpec Step(N8nNode node, ImportWorkflowSpec spec, string loopOwner)
        {
            var scope = Scope(node, loopOwner);
            var problems = new List<string>();

            if (node.Disabled)
            {
                return new ImportStepSpec
                {
                    Key = node.Key,
                    Name = node.Name,
                    NodeType = WorkflowNodeType.Delay,
                    Config = new JsonObject { ["seconds"] = 0 },
                    SourceType = node.Type,
                    X = node.X,
                    Y = node.Y,
                    Status = ImportItemStatus.Converted,
                    Notes = [new ImportNote(ImportNoteLevel.Info, "The node was disabled in n8n; it passes through and does nothing.")],
                };
            }

            ImportStepSpec step;

            try
            {
                step = node.ShortType switch
                {
                    "httpRequest" => HttpStep(node, spec, scope, problems),
                    "if" or "filter" => ConditionStep(node, scope, problems),
                    "switch" => SwitchStep(node, scope, problems),
                    "merge" => Flow(node, WorkflowNodeType.Merge, new JsonObject { ["mode"] = "all" },
                        new ImportNote(ImportNoteLevel.Info, "Waits for every branch. n8n's Merge also combined the items of its inputs; read each branch's result from its own step.")),
                    "wait" => WaitStep(node, scope, problems),
                    "executeWorkflow" => SubWorkflowStep(node, scope, problems),
                    "splitInBatches" => LoopStep(node, spec, scope, problems),
                    "noOp" => Flow(node, WorkflowNodeType.Delay, new JsonObject { ["seconds"] = 0 }),
                    "respondToWebhook" => Flow(node, WorkflowNodeType.Delay, new JsonObject { ["seconds"] = 0 },
                        new ImportNote(ImportNoteLevel.Attention, "Responding to the webhook is done by the trigger in Fulow: give the trigger a response timeout and the run's result is the answer.")),
                    "executeCommand" => CommandStep(node, spec, scope, problems),
                    "gmail" or "emailSend" or "microsoftOutlook" when IsSendMail(node) => EmailStep(node, spec, scope, problems),
                    "lc.agent" => AgentStep(node, scope, problems),
                    "code" or "function" or "functionItem" => CodeStep(node, spec, scope, problems),
                    "aiTransform" => Placeholder(node, "AI Transform asked a model for code while it was built. Write the change in a Transform step."),
                    "set" => SetStep(node, scope, problems),
                    "stopAndError" => Flow(node, WorkflowNodeType.Transform, new JsonObject { ["expression"] = $"$error({System.Text.Json.JsonSerializer.Serialize(node.Parameters.Text("errorMessage") ?? "Stopped")})" }),
                    _ => ConnectorStep(node, spec, scope, problems)
                };
            }
            catch (FormatException ex)
            {
                step = Placeholder(node, $"The node's parameters could not be read: {ex.Message}");
            }

            foreach (var problem in problems.Distinct())
            {
                step.Notes.Add(new ImportNote(ImportNoteLevel.Attention, problem));
                step.Status = ImportItemStatus.NeedsAttention;
            }

            return step;
        }

        private ImportStepSpec SetStep(N8nNode node, N8nScope scope, List<string> problems)
        {
            try
            {
                return Flow(node, WorkflowNodeType.Transform, new JsonObject { ["expression"] = N8nDataNodes.SetExpression(node.Parameters, node.TypeVersion, scope, problems) });
            }
            catch (FormatException ex)
            {
                return Placeholder(node, $"Edit Fields could not be converted: {ex.Message}");
            }
        }

        private ImportStepSpec CodeStep(N8nNode node, ImportWorkflowSpec spec, N8nScope scope, List<string> problems)
        {
            JsonObject data;

            try
            {
                data = N8nDataNodes.Script(node.Parameters, scope, problems);
            }
            catch (FormatException ex)
            {
                return Placeholder(node, $"The Code node could not be converted: {ex.Message}");
            }

            var step = TaskStep(node, spec, data, context.Workers.Script, CommandMapping.ScriptJobName, "Script");

            step.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The code runs as a script of the Script worker, in a container of its own. Its result is in result.outputs.data."));

            return step;
        }

        private ImportStepSpec Flow(N8nNode node, WorkflowNodeType type, JsonObject config, params ImportNote[] notes) => new()
        {
            Key = node.Key,
            Name = node.Name,
            NodeType = type,
            Config = config,
            SourceType = node.Type,
            X = node.X,
            Y = node.Y,
            Status = notes.Any(n => n.Level != ImportNoteLevel.Info) ? ImportItemStatus.NeedsAttention : ImportItemStatus.Converted,
            Notes = [.. notes],
        };

        private static ImportStepSpec Placeholder(N8nNode node, string reason) => ImportWorkflows.Placeholder(node.Key, node.Name, node.Type, reason, node.X, node.Y);

        /// <summary>
        /// What expressions of a node can read: its data input and the nodes before it.
        /// </summary>
        private N8nScope Scope(N8nNode node, string loopOwner)
        {
            var nodes = new Dictionary<string, (string Root, bool IsWebhook)>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>(_main.Where(l => l.To == node.Name).Select(l => l.From));

            while (queue.Count > 0)
            {
                var name = queue.Dequeue();

                if (!seen.Add(name) || name == loopOwner)
                    continue;

                var root = Root(_nodes[name], loopOwner);

                if (root.Root != null)
                    nodes[name] = root;

                foreach (var link in _main.Where(l => l.To == name))
                    queue.Enqueue(link.From);
            }

            var input = _main.Where(l => l.To == node.Name).Select(l => l.From).FirstOrDefault();
            (string Root, bool IsWebhook) json = (null, false);

            if (input != null)
            {
                json = input == loopOwner ? ("input", false) : Root(_nodes[input], loopOwner);
            }

            return new N8nScope(json.Root, json.IsWebhook, nodes);
        }

        /// <summary>
        /// What the output of a node is in Fulow: a step result, the run input, or (for nodes that only route) the
        /// output of the node before them.
        /// </summary>
        /// <summary>A trigger of a service with no Fulow equivalent, imported as a webhook trigger.</summary>
        private static bool IsServiceTrigger(N8nNode node)
            => node.IsTrigger && node.ShortType is not ("webhook" or "manualTrigger" or "start" or "scheduleTrigger" or "cron" or "interval" or "executeWorkflowTrigger"
                                                       or "errorTrigger" or "emailReadImap" or "rabbitmqTrigger" or "amqpTrigger" or "kafkaTrigger" or "awsSqsTrigger");

        private (string Root, bool IsWebhook) Root(N8nNode node, string loopOwner, int depth = 0)
        {
            if (depth > 50)
                return (null, false);

            if (node.Name == loopOwner)
                return ("input", false);

            if (node.IsTrigger)
            {
                return node.ShortType switch
                {
                    "webhook" => ("input", true),
                    "manualTrigger" or "executeWorkflowTrigger" or "start" => ("input", false),
                    // The event a WhatsApp Cloud API webhook carries, which is what n8n's node handed on.
                    "whatsAppTrigger" => ("input.entry[0].changes[0].value", false),
                    _ when IsServiceTrigger(node) => ("input", false),
                    _ => (null, false)
                };
            }

            if (node.Disabled || _passThrough.Contains(node.ShortType))
            {
                var before = _main.Where(l => l.To == node.Name).Select(l => l.From).FirstOrDefault();

                return before == null ? (null, false) : Root(_nodes[before], loopOwner, depth + 1);
            }

            if (node.Key == null)
                return (null, false);

            // What a script returned is one of its outputs, beside its exit code and log.
            return (node.ShortType is "code" or "function" or "functionItem" ? $"steps.{node.Key}.result.outputs.{N8nDataNodes.OutputKey}" : $"steps.{node.Key}.result", false);
        }

        #endregion

        #region HTTP

        private ImportStepSpec HttpStep(N8nNode node, ImportWorkflowSpec spec, N8nScope scope, List<string> problems)
        {
            var p = node.Parameters;
            var legacy = node.TypeVersion < 3;
            var itemKey = _item.Key;
            string[] nameParts = [_name, node.Name];
            var data = new JsonObject();

            JsonNode T(JsonNode value)
            {
                var (translated, found) = N8nExpressions.Translate(value, scope);
                problems.AddRange(found);
                return translated;
            }

            var url = T(p["url"]).Text() ?? string.Empty;

            data["url"] = context.Secrets.ScrubUrl(url, $"the URL of '{node.Name}'", itemKey, nameParts);
            data["method"] = (legacy ? p.Text("requestMethod") : p.Text("method"))?.ToUpperInvariant() ?? "GET";
            data["resultFormat"] = "Body";

            var headers = Pairs(p, legacy ? "headerParametersUi" : "headerParameters", legacy ? "headerParametersJson" : "jsonHeaders", legacy, T, legacy ? true : p.Bool("sendHeaders"));
            var query = Pairs(p, legacy ? "queryParametersUi" : "queryParameters", legacy ? "queryParametersJson" : "jsonQuery", legacy, T, legacy ? true : p.Bool("sendQuery"));

            foreach (var (key, value) in headers.ToList())
            {
                if (value.Text() is { } text && (ImportSecrets.IsSensitiveKey(key) || ImportSecrets.LooksLikeCredential(text)))
                    headers[key] = context.Secrets.Replace(text, $"the {key} header of '{node.Name}'", itemKey, [.. nameParts, key]);
            }

            foreach (var (key, value) in query.ToList())
            {
                if (value.Text() is { } text && ImportSecrets.IsSensitiveKey(key))
                    query[key] = context.Secrets.Replace(text, $"the {key} query parameter of '{node.Name}'", itemKey, [.. nameParts, key]);
            }

            if (headers.Count > 0)
                data["headers"] = headers;

            if (query.Count > 0)
                data["queryParameters"] = query;

            var body = Body(node, legacy, T, problems);

            if (body != null)
            {
                context.Secrets.ScrubObject(body, $"the body of '{node.Name}'", itemKey, nameParts);
                data["body"] = body;
            }

            Authentication(node, data, nameParts, problems);

            var options = p["options"] as JsonObject;

            if (options?.Long("timeout") is { } timeout && timeout > 0)
                data["timeoutSeconds"] = Math.Max(1, (int)Math.Ceiling(timeout / 1000.0));

            if (options?.Bool("allowUnauthorizedCerts") == true || p.Bool("allowUnauthorizedCerts"))
            {
                data["ignoreSslErrors"] = true;
                problems.Add("The request skipped TLS certificate checks (ignoreSslErrors). Turn it off if the server has a valid certificate.");
            }

            if (options?["response"]?["response"]?.Text("responseFormat") is "file")
                problems.Add("The response was saved as a file. The HTTP worker returns the body as the result; files are not kept.");

            return TaskStep(node, spec, data, context.Workers.Http, CommandMapping.HttpJobName, "HTTP");
        }

        private static JsonObject Pairs(JsonObject p, string uiName, string jsonName, bool legacy, Func<JsonNode, JsonNode> translate, bool enabled)
        {
            var result = new JsonObject();

            if (!enabled)
                return result;

            var list = (p[uiName]?[legacy ? "parameter" : "parameters"] as JsonArray)?.OfType<JsonObject>() ?? [];

            foreach (var pair in list)
            {
                var name = pair.Text("name");

                if (!string.IsNullOrWhiteSpace(name))
                    result[name] = translate(pair["value"])?.Text() ?? string.Empty;
            }

            if (p.Text(jsonName) is { Length: > 0 } json && !json.StartsWith('='))
            {
                try
                {
                    if (JsonNode.Parse(json) is JsonObject obj)
                    {
                        foreach (var (key, value) in obj)
                            result[key] = value?.ToString();
                    }
                }
                catch (System.Text.Json.JsonException)
                {
                    // Left out; the node is flagged by its other parameters.
                }
            }

            return result;
        }

        private static JsonObject Body(N8nNode node, bool legacy, Func<JsonNode, JsonNode> translate, List<string> problems)
        {
            var p = node.Parameters;

            if (legacy)
            {
                if (p.Bool("jsonParameters") && p["bodyParametersJson"] is JsonNode legacyJson)
                    return JsonBody(translate(legacyJson).Text(), problems);

                var legacyPairs = (p["bodyParametersUi"]?["parameter"] as JsonArray)?.OfType<JsonObject>().ToList();

                return legacyPairs is { Count: > 0 } ? new JsonObject { ["type"] = "Json", ["content"] = PairObject(legacyPairs, translate) } : null;
            }

            if (!p.Bool("sendBody"))
                return null;

            var contentType = p.Text("contentType") ?? "json";

            switch (contentType)
            {
                case "json":
                    if (p.Text("specifyBody") == "json")
                        return JsonBody(translate(p["jsonBody"]).Text(), problems);

                    var pairs = (p["bodyParameters"]?["parameters"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

                    return new JsonObject { ["type"] = "Json", ["content"] = PairObject(pairs, translate) };

                case "form-urlencoded":
                    var form = (p["bodyParameters"]?["parameters"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
                    var formData = new JsonObject();

                    foreach (var pair in form)
                        formData[pair.Text("name") ?? string.Empty] = translate(pair["value"])?.Text() ?? string.Empty;

                    return new JsonObject { ["type"] = "FormUrlEncoded", ["formData"] = formData };

                case "raw":
                    return new JsonObject { ["type"] = "Text", ["content"] = translate(p["body"])?.Text() ?? string.Empty, ["contentTypeOverride"] = p.Text("rawContentType") };

                default:
                    problems.Add($"A {contentType} body is not imported; files and binary data come from other steps in Fulow. Set the body in the job data.");
                    return null;
            }
        }

        private static JsonObject PairObject(List<JsonObject> pairs, Func<JsonNode, JsonNode> translate)
        {
            var obj = new JsonObject();

            foreach (var pair in pairs)
            {
                var name = pair.Text("name");

                if (!string.IsNullOrWhiteSpace(name))
                    obj[name] = translate(pair["value"])?.DeepClone();
            }

            return obj;
        }

        private static JsonObject JsonBody(string text, List<string> problems)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            try
            {
                return new JsonObject { ["type"] = "Json", ["content"] = JsonNode.Parse(text) };
            }
            catch (System.Text.Json.JsonException)
            {
                // An expression outside quotes ({"total": {{ $json.total }}}) makes the template no JSON until it runs.
                problems.Add("The JSON body has expressions outside of quoted strings; it is sent as text. Rewrite it as JSON with expressions in string values.");

                return new JsonObject { ["type"] = "Text", ["content"] = text, ["contentTypeOverride"] = "application/json" };
            }
        }

        private void Authentication(N8nNode node, JsonObject data, string[] nameParts, List<string> problems)
        {
            var p = node.Parameters;
            var mode = p.Text("authentication") ?? "none";

            if (mode == "none")
                return;

            var credentialType = mode switch
            {
                "genericCredentialType" => p.Text("genericAuthType"),
                "predefinedCredentialType" => p.Text("nodeCredentialType"),
                _ => mode
            };

            var credential = node.Credentials?[credentialType ?? string.Empty] as JsonObject ?? node.Credentials?.Select(c => c.Value).OfType<JsonObject>().FirstOrDefault();
            var credentialName = credential?.Text("name") ?? credentialType ?? "credential";

            string Secret(string suffix) => context.Secrets.Named($"{credentialName}{(suffix == null ? string.Empty : "-" + suffix)}", $"the n8n credential '{credentialName}' of '{node.Name}'", _item.Key);

            switch (credentialType)
            {
                case "httpBasicAuth" or "basicAuth":
                    data["authentication"] = new JsonObject { ["type"] = "Basic", ["credential"] = Secret("user"), ["secret"] = Secret("password") };
                    break;

                case "httpHeaderAuth" or "headerAuth":
                    var headers = data["headers"] as JsonObject ?? [];
                    headers["Authorization"] = Secret(null);
                    data["headers"] = headers;
                    problems.Add($"The n8n credential '{credentialName}' sent a header whose name the export does not include. The step sends it as Authorization; rename the header if the service expects another one.");
                    break;

                case "httpBearerAuth":
                    data["authentication"] = new JsonObject { ["type"] = "Bearer", ["credential"] = Secret(null) };
                    break;

                case "httpQueryAuth":
                    var query = data["queryParameters"] as JsonObject ?? [];
                    query["api_key"] = Secret(null);
                    data["queryParameters"] = query;
                    problems.Add($"The n8n credential '{credentialName}' added a query parameter whose name the export does not include. The step sends it as api_key; rename it if the service expects another one.");
                    break;

                case "oAuth2Api" or "oAuth1Api":
                    data["authentication"] = new JsonObject
                    {
                        ["type"] = "OAuth2",
                        ["tokenUrl"] = "https://TODO/token",
                        ["clientId"] = Secret("client-id"),
                        ["clientSecret"] = Secret("client-secret"),
                        ["grantType"] = "ClientCredentials"
                    };
                    problems.Add($"The OAuth credential '{credentialName}' is mapped to OAuth2 client credentials. Set the token URL and scopes; user (authorization code) logins are not supported by the HTTP worker.");
                    break;

                default:
                    data["authentication"] = new JsonObject { ["type"] = "Bearer", ["credential"] = Secret(null) };
                    problems.Add($"The n8n credential '{credentialName}' ({credentialType}) is sent as a bearer token. Check how the service expects it.");
                    break;
            }
        }

        private ImportStepSpec TaskStep(N8nNode node, ImportWorkflowSpec spec, JsonObject data, string workerId, string jobName, string what)
        {
            var (fixedData, input) = ImportWorkflows.SplitExpressions(data);
            var job = context.NewJob($"{_id}/{node.Raw.Text("id") ?? node.Key}", $"{_name} / {node.Name}");

            job.Ref = $"{_id}/{node.Key}";
            job.Description = $"{what} step of the imported n8n workflow '{_name}'.";
            job.StepOnly = true;
            job.WorkerId = workerId ?? Fallback(jobName);
            job.JobName = jobName;
            job.JobData = fixedData;

            var step = new ImportStepSpec
            {
                Key = node.Key,
                Name = node.Name,
                NodeType = WorkflowNodeType.Task,
                JobRef = job.Ref,
                Input = input,
                SourceType = node.Type,
                X = node.X,
                Y = node.Y,
                Status = ImportItemStatus.Converted,
            };

            if (workerId == null)
            {
                step.Status = ImportItemStatus.NeedsAttention;
                step.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"No worker that runs {jobName} is registered. The job is assigned to '{job.WorkerId}'; start that worker or pick another one on the job."));
            }

            var retry = node.Raw.Bool("retryOnFail");

            if (retry)
            {
                step.Policy = new WorkflowStepPolicy
                {
                    MaxAttempts = (int)Math.Clamp(node.Raw.Long("maxTries") ?? 3, 1, 100),
                    BackoffSeconds = (int)Math.Clamp((node.Raw.Long("waitBetweenTries") ?? 1000) / 1000, 0, 3600),
                };
            }

            if (node.Raw.Text("onError") == "continueRegularOutput" || node.Raw.Bool("continueOnFail"))
                step.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "n8n continued after an error of this node. Add an edge from its 'error' port to the next step to do the same."));

            spec.Jobs.Add(job);

            return step;
        }

        private static string Fallback(string jobName) => jobName switch
        {
            CommandMapping.HttpJobName => "http-worker",
            CommandMapping.CommandJobName => "command-worker",
            CommandMapping.ScriptJobName => "script-worker",
            CommandMapping.SqlJobName => "sql-worker",
            CommandMapping.EmailJobName => "email-worker",
            _ => "worker"
        };

        #endregion

        #region Conditions

        private ImportStepSpec ConditionStep(N8nNode node, N8nScope scope, List<string> problems)
        {
            var expression = Conditions(node.Parameters, node.TypeVersion, scope, problems);

            if (expression == null)
                return Placeholder(node, "The condition could not be converted. " + string.Join(" ", problems));

            var step = Flow(node, WorkflowNodeType.Condition, new JsonObject { ["expression"] = $"{{{{ {expression} }}}}" });

            if (node.ShortType == "filter")
                step.Notes.Add(new ImportNote(ImportNoteLevel.Info, "n8n's Filter dropped the items that did not match; here the steps after it run only when the condition is true."));

            return step;
        }

        private static string Conditions(JsonObject p, double version, N8nScope scope, List<string> problems)
        {
            if (p["conditions"] is JsonObject conditions && conditions["conditions"] is JsonArray list)
            {
                var caseSensitive = conditions["options"]?.Bool("caseSensitive", true) ?? true;
                var parts = list.OfType<JsonObject>().Select(c => Condition(c, caseSensitive, scope, problems)).ToList();

                if (parts.Any(part => part == null) || parts.Count == 0)
                    return null;

                var join = (conditions.Text("combinator") ?? p.Text("combinator")) == "or" ? " || " : " && ";

                return parts.Count == 1 ? parts[0] : string.Join(join, parts.Select(part => $"({part})"));
            }

            // Version 1: { boolean: [...], number: [...], string: [...] }.
            if (p["conditions"] is JsonObject legacy)
            {
                var parts = new List<string>();

                foreach (var (type, entries) in legacy)
                {
                    foreach (var entry in (entries as JsonArray ?? []).OfType<JsonObject>())
                    {
                        var operation = entry.Text("operation") ?? (type == "boolean" ? "equal" : "equal");
                        var left = N8nExpressions.Operand(entry["value1"], scope, problems);
                        var right = N8nExpressions.Operand(entry["value2"], scope, problems);
                        var part = Operation(type, LegacyOperation(operation), left, right, problems);

                        if (part == null)
                            return null;

                        parts.Add(part);
                    }
                }

                if (parts.Count == 0)
                    return null;

                var join = p.Text("combineOperation") == "any" ? " || " : " && ";

                return parts.Count == 1 ? parts[0] : string.Join(join, parts.Select(part => $"({part})"));
            }

            problems.Add("The node has no conditions.");
            return null;
        }

        private static string LegacyOperation(string operation) => operation switch
        {
            "equal" => "equals",
            "notEqual" => "notEquals",
            "smaller" => "lt",
            "smallerEqual" => "lte",
            "larger" => "gt",
            "largerEqual" => "gte",
            _ => operation
        };

        private static string Condition(JsonObject condition, bool caseSensitive, N8nScope scope, List<string> problems)
        {
            var op = condition["operator"] as JsonObject ?? [];
            var type = op.Text("type") ?? "string";
            var operation = op.Text("operation") ?? "equals";
            var left = N8nExpressions.Operand(condition["leftValue"], scope, problems);
            var right = N8nExpressions.Operand(condition["rightValue"], scope, problems);

            if (left == null || right == null)
                return null;

            if (!caseSensitive && type == "string")
            {
                left = $"lower({left})";
                right = $"lower({right})";
            }

            return Operation(type, operation, left, right, problems);
        }

        private static string Operation(string type, string operation, string left, string right, List<string> problems)
        {
            if (left == null || right == null)
                return null;

            switch (operation)
            {
                case "equals": return $"{left} == {right}";
                case "notEquals": return $"{left} != {right}";
                case "gt" or "after": return type == "dateTime" ? DateProblem() : $"{left} > {right}";
                case "lt" or "before": return type == "dateTime" ? DateProblem() : $"{left} < {right}";
                case "gte" or "afterOrEquals": return type == "dateTime" ? DateProblem() : $"{left} >= {right}";
                case "lte" or "beforeOrEquals": return type == "dateTime" ? DateProblem() : $"{left} <= {right}";
                case "contains": return $"contains({left}, {right})";
                case "notContains": return $"!contains({left}, {right})";
                case "startsWith": return $"startsWith({left}, {right})";
                case "notStartsWith": return $"!startsWith({left}, {right})";
                case "endsWith": return $"endsWith({left}, {right})";
                case "notEndsWith": return $"!endsWith({left}, {right})";
                case "isEmpty" or "empty": return $"({left} == null || length({left}) == 0)";
                case "isNotEmpty" or "notEmpty": return $"({left} != null && length({left}) > 0)";
                case "exists": return $"{left} != null";
                case "notExists": return $"{left} == null";
                case "true": return $"{left} == true";
                case "false": return $"{left} == false";
                case "lengthEquals": return $"length({left}) == {right}";
                case "lengthNotEquals": return $"length({left}) != {right}";
                case "lengthGt": return $"length({left}) > {right}";
                case "lengthLt": return $"length({left}) < {right}";
                case "lengthGte": return $"length({left}) >= {right}";
                case "lengthLte": return $"length({left}) <= {right}";
                default:
                    problems.Add($"The comparison '{operation}' ({type}) has no Fulow operator.");
                    return null;
            }

            string DateProblem()
            {
                problems.Add("Dates are compared as text in Fulow; check that both sides are ISO 8601 dates in UTC.");
                return operation switch
                {
                    "after" => $"{left} > {right}",
                    "before" => $"{left} < {right}",
                    "afterOrEquals" => $"{left} >= {right}",
                    _ => $"{left} <= {right}"
                };
            }
        }

        private ImportStepSpec SwitchStep(N8nNode node, N8nScope scope, List<string> problems)
        {
            var p = node.Parameters;
            var cases = new JsonArray();
            var ports = new List<List<string>>();
            var takenPorts = new HashSet<string>(StringComparer.Ordinal);

            if (p.Text("mode") == "expression")
                return Placeholder(node, "A Switch that picks its output with an expression has no Fulow equivalent; write one case per output.");

            if (node.TypeVersion >= 3)
            {
                var rules = (p["rules"]?["values"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

                for (var i = 0; i < rules.Count; i++)
                {
                    var rule = rules[i];
                    var expression = Conditions(rule, node.TypeVersion, scope, problems);

                    if (expression == null)
                        return Placeholder(node, "A case of the Switch could not be converted. " + string.Join(" ", problems));

                    var port = ImportNames.StepKey(rule.Bool("renameOutput") && rule.Text("outputKey") is { Length: > 0 } key ? key : $"case_{i + 1}", takenPorts);

                    cases.Add(new JsonObject { ["port"] = port, ["expression"] = $"{{{{ {expression} }}}}" });
                    ports.Add([port]);
                }

                var fallback = p["options"]?.Text("fallbackOutput");

                if (fallback == "extra")
                    ports.Add(["default"]);
                else if (int.TryParse(fallback, out var index) && index >= 0 && index < ports.Count)
                    ports[index].Add("default");
            }
            else
            {
                var value = N8nExpressions.Operand(p["value1"], scope, problems);
                var type = p.Text("dataType") ?? "number";
                var rules = (p["rules"]?["rules"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
                var outputs = rules.Select(r => (int)(r.Long("output") ?? 0)).DefaultIfEmpty(0).Max() + 1;

                for (var i = 0; i < outputs; i++)
                    ports.Add([]);

                foreach (var group in rules.GroupBy(r => (int)(r.Long("output") ?? 0)))
                {
                    var parts = group.Select(r => Operation(type, LegacyOperation(r.Text("operation") ?? "equal"), value, N8nExpressions.Operand(r["value2"], scope, problems), problems)).ToList();

                    if (parts.Any(x => x == null))
                        return Placeholder(node, "A rule of the Switch could not be converted. " + string.Join(" ", problems));

                    var port = ImportNames.StepKey($"output_{group.Key}", takenPorts);

                    cases.Add(new JsonObject { ["port"] = port, ["expression"] = $"{{{{ {string.Join(" || ", parts.Select(x => $"({x})"))} }}}}" });
                    ports[group.Key].Add(port);
                }

                if (p.Long("fallbackOutput") is { } fallback && fallback >= 0 && fallback < ports.Count)
                    ports[(int)fallback].Add("default");
            }

            if (cases.Count == 0)
                return Placeholder(node, "The Switch has no rules.");

            var config = new JsonObject { ["cases"] = cases };
            var step = Flow(node, WorkflowNodeType.Switch, config);

            // Kept only while building edges; removed before the workflow is saved.
            config["n8nPorts"] = new JsonArray([.. ports.Select(list => (JsonNode)new JsonArray([.. list.Select(x => (JsonNode)x)]))]);

            return step;
        }

        #endregion

        #region Wait, sub-workflows, loops

        private ImportStepSpec WaitStep(N8nNode node, N8nScope scope, List<string> problems)
        {
            var p = node.Parameters;

            switch (p.Text("resume") ?? "timeInterval")
            {
                case "timeInterval":
                    var amount = double.TryParse(p.Text("amount"), NumberStyles.Float, CultureInfo.InvariantCulture, out var a) ? a : 1;
                    var seconds = (p.Text("unit") ?? "hours") switch
                    {
                        "seconds" => amount,
                        "minutes" => amount * 60,
                        "days" => amount * 86400,
                        _ => amount * 3600
                    };

                    return Flow(node, WorkflowNodeType.Delay, new JsonObject { ["seconds"] = (long)Math.Round(seconds) });

                case "specificTime":
                    var (until, found) = N8nExpressions.Translate(p["dateTime"], scope);
                    problems.AddRange(found);
                    return Flow(node, WorkflowNodeType.Delay, new JsonObject { ["until"] = until?.Text() ?? string.Empty });

                default:
                    var config = new JsonObject { ["eventName"] = $"n8n.{CommandMapping.CommandName(_name)}.{node.Key}"[..Math.Min(100, $"n8n.{CommandMapping.CommandName(_name)}.{node.Key}".Length)] };

                    if (p.Bool("limitWaitTime"))
                    {
                        var resumeAmount = p.Long("resumeAmount") ?? 1;
                        config["timeoutSeconds"] = resumeAmount * ((p.Text("resumeUnit") ?? "hours") switch { "seconds" => 1, "minutes" => 60, "days" => 86400, _ => 3600 });
                    }

                    return Flow(node, WorkflowNodeType.WaitForEvent, config, new ImportNote(ImportNoteLevel.Attention,
                        $"The node waited for a call of its resume address. In Fulow it waits for the event '{config.Text("eventName")}': send it with POST /api/v1/workflows/events instead."));
            }
        }

        private ImportStepSpec SubWorkflowStep(N8nNode node, N8nScope scope, List<string> problems)
        {
            var p = node.Parameters;

            if ((p.Text("source") ?? "database") != "database")
                return Placeholder(node, $"The sub-workflow came from '{p.Text("source")}'. Import that workflow and pick it in this step.");

            var target = Locator(p["workflowId"]).Text();

            if (string.IsNullOrWhiteSpace(target) || target.StartsWith('='))
                return Placeholder(node, "The sub-workflow is chosen by an expression; pick the workflow in this step.");

            var config = new JsonObject();

            if (importIds.Contains(target))
            {
                config["workflowRef"] = target;

                var key = ImportNames.ItemKey(ImportItemKind.Workflow, target);

                if (!_item.DependsOn.Contains(key))
                    _item.DependsOn.Add(key);
            }
            else if (context.Environment.Imported.FirstOrDefault(i => i.Source == context.SourceName && i.Kind == nameof(ImportItemKind.Workflow) && i.OriginalId == target && i.EntityExists) is { } earlier)
            {
                config["workflowId"] = earlier.EntityId.ToString();
            }
            else
            {
                var cached = (p["workflowId"] as JsonObject)?.Text("cachedResultName");

                return Placeholder(node, $"The workflow '{cached ?? target}' it runs is not in this import. Import it too, then pick it in this step.");
            }

            var step = Flow(node, WorkflowNodeType.SubWorkflow, config);

            if (p["workflowInputs"]?["value"] is JsonObject mapping && mapping.Count > 0)
            {
                var (input, found) = N8nExpressions.Translate(mapping, scope);
                problems.AddRange(found);
                step.Input = input;
            }
            else
            {
                step.Notes.Add(new ImportNote(ImportNoteLevel.Info, "n8n passed the node's items to the sub-workflow; in Fulow the step's input is the sub-workflow's input. Map the fields it needs."));
            }

            if (p["options"]?.Bool("waitForSubWorkflow", true) == false)
                step.Notes.Add(new ImportNote(ImportNoteLevel.Info, "n8n did not wait for the sub-workflow; Fulow waits for its run to end."));

            return step;
        }

        private ImportStepSpec LoopStep(N8nNode node, ImportWorkflowSpec spec, N8nScope scope, List<string> problems)
        {
            if (node.TypeVersion < 3)
                return Placeholder(node, "Split in Batches before version 3 loops through an IF back to itself, which Fulow has no node for. Use a ForEach step with a workflow for one item.");

            var body = _nodes.Values.Where(n => n.LoopOwner == node.Name).ToList();

            if (body.Count == 0)
                return Placeholder(node, "The loop has no nodes in its loop output.");

            var childId = $"{_id}/{node.Raw.Text("id") ?? node.Key}";
            var child = new ImportWorkflowSpec
            {
                OriginalId = childId,
                Name = ImportNames.DisplayName($"{_name} / {node.Name}"),
                Description = $"One item of the loop '{node.Name}' of the imported n8n workflow '{_name}'. Run by its ForEach step.",
                Tags = [$"imported:{context.SourceName}"],
                TimeZoneId = spec.TimeZoneId,
            };

            BuildSteps(child, body, node.Name);

            // The jobs of the body belong to the child workflow.
            child.IsActive = true;

            spec.Children.Add(child);

            var items = scope.Json == null ? "{{ input }}" : $"{{{{ {scope.Json} }}}}";
            var step = Flow(node, WorkflowNodeType.ForEach, new JsonObject { ["workflowRef"] = childId, ["items"] = items, ["concurrency"] = 1 },
                new ImportNote(ImportNoteLevel.Info, $"The loop body is the workflow '{child.Name}', run once per item, one at a time."));

            problems.Add($"Check that the items expression {items} gives the list to loop over: n8n looped over the items the node received, Fulow over a list in a step result.");

            if (node.Parameters.Long("batchSize") is { } size && size > 1)
                step.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"n8n handed the body {size} items at a time; Fulow runs it for every item."));

            return step;
        }

        #endregion

        #region Commands, agents and connectors

        private ImportStepSpec CommandStep(N8nNode node, ImportWorkflowSpec spec, N8nScope scope, List<string> problems)
        {
            var (command, found) = N8nExpressions.Translate(node.Parameters["command"], scope);

            if (found.Count > 0 || command.Text() is not { Length: > 0 } line || line.Contains("{{", StringComparison.Ordinal))
                return Placeholder(node, "The command uses expressions; a Command worker command is fixed in the worker's configuration. Turn the values into parameters of the command.");

            var name = CommandMapping.CommandName(context.SourceName, _name, node.Name);
            var mapped = CommandMapping.Shell(name, line, null, $"From the n8n node '{node.Name}' of '{_name}'.", context.Secrets, _item.Key, [_name, node.Name]);

            context.Commands.Add(mapped);
            problems.Add($"Add the command '{name}' to the Command worker's configuration (commands.json in the download).");

            return TaskStep(node, spec, mapped.JobData, context.Workers.Command, CommandMapping.CommandJobName, "Command");
        }

        private ImportStepSpec AgentStep(N8nNode node, N8nScope scope, List<string> problems)
        {
            var p = node.Parameters;
            var model = _ai.Where(l => l.To == node.Name && _aiType.GetValueOrDefault((l.From, l.Output, l.To)) == "ai_languageModel").Select(l => _nodes[l.From]).FirstOrDefault();
            var tools = _ai.Where(l => l.To == node.Name && _aiType.GetValueOrDefault((l.From, l.Output, l.To)) == "ai_tool").Select(l => l.From).ToList();
            var memory = _ai.Any(l => l.To == node.Name && _aiType.GetValueOrDefault((l.From, l.Output, l.To)) == "ai_memory");

            var provider = model?.ShortType switch
            {
                "lc.lmChatOpenAi" or "lc.lmOpenAi" or "lc.lmChatAzureOpenAi" => "OpenAI",
                "lc.lmChatAnthropic" => "Anthropic",
                "lc.lmChatGoogleGemini" or "lc.lmChatGoogleVertex" => "Gemini",
                null => null,
                _ => "OpenAICompatible"
            };

            var modelName = model == null ? null : (Locator(model.Parameters["model"]) ?? model.Parameters["modelName"]).Text();
            var connections = context.Environment.AiConnections;
            var connection = connections.FirstOrDefault(c => provider != null && string.Equals(c.Provider, provider, StringComparison.OrdinalIgnoreCase)).Name
                             ?? connections.FirstOrDefault().Name;

            if (connection == null)
            {
                connection = CommandMapping.CommandName("n8n", provider ?? "ai");
                problems.Add($"Create an AI connection named '{connection}'{(provider != null ? $" for {provider}" : string.Empty)}, or pick another connection in the step.");
            }
            else if (provider != null && !connections.Any(c => c.Name == connection && string.Equals(c.Provider, provider, StringComparison.OrdinalIgnoreCase)))
            {
                problems.Add($"The agent used {provider}; it is set to the AI connection '{connection}'. Check the model.");
            }

            var system = p["options"]?.Text("systemMessage");

            if (system?.StartsWith('=') == true)
            {
                problems.Add("The system message had expressions. Agent instructions are fixed text; put the data into the step input.");
                system = system[1..];
            }

            if (system?.Contains("{{", StringComparison.Ordinal) == true)
                system = system.Replace("{{", "(").Replace("}}", ")");

            var prompt = p.Text("promptType") == "define" ? p["text"] : JsonValue.Create("={{ $json.chatInput }}");
            var (translatedPrompt, found) = N8nExpressions.Translate(prompt, scope);
            problems.AddRange(found);

            var config = new JsonObject
            {
                ["connection"] = connection,
                ["model"] = modelName ?? string.Empty,
                ["instructions"] = string.IsNullOrWhiteSpace(system) ? "You are a helpful assistant." : system,
                ["tools"] = new JsonArray(),
                ["maxTurns"] = (int)Math.Clamp(p["options"]?.Long("maxIterations") ?? 10, 1, 50),
            };

            var step = Flow(node, WorkflowNodeType.Agent, config);

            step.Input = new JsonObject { ["prompt"] = translatedPrompt };

            if (tools.Count > 0)
                problems.Add($"The tools {string.Join(", ", tools.Select(t => $"'{t}'"))} are not imported. Add jobs, workflows or MCP servers as tools in the agent's panel.");

            if (memory)
                step.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The agent's memory is not imported: every run starts a new conversation."));

            return step;
        }

        private static bool IsSendMail(N8nNode node)
        {
            var resource = node.Parameters.Text("resource") ?? "message";
            var operation = node.Parameters.Text("operation") ?? "send";

            return node.ShortType == "emailSend" || (resource == "message" && operation == "send");
        }

        /// <summary>
        /// A mail sent from Gmail, Outlook or n8n's SMTP node, sent by the e-mail worker. The worker sends over SMTP with
        /// the account its configuration names: for Gmail an app password on smtp.gmail.com.
        /// </summary>
        private ImportStepSpec EmailStep(N8nNode node, ImportWorkflowSpec spec, N8nScope scope, List<string> problems)
        {
            var p = node.Parameters;

            JsonNode V(params string[] names) => names.Select(name => Translate(Locator(p[name]), scope, problems)).FirstOrDefault(v => v != null);

            var to = V("sendTo", "toEmail", "toRecipients");
            var html = node.ShortType == "emailSend" ? p.Text("emailFormat") is "html" or "both" || p["html"] != null : (p.Text("emailType") ?? "html") == "html";

            var configName = node.ShortType switch
            {
                "gmail" => "gmail",
                "microsoftOutlook" => "outlook",
                _ => "default"
            };

            var data = new JsonObject
            {
                ["configName"] = configName,
                ["to"] = to is JsonValue value && value.TryGetValue<string>(out var text) && !text.Contains("{{", StringComparison.Ordinal)
                    ? new JsonArray([.. text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(a => (JsonNode)a)])
                    : to is null ? null : new JsonArray(to),
                ["subject"] = V("subject"),
                ["body"] = V("message", "text", "html", "bodyContent"),
                ["isHtml"] = html,
            };

            if (V("fromEmail") is { } from)
                data["fromEmail"] = from;

            foreach (var (key, item) in data.ToList())
            {
                if (item == null)
                    data.Remove(key);
            }

            var step = TaskStep(node, spec, data, context.Workers.Email, CommandMapping.EmailJobName, "E-mail");

            step.Notes.Add(new ImportNote(ImportNoteLevel.Attention, node.ShortType switch
            {
                "gmail" => $"Gmail is sent over SMTP: add an SMTP configuration named 'gmail' to the e-mail worker (smtp.gmail.com, port 587, the account and an app password){CredentialHint(node)}.",
                "microsoftOutlook" => $"Outlook is sent over SMTP: add an SMTP configuration named 'outlook' to the e-mail worker (smtp.office365.com, port 587){CredentialHint(node)}.",
                _ => $"Add the SMTP server n8n used to the e-mail worker as its default configuration{CredentialHint(node)}."
            }));

            return step;
        }

        private ImportStepSpec ConnectorStep(N8nNode node, ImportWorkflowSpec spec, N8nScope scope, List<string> problems)
        {
            var p = node.Parameters;
            var resource = p.Text("resource");
            var operation = p.Text("operation");

            JsonNode V(string name) => Translate(Locator(p[name]), scope, problems);
            JsonNode Nested(string parent, string name) => Translate(Locator(p[parent]?[name]), scope, problems);

            (string Connector, string Action, JsonObject Input)? mapped = node.ShortType switch
            {
                "slack" when (resource ?? "message") == "message" && (operation ?? "post") == "post"
                    => ("slack", "sendMessage", new JsonObject { ["channel"] = V("channelId") ?? V("channel"), ["text"] = V("text") }),
                "telegram" when (resource ?? "message") == "message" && (operation ?? "sendMessage") == "sendMessage"
                    => ("telegram", "sendMessage", new JsonObject { ["chatId"] = V("chatId"), ["text"] = V("text") }),
                "github" when (resource ?? "issue") == "issue" && (operation ?? "create") == "create"
                    => ("github", "createIssue", new JsonObject { ["owner"] = V("owner"), ["repo"] = V("repository"), ["title"] = V("title"), ["body"] = V("body") }),
                "github" when resource == "issue" && operation == "createComment"
                    => ("github", "addComment", new JsonObject { ["owner"] = V("owner"), ["repo"] = V("repository"), ["number"] = V("issueNumber"), ["body"] = V("body") }),
                "jira" when (resource ?? "issue") == "issue" && (operation ?? "create") == "create"
                    => ("jira", "createIssue", new JsonObject { ["project"] = V("project"), ["issueType"] = V("issueType"), ["summary"] = V("summary"), ["description"] = Nested("additionalFields", "description") }),
                "jira" when resource == "issueComment" && (operation ?? "add") == "add"
                    => ("jira", "addComment", new JsonObject { ["issue"] = V("issueKey"), ["body"] = V("comment") }),
                "googleSheets" when operation is "append" or "appendOrUpdate"
                    => ("google-sheets", "appendRows", new JsonObject { ["spreadsheetId"] = V("documentId"), ["range"] = V("sheetName") }),
                "microsoftTeams" => ("teams", "sendMessage", new JsonObject { ["text"] = V("message") ?? V("messageText") }),
                _ => null
            };

            if (mapped == null)
            {
                if (context.Environment.ProjectConnectors.Contains(node.ShortType))
                    return Placeholder(node, $"The project has a '{node.ShortType}' connector. Pick its action and input in a Task step of the HTTP worker; the n8n operation '{resource}/{operation}' cannot be matched automatically.");

                return Placeholder(node, $"The n8n node '{node.Type}'{(operation != null ? $" ({resource}/{operation})" : string.Empty)} has no Fulow connector. Call the service's API with an HTTP step, or import its OpenAPI document as a connector.");
            }

            var (connector, action, input) = mapped.Value;

            foreach (var (key, value) in input.ToList())
            {
                if (value == null)
                    input.Remove(key);
            }

            var connection = context.Environment.ConnectorConnections.FirstOrDefault(c => string.Equals(c.ConnectorKey, connector, StringComparison.OrdinalIgnoreCase)).Name;

            if (connection == null)
            {
                connection = CommandMapping.CommandName("n8n", connector);
                problems.Add($"Create a {connector} connection named '{connection}' on the Connectors page{CredentialHint(node)}.");
            }

            if (node.ShortType == "googleSheets")
                problems.Add("Map the columns n8n appended to 'values' (a list of rows) in the step input.");

            if (node.ShortType == "microsoftTeams")
                problems.Add("n8n posted to Teams through Microsoft Graph; the Fulow Teams connector posts to an incoming webhook. Set up the webhook for the channel.");

            var data = new JsonObject
            {
                ["connector"] = new JsonObject { ["connection"] = connection, ["action"] = action },
                ["input"] = input,
            };

            return TaskStep(node, spec, data, context.Workers.Http, CommandMapping.HttpJobName, $"{connector} connector");
        }

        private string CredentialHint(N8nNode node)
        {
            var credential = node.Credentials?.Select(c => c.Value).OfType<JsonObject>().FirstOrDefault()?.Text("name");

            return credential == null ? string.Empty : $", with the secrets of the n8n credential '{credential}'";
        }

        private static JsonNode Translate(JsonNode value, N8nScope scope, List<string> problems)
        {
            if (value == null)
                return null;

            var (translated, found) = N8nExpressions.Translate(value, scope);
            problems.AddRange(found);

            return translated;
        }

        #endregion

        private JsonArray StickyNotes()
        {
            var notes = new JsonArray();

            foreach (var note in _nodes.Values.Where(n => n.ShortType == "stickyNote"))
            {
                // An empty note is an n8n canvas leftover; here it would only be an empty yellow box.
                if (string.IsNullOrWhiteSpace(note.Parameters.Text("content")))
                    continue;

                notes.Add(new JsonObject
                {
                    ["text"] = ImportParsing.Shorten(note.Parameters.Text("content") ?? string.Empty, 4000),
                    ["x"] = note.X ?? 0,
                    ["y"] = note.Y ?? 0,
                    ["width"] = note.Parameters.Long("width") ?? 240,
                    ["height"] = note.Parameters.Long("height") ?? 160,
                });
            }

            return notes.Count == 0 ? null : notes;
        }
    }
}
