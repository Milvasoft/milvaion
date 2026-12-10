using System.Text.Json.Nodes;

namespace Milvaion.Application.Importing.Sources;

/// <summary>
/// Reads Kestra flows (YAML, one or many documents) and maps them to workflows: tasks to steps, flowable tasks
/// (Sequential, Parallel, If, Switch, ForEach, Subflow, Dag) to the graph, Schedule and Webhook triggers to the
/// workflow's schedule and webhook triggers, and Flow, HTTP, JDBC, mail, queue and file triggers to event triggers.
/// </summary>
public static partial class KestraImporter
{
    /// <summary>
    /// Reads the files into the context.
    /// </summary>
    public static void Read(IReadOnlyList<ImportFile> files, ImportContext context)
    {
        var flows = new List<JsonObject>();

        foreach (var file in files.Where(f => !string.IsNullOrWhiteSpace(f.Content)))
        {
            var documents = ImportParsing.LooksLikeJson(file.Content) ? [ImportParsing.Json(file.Content, file.Name)] : ImportParsing.YamlDocuments(file.Content, file.Name);

            foreach (var document in documents)
            {
                if (document is JsonObject flow && flow.Text("id") != null && flow["tasks"] is JsonArray)
                    flows.Add(flow);
                else if (document is JsonArray list)
                    flows.AddRange(list.OfType<JsonObject>().Where(f => f.Text("id") != null && f["tasks"] is JsonArray));
                else
                    throw ImportMessages.Error(ImportMessages.NotKestra, ImportMessages.FileName(file.Name));
            }
        }

        if (flows.Count == 0)
            throw ImportMessages.Error(ImportMessages.NoKestraFlow);

        var ids = flows.Select(FlowId).ToHashSet(StringComparer.Ordinal);

        foreach (var flow in flows)
            new FlowReader(flow, context, ids).Read();
    }

    private static string FlowId(JsonObject flow) => $"{flow.Text("namespace") ?? "default"}.{flow.Text("id")}";

    private static string ShortType(string type)
    {
        type ??= string.Empty;

        var index = type.LastIndexOf('.');

        return index < 0 ? type : type[(index + 1)..];
    }

    private sealed record Exit(string Key, string Port);

    private sealed partial class FlowReader(JsonObject flow, ImportContext context, HashSet<string> importIds)
    {
        private ImportContext Context => context;
        private HashSet<string> ImportIds => importIds;

        private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Key, string Kind)> _outputs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);
        private string _id;
        private string _flowId;
        private string _namespace;
        private ImportPlanItem _item;
        private int _row;

        public void Read()
        {
            _flowId = flow.Text("id");
            _namespace = flow.Text("namespace") ?? "default";
            _id = FlowId(flow);
            _item = context.Add(ImportItemKind.Workflow, _id, _id);

            foreach (var (key, value) in flow["variables"] as JsonObject ?? [])
                _variables[key] = value is JsonValue ? value.Text() : value?.ToJsonString();

            var spec = new ImportWorkflowSpec
            {
                OriginalId = _id,
                Name = _item.Name,
                Description = ImportParsing.Shorten(flow.Text("description") ?? $"Imported from the Kestra flow {_id}.", 2000),
                Tags = [$"imported:{context.SourceName}", $"namespace:{_namespace}", .. Labels()],
                TimeZoneId = context.DefaultTimeZone,
                InputSchema = Inputs(),
            };

            Triggers(spec);

            var tasks = flow["tasks"] as JsonArray ?? [];

            if (tasks.Count > ImportLimits.MaxSteps)
                throw ImportMessages.Error(ImportMessages.TooManyNodes, _id, ImportLimits.MaxSteps);

            Compile(spec, tasks, [], inLoop: false);

            foreach (var (section, what) in new[] { ("errors", "error tasks"), ("finally", "finally tasks"), ("afterExecution", "afterExecution tasks") })
            {
                if (flow[section] is JsonArray { Count: > 0 })
                    _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The flow's {what} are not imported. Add 'error' edges from the steps whose failure they handled, or an alert rule."));
            }

            if (flow["outputs"] is JsonArray { Count: > 0 })
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The flow's outputs are not imported; a run's result is the results of its last steps."));

            if (spec.Steps.Count == 0)
            {
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported, "The flow has no tasks."));
                return;
            }

            foreach (var workflow in ImportWorkflows.ChildrenFirst(spec))
                ImportWorkflows.Layout(workflow);

            var errors = ImportWorkflows.Check(spec);

            if (errors.Count > 0)
            {
                _item.Notes.AddRange(errors.Select(e => new ImportNote(ImportNoteLevel.Unsupported, e)));
                return;
            }

            spec.IsActive = !flow.Bool("disabled");

            if (!spec.IsActive)
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The flow was disabled, so the workflow is created disabled."));

            _item.Workflow = spec;
            _item.Summary = $"{spec.Steps.Count} steps" + (spec.Cron != null ? $", cron {spec.Cron}" : string.Empty) + ImportTriggers.Summary(spec.Triggers);
        }

        private IEnumerable<string> Labels()
        {
            switch (flow["labels"])
            {
                case JsonObject map:
                    return map.Select(p => $"{p.Key}:{p.Value.Text()}");
                case JsonArray list:
                    return list.OfType<JsonObject>().Select(l => $"{l.Text("key")}:{l.Text("value")}");
                default:
                    return [];
            }
        }

        private JsonObject Inputs()
        {
            var inputs = (flow["inputs"] as JsonArray)?.OfType<JsonObject>().ToList();

            if (inputs is not { Count: > 0 })
                return null;

            var properties = new JsonObject();
            var required = new JsonArray();

            foreach (var input in inputs)
            {
                var id = input.Text("id") ?? input.Text("name");

                if (id == null)
                    continue;

                var type = (input.Text("type") ?? "STRING").ToUpperInvariant();
                var property = new JsonObject
                {
                    ["type"] = type switch
                    {
                        "INT" => "integer",
                        "FLOAT" => "number",
                        "BOOLEAN" or "BOOL" => "boolean",
                        "JSON" => "object",
                        "ARRAY" or "MULTISELECT" => "array",
                        _ => "string"
                    }
                };

                if (input.Text("description") is { } description)
                    property["description"] = description;

                if (type is "SELECT" or "ENUM" && input["values"] is JsonArray values)
                    property["enum"] = values.DeepClone();

                if (type is "SECRET" or "FILE" or "URI")
                    _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The input '{id}' was a {type}. Run inputs are JSON; pass a secret's name or an address instead."));

                var defaults = input["defaults"] ?? input["default"];

                if (defaults != null)
                    property["default"] = defaults.DeepClone();

                if (input.Bool("required", true) && defaults == null)
                    required.Add(id);

                properties[id] = property;
            }

            var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };

            if (required.Count > 0)
                schema["required"] = required;

            return schema;
        }

        private void Triggers(ImportWorkflowSpec spec)
        {
            var schedules = 0;

            foreach (var trigger in (flow["triggers"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var type = ShortType(trigger.Text("type"));
                var id = trigger.Text("id") ?? type;

                if (trigger.Bool("disabled"))
                {
                    _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The trigger '{id}' was disabled and is not imported."));
                    continue;
                }

                switch (type)
                {
                    case "Schedule":
                        if (schedules++ > 0)
                        {
                            _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The schedule '{id}' is not imported: a Milvaion workflow has one schedule."));
                            break;
                        }

                        var cron = CronConversion.FromUnix(trigger.Text("cron"), allowSeconds: trigger.Bool("withSeconds"), vixieDays: true);

                        _item.Notes.AddRange(cron.Notes);

                        if (!cron.Ok)
                            break;

                        spec.Cron = cron.Cron;

                        if (trigger.Text("timezone") is { } zone)
                        {
                            spec.TimeZoneId = CronConversion.NormalizeTimeZone(zone) ?? spec.TimeZoneId;

                            if (CronConversion.NormalizeTimeZone(zone) == null)
                                _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The time zone '{zone}' is not known; the schedule runs in {spec.TimeZoneId}."));
                        }

                        if (trigger["inputs"] is JsonObject inputs)
                            spec.ScheduleInput = inputs.DeepClone();

                        if (trigger["backfill"] != null)
                            _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The schedule's backfill is not imported."));

                        if (trigger["conditions"] is JsonArray { Count: > 0 })
                            _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "The schedule had conditions. Add a Condition step at the start, or an exclusion calendar."));

                        break;

                    case "Webhook":
                        var name = CommandMapping.CommandName(id);

                        spec.Triggers.Add(new ImportTriggerSpec { Name = name });
                        _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
                            $"The webhook '{id}' becomes the webhook trigger '{name}' with a new address, shown once after the import. Its Kestra key is not copied. Callers send POST with a JSON body, which is the run input."));
                        break;

                    default:
                        if (EventTrigger(spec, trigger, type, id))
                            break;

                        _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The trigger '{id}' ({trigger.Text("type")}) has no Milvaion equivalent. Call a webhook trigger from the other system instead."));
                        break;
                }
            }
        }

        #region Tasks

        private List<Exit> Compile(ImportWorkflowSpec spec, JsonArray tasks, List<Exit> entries, bool inLoop)
        {
            var current = entries;

            foreach (var task in tasks.OfType<JsonObject>())
                current = CompileTask(spec, task, current, inLoop);

            return current;
        }

        private List<Exit> CompileTask(ImportWorkflowSpec spec, JsonObject task, List<Exit> entries, bool inLoop)
        {
            var type = task.Text("type") ?? string.Empty;
            var shortType = ShortType(type);
            var id = task.Text("id") ?? shortType;

            if (task.Bool("disabled"))
            {
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The task '{id}' was disabled and is left out."));
                return entries;
            }

            switch (shortType)
            {
                case "Sequential" or "WorkingDirectory" or "AllowFailure":
                    if (shortType == "AllowFailure")
                        _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"'{id}' let its tasks fail without failing the flow. Add 'error' edges from those steps to do the same."));

                    if (shortType == "WorkingDirectory")
                        _item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"'{id}' shared a working directory between its tasks; steps share data through their results instead."));

                    return Compile(spec, task["tasks"] as JsonArray ?? [], entries, inLoop);

                case "Parallel" or "EachParallel" when task["tasks"] is JsonArray && shortType == "Parallel":
                    var branches = (task["tasks"] as JsonArray).OfType<JsonObject>().SelectMany(child => CompileTask(spec, child, entries, inLoop)).ToList();
                    var join = AddStep(spec, id, new ImportStepSpec { Name = $"{id} (join)", NodeType = WorkflowNodeType.Merge, Config = new JsonObject { ["mode"] = "all" }, SourceType = type, Status = ImportItemStatus.Converted }, branches);
                    return [new Exit(join, null)];

                case "If":
                    return If(spec, task, id, type, entries, inLoop);

                case "Switch":
                    return Switch(spec, task, id, type, entries, inLoop);

                case "ForEach" or "EachSequential" or "EachParallel":
                    return [new Exit(AddStep(spec, id, ForEach(spec, task, id, type, inLoop), entries), null)];

                case "Dag":
                    return Dag(spec, task, entries, inLoop);

                default:
                    var step = Leaf(spec, task, id, type, shortType, inLoop);
                    return [new Exit(AddStep(spec, id, step, entries), null)];
            }
        }

        private string AddStep(ImportWorkflowSpec spec, string id, ImportStepSpec step, List<Exit> entries)
        {
            step.Key ??= ImportNames.StepKey(id, _keys);
            _row++;

            spec.Steps.Add(step);

            foreach (var entry in entries)
                spec.Edges.Add(new ImportEdgeSpec(entry.Key, step.Key, entry.Port));

            return step.Key;
        }

        private List<Exit> If(ImportWorkflowSpec spec, JsonObject task, string id, string type, List<Exit> entries, bool inLoop)
        {
            var problems = new List<string>();
            var condition = task["condition"];
            string expression;

            if (condition.Text() is { } text && text.Contains("{{", StringComparison.Ordinal))
            {
                var inner = text.Trim();

                expression = inner.StartsWith("{{", StringComparison.Ordinal) && inner.EndsWith("}}", StringComparison.Ordinal) && inner.IndexOf("{{", 2, StringComparison.Ordinal) < 0
                    ? KestraExpressions.Code(inner[2..^2].Trim(), Scope(inLoop), problems)
                    : null;

                // A comparison is a condition already; a value is true when it renders as "true", as in Kestra.
                if (expression != null && !System.Text.RegularExpressions.Regex.IsMatch(expression, @"==|!=|>|<|&&|\|\||^!|\btrue\b|\bfalse\b"))
                    expression = $"toString({expression}) == 'true'";
            }
            else
            {
                expression = condition.Text() is "true" or "false" ? condition.Text() : null;
            }

            ImportStepSpec step;

            if (expression == null)
            {
                step = ImportWorkflows.Placeholder(null, id, type, $"The condition could not be converted. {string.Join(" ", problems)}");
            }
            else
            {
                step = new ImportStepSpec { Name = id, NodeType = WorkflowNodeType.Condition, Config = new JsonObject { ["expression"] = $"{{{{ {expression} }}}}" }, SourceType = type, Status = ImportItemStatus.Converted };
            }

            var key = AddStep(spec, id, step, entries);
            var placeholder = step.NodeType == WorkflowNodeType.Delay;
            var then = Compile(spec, task["then"] as JsonArray ?? [], [new Exit(key, placeholder ? null : "true")], inLoop);
            var otherwise = task["else"] is JsonArray { Count: > 0 } elseTasks ? Compile(spec, elseTasks, [new Exit(key, placeholder ? null : "false")], inLoop) : [new Exit(key, placeholder ? null : "false")];

            return [.. then, .. otherwise];
        }

        private List<Exit> Switch(ImportWorkflowSpec spec, JsonObject task, string id, string type, List<Exit> entries, bool inLoop)
        {
            var problems = new List<string>();
            var value = task.Text("value") ?? string.Empty;
            var inner = value.Trim();
            var operand = inner.StartsWith("{{", StringComparison.Ordinal) && inner.EndsWith("}}", StringComparison.Ordinal)
                ? KestraExpressions.Code(inner[2..^2].Trim(), Scope(inLoop), problems)
                : KestraTextLiteral(value);

            var cases = task["cases"] as JsonObject ?? [];
            var ports = new HashSet<string>(StringComparer.Ordinal);
            var config = new JsonArray();
            var branches = new List<(string Port, JsonArray Tasks)>();

            foreach (var (caseValue, tasks) in cases)
            {
                var port = ImportNames.StepKey(caseValue, ports);

                config.Add(new JsonObject { ["port"] = port, ["expression"] = $"{{{{ toString({operand}) == {KestraTextLiteral(caseValue)} }}}}" });
                branches.Add((port, tasks as JsonArray ?? []));
            }

            if (operand == null || config.Count == 0)
            {
                var placeholder = ImportWorkflows.Placeholder(null, id, type, $"The Switch could not be converted. {string.Join(" ", problems)}");
                var key = AddStep(spec, id, placeholder, entries);

                return Compile(spec, task["defaults"] as JsonArray ?? [], [new Exit(key, null)], inLoop);
            }

            var switchKey = AddStep(spec, id, new ImportStepSpec { Name = id, NodeType = WorkflowNodeType.Switch, Config = new JsonObject { ["cases"] = config }, SourceType = type, Status = ImportItemStatus.Converted }, entries);
            var exits = new List<Exit>();

            foreach (var (port, tasks) in branches)
                exits.AddRange(tasks.Count == 0 ? [new Exit(switchKey, port)] : Compile(spec, tasks, [new Exit(switchKey, port)], inLoop));

            exits.AddRange(task["defaults"] is JsonArray { Count: > 0 } defaults ? Compile(spec, defaults, [new Exit(switchKey, "default")], inLoop) : [new Exit(switchKey, "default")]);

            return exits;
        }

        private static string KestraTextLiteral(string text) => "'" + (text ?? string.Empty).Replace("\\", "\\\\").Replace("'", "\\'") + "'";

        private ImportStepSpec ForEach(ImportWorkflowSpec spec, JsonObject task, string id, string type, bool inLoop)
        {
            var problems = new List<string>();
            var values = task["values"] ?? task["value"];
            string items;

            if (values is JsonArray list)
            {
                items = $"{{{{ fromJson({KestraTextLiteral(list.ToJsonString())}) }}}}";
            }
            else if (values.Text() is { } text && text.Trim().StartsWith('['))
            {
                items = $"{{{{ fromJson({KestraTextLiteral(text.Trim())}) }}}}";
            }
            else if (values.Text() is { } expression && expression.Trim().StartsWith("{{", StringComparison.Ordinal) && expression.Trim().EndsWith("}}", StringComparison.Ordinal))
            {
                var code = KestraExpressions.Code(expression.Trim()[2..^2].Trim(), Scope(inLoop), problems);
                items = code == null ? null : $"{{{{ {code} }}}}";
            }
            else
            {
                items = null;
            }

            if (items == null)
                return ImportWorkflows.Placeholder(null, id, type, $"The values of the loop could not be converted. {string.Join(" ", problems)}");

            var childId = $"{_id}/{id}";
            var child = new ImportWorkflowSpec
            {
                OriginalId = childId,
                Name = ImportNames.DisplayName($"{_id} / {id}"),
                Description = $"One value of the loop '{id}' of the imported Kestra flow '{_id}'. Run by its ForEach step.",
                Tags = [$"imported:{context.SourceName}"],
                TimeZoneId = spec.TimeZoneId,
                IsActive = true,
            };

            var saved = _row;
            _row = 0;
            var savedKeys = _keys.ToList();
            _keys.Clear();

            Compile(child, task["tasks"] as JsonArray ?? [], [], inLoop: true);

            _row = saved;
            _keys.Clear();
            _keys.UnionWith(savedKeys);

            spec.Children.Add(child);

            var concurrency = task.Long("concurrencyLimit") ?? (ShortType(type) == "EachParallel" ? task.Long("concurrent") ?? 5 : 1);

            return new ImportStepSpec
            {
                Name = id,
                NodeType = WorkflowNodeType.ForEach,
                Config = new JsonObject { ["workflowRef"] = childId, ["items"] = items, ["concurrency"] = (int)Math.Clamp(concurrency == 0 ? 50 : concurrency, 1, 50) },
                Input = new JsonObject { ["value"] = "{{ item }}" },
                SourceType = type,
                Status = ImportItemStatus.Converted,
                Notes = [new ImportNote(ImportNoteLevel.Info, $"The loop body is the workflow '{child.Name}'; taskrun.value is input.value there.")],
            };
        }

        private List<Exit> Dag(ImportWorkflowSpec spec, JsonObject task, List<Exit> entries, bool inLoop)
        {
            var nodes = (task["tasks"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var exitsById = new Dictionary<string, List<Exit>>(StringComparer.Ordinal);
            var depended = new HashSet<string>(StringComparer.Ordinal);
            var pending = nodes.ToList();

            for (var guard = 0; pending.Count > 0 && guard < nodes.Count + 1; guard++)
            {
                foreach (var node in pending.ToList())
                {
                    var inner = node["task"] as JsonObject;
                    var innerId = inner?.Text("id");
                    var dependsOn = (node["dependsOn"] as JsonArray ?? []).Select(d => d.Text()).Where(d => d != null).ToList();

                    if (inner == null || innerId == null)
                    {
                        pending.Remove(node);
                        continue;
                    }

                    if (dependsOn.Any(d => !exitsById.ContainsKey(d)))
                        continue;

                    depended.UnionWith(dependsOn);

                    var from = dependsOn.Count == 0 ? entries : [.. dependsOn.SelectMany(d => exitsById[d])];

                    exitsById[innerId] = CompileTask(spec, inner, from, inLoop);
                    pending.Remove(node);
                }
            }

            if (pending.Count > 0)
                _item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "Some tasks of the Dag depend on tasks that do not exist or on each other; they are left out."));

            return [.. exitsById.Where(e => !depended.Contains(e.Key)).SelectMany(e => e.Value)];
        }

        private KestraScope Scope(bool inLoop) => new(_outputs, _variables, _flowId, _namespace, inLoop);

        private ImportStepSpec Leaf(ImportWorkflowSpec spec, JsonObject task, string id, string type, string shortType, bool inLoop)
        {
            var problems = new List<string>();
            var scope = Scope(inLoop);
            ImportStepSpec step;
            string kind = "other";

            switch (shortType)
            {
                case "Request" when type.Contains(".http.", StringComparison.Ordinal):
                    step = HttpStep(spec, task, id, type, scope, problems);
                    kind = "http";
                    break;

                case "Query" or "Queries" when type.Contains(".jdbc.", StringComparison.Ordinal):
                    step = SqlStep(spec, task, id, type, scope, problems);
                    kind = "sql";
                    break;

                case "Commands" or "Script" or "Bash" when type.Contains(".scripts.", StringComparison.Ordinal) || type.Contains("tasks.scripts", StringComparison.Ordinal):
                    step = ScriptStep(spec, task, id, type, shortType, problems);
                    kind = "command";
                    break;

                case "Log":
                    step = new ImportStepSpec { Name = id, NodeType = WorkflowNodeType.Delay, Config = new JsonObject { ["seconds"] = 0 }, SourceType = type, Status = ImportItemStatus.Converted, Notes = [new ImportNote(ImportNoteLevel.Info, "Log messages are not imported; the step does nothing.")] };
                    break;

                case "Sleep":
                    step = new ImportStepSpec { Name = id, NodeType = WorkflowNodeType.Delay, Config = new JsonObject { ["seconds"] = Seconds(task.Text("duration")) }, SourceType = type, Status = ImportItemStatus.Converted };
                    break;

                case "Pause":
                    var delay = task.Text("delay") ?? task.Text("pauseDuration") ?? task.Text("duration");

                    if (delay != null && task.Text("behavior") is null or "RESUME")
                    {
                        step = new ImportStepSpec { Name = id, NodeType = WorkflowNodeType.Delay, Config = new JsonObject { ["seconds"] = Seconds(delay) }, SourceType = type, Status = ImportItemStatus.Converted };
                    }
                    else
                    {
                        var eventName = ImportParsing.Shorten($"kestra.{_flowId}.{id}.resume", 100);
                        step = new ImportStepSpec
                        {
                            Name = id,
                            NodeType = WorkflowNodeType.WaitForEvent,
                            Config = new JsonObject { ["eventName"] = eventName },
                            SourceType = type,
                            Status = ImportItemStatus.NeedsAttention,
                            Notes = [new ImportNote(ImportNoteLevel.Attention, $"The flow paused until someone resumed it. It waits for the event '{eventName}' now; send it with POST /api/v1/workflows/events, or replace the step with an Approval.")],
                        };
                    }

                    break;

                case "Subflow" or "Flow" when task.Text("flowId") != null:
                    step = SubflowStep(task, id, type, scope, problems);
                    break;

                case var webhook when webhook.EndsWith("IncomingWebhook", StringComparison.Ordinal):
                    step = IncomingWebhookStep(spec, task, id, type, scope, problems);
                    kind = "http";
                    break;

                case "Fail":
                    step = ImportWorkflows.Placeholder(null, id, type, "Fail has no Milvaion node; let a step fail instead.");
                    break;

                default:
                    step = ImportWorkflows.Placeholder(null, id, type, $"The task type '{type}' has no Milvaion equivalent. Do the work in a job of a worker, or with an HTTP step.");
                    break;
            }

            foreach (var problem in problems.Distinct())
            {
                step.Notes.Add(new ImportNote(ImportNoteLevel.Attention, problem));
                step.Status = ImportItemStatus.NeedsAttention;
            }

            if (task["retry"] is JsonObject retry && step.NodeType == WorkflowNodeType.Task)
            {
                step.Policy = new WorkflowStepPolicy
                {
                    MaxAttempts = (int)Math.Clamp(retry.Long("maxAttempts") ?? retry.Long("maxAttempt") ?? 3, 1, 100),
                    Backoff = retry.Text("type") == "exponential" ? WorkflowBackoff.Exponential : WorkflowBackoff.Fixed,
                    BackoffSeconds = (int)Math.Clamp(Seconds(retry.Text("interval")), 0, 86400),
                };
            }

            if (task.Text("timeout") is { } timeout && step.NodeType == WorkflowNodeType.Task)
            {
                step.Policy ??= new WorkflowStepPolicy { MaxAttempts = 1 };
                step.Policy.TimeoutSeconds = (int)Math.Max(1, Seconds(timeout));
            }

            if (task.Bool("allowFailure"))
                step.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "The task was allowed to fail. Add an 'error' edge from it to the next step to do the same."));

            _outputs[id] = (step.Key ??= ImportNames.StepKey(id, _keys), kind);

            return step;
        }

        private static long Seconds(string duration) => CronConversion.TryParseGoDuration(duration, out var span) ? (long)span.TotalSeconds : 0;

        private ImportStepSpec HttpStep(ImportWorkflowSpec spec, JsonObject task, string id, string type, KestraScope scope, List<string> problems)
        {
            string[] nameParts = [_id, id];

            JsonNode T(JsonNode value) => KestraExpressions.Translate(value, scope, context.Secrets, _item.Key, problems);

            var data = new JsonObject
            {
                ["url"] = context.Secrets.ScrubUrl(T(task["uri"] ?? task["url"]).Text() ?? string.Empty, $"the address of '{id}'", _item.Key, nameParts),
                ["method"] = (task.Text("method") ?? "GET").ToUpperInvariant(),
                ["resultFormat"] = "Body",
            };

            if (T(task["headers"]) is JsonObject headers && headers.Count > 0)
            {
                context.Secrets.ScrubObject(headers, $"the headers of '{id}'", _item.Key, nameParts);
                data["headers"] = headers;
            }

            if (task["body"] is JsonNode body)
            {
                var text = T(body).Text();
                var contentType = task.Text("contentType") ?? "application/json";
                JsonNode content = text;
                var bodyType = "Text";

                if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) && text != null && ImportParsing.LooksLikeJson(text))
                {
                    try
                    {
                        content = JsonNode.Parse(text);
                        bodyType = "Json";
                        context.Secrets.ScrubObject(content, $"the body of '{id}'", _item.Key, nameParts);
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        problems.Add("The JSON body has expressions outside of quoted strings; it is sent as text.");
                    }
                }

                data["body"] = new JsonObject { ["type"] = bodyType, ["content"] = content, ["contentTypeOverride"] = bodyType == "Text" ? contentType : null };
            }
            else if (T(task["formData"]) is JsonObject form)
            {
                context.Secrets.ScrubObject(form, $"the form of '{id}'", _item.Key, nameParts);
                data["body"] = new JsonObject { ["type"] = "FormUrlEncoded", ["formData"] = form };
            }

            var auth = task["options"]?["auth"] as JsonObject ?? task["auth"] as JsonObject;
            var user = auth?.Text("username") ?? task.Text("basicAuthUser");
            var password = auth?["password"] ?? task["basicAuthPassword"];

            if (user != null)
            {
                data["authentication"] = new JsonObject
                {
                    ["type"] = "Basic",
                    ["credential"] = T(JsonValue.Create(user)).Text(),
                    ["secret"] = Credential(T(password).Text(), $"the password of '{id}'", nameParts),
                };
            }
            else if (auth?.Text("token") is { } token)
            {
                data["authentication"] = new JsonObject { ["type"] = "Bearer", ["credential"] = Credential(T(JsonValue.Create(token)).Text(), $"the token of '{id}'", nameParts) };
            }

            if (task["options"]?.Text("readTimeout") is { } readTimeout)
                data["timeoutSeconds"] = Math.Max(1, Seconds(readTimeout));

            return Task(spec, id, type, data, context.Workers.Http, CommandMapping.HttpJobName, "HTTP");
        }

        private string Credential(string value, string foundIn, string[] nameParts)
            => value == null || value.Contains("{{secret:", StringComparison.Ordinal) ? value : context.Secrets.Replace(value, foundIn, _item.Key, [.. nameParts, "password"]);

        private ImportStepSpec IncomingWebhookStep(ImportWorkflowSpec spec, JsonObject task, string id, string type, KestraScope scope, List<string> problems)
        {
            var url = KestraExpressions.Translate(task["url"], scope, context.Secrets, _item.Key, problems).Text() ?? string.Empty;

            // The address of an incoming webhook is its credential.
            if (!url.Contains("{{secret:", StringComparison.Ordinal) && url.Length > 0)
                url = context.Secrets.Replace(url, $"the webhook address of '{id}'", _item.Key, [_id, id, "webhook-url"]);

            var payload = KestraExpressions.Translate(task["payload"], scope, context.Secrets, _item.Key, problems);
            JsonNode content = payload;

            if (payload.Text() is { } text && ImportParsing.LooksLikeJson(text))
            {
                try
                {
                    content = JsonNode.Parse(text);
                }
                catch (System.Text.Json.JsonException)
                {
                    problems.Add("The payload has expressions outside of quoted strings; it is sent as text.");
                }
            }

            var data = new JsonObject
            {
                ["url"] = url,
                ["method"] = "POST",
                ["body"] = new JsonObject { ["type"] = content is JsonObject or JsonArray ? "Json" : "Text", ["content"] = content?.DeepClone() },
            };

            return Task(spec, id, type, data, context.Workers.Http, CommandMapping.HttpJobName, "Webhook");
        }

        private ImportStepSpec SqlStep(ImportWorkflowSpec spec, JsonObject task, string id, string type, KestraScope scope, List<string> problems)
            => Task(spec, id, type, SqlJobData(task, type, scope, problems), context.Workers.Sql, CommandMapping.SqlJobName, "SQL");

        /// <summary>
        /// The data of a SQL worker job for a Kestra JDBC task or trigger.
        /// </summary>
        private JsonObject SqlJobData(JsonObject task, string type, KestraScope scope, List<string> problems)
        {
            var database = type.Split('.').SkipWhile(p => p != "jdbc").Skip(1).FirstOrDefault() ?? "sql";
            var provider = database switch
            {
                "postgresql" => "PostgreSql",
                "sqlserver" => "SqlServer",
                "mysql" or "mariadb" => "MySql",
                _ => null
            };

            if (provider == null)
                problems.Add($"The SQL worker supports PostgreSQL, SQL Server and MySQL; this task used {database}.");

            var url = KestraExpressions.Translate(task["url"], scope, context.Secrets, _item.Key, problems).Text() ?? string.Empty;
            var connectionName = CommandMapping.CommandName(_namespace, Host(url) ?? database);

            if (!context.SqlConnections.ContainsKey(connectionName))
            {
                var user = task.Text("username");
                var password = task.Text("password") is { } p
                    ? p.Contains("secret(", StringComparison.Ordinal) ? "<from the Kestra secret>" : "<password>"
                    : null;

                // The worker's configuration is written by people; the password is never copied into it.
                context.SqlConnections[connectionName] = (provider ?? database, $"{ImportParsing.Shorten(StripCredentials(url), 300)}{(user != null ? $";Username={user}" : string.Empty)}{(password != null ? $";Password={password}" : string.Empty)}");
            }

            problems.Add($"Add the connection '{connectionName}' to the SQL worker's configuration (sql-connections.json in the download) with its password.");

            var sql = KestraExpressions.Translate(task["sql"], scope, context.Secrets, _item.Key, problems).Text() ?? string.Empty;

            if (sql.Contains("{{", StringComparison.Ordinal))
                problems.Add("The query has expressions in its text. Use parameters (@name) instead, so values cannot change the query.");

            var fetch = task.Text("fetchType") ?? (task.Bool("fetchOne") ? "FETCH_ONE" : task.Bool("fetch") ? "FETCH" : "NONE");
            var data = new JsonObject
            {
                ["connectionName"] = connectionName,
                ["query"] = sql,
                ["queryType"] = fetch is "NONE" ? "NonQuery" : "Reader",
            };

            if (fetch == "FETCH_ONE")
                data["maxRows"] = 1;

            if (fetch == "STORE")
                problems.Add("The query stored its rows in a file; the SQL worker returns them in the result.");

            if (task.Text("timeout") is { } timeout)
                data["timeoutSeconds"] = Math.Max(1, Seconds(timeout));

            return data;
        }

        private static string Host(string jdbcUrl)
        {
            var url = jdbcUrl.StartsWith("jdbc:", StringComparison.Ordinal) ? jdbcUrl[5..] : jdbcUrl;

            return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{uri.Host}{uri.AbsolutePath.Replace('/', '-')}" : null;
        }

        private static string StripCredentials(string url) => System.Text.RegularExpressions.Regex.Replace(url, @"(?i)(password|pwd)=[^;&]*", "$1=<password>");

        private ImportStepSpec ScriptStep(ImportWorkflowSpec spec, JsonObject task, string id, string type, string shortType, List<string> problems)
        {
            var scope = Scope(false);
            var environment = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var (envName, envValue) in task["env"] as JsonObject ?? [])
            {
                var translated = KestraExpressions.Translate(envValue, scope, context.Secrets, _item.Key, problems).Text() ?? string.Empty;

                if (translated.Contains("{{", StringComparison.Ordinal) && !translated.StartsWith("{{secret:", StringComparison.Ordinal))
                    problems.Add($"The environment variable {envName} has an expression; a command's environment is fixed in the worker's configuration.");

                environment[envName] = translated;
            }

            var language = type.Split('.').SkipWhile(p => p != "scripts").Skip(1).FirstOrDefault() ?? "shell";
            var name = CommandMapping.CommandName("kestra", _namespace, _flowId, id);
            CommandJob mapped;

            if (shortType == "Script")
            {
                var script = task.Text("script") ?? string.Empty;
                var interpreter = language switch
                {
                    "python" => ["python3", "-c"],
                    "node" => ["node", "-e"],
                    "shell" => ["/bin/sh", "-c"],
                    "powershell" => ["pwsh", "-Command"],
                    _ => (string[])null
                };

                if (interpreter == null)
                    return ImportWorkflows.Placeholder(null, id, type, $"{language} scripts cannot be imported; run the script from the Command worker with its interpreter.");

                if (script.Contains("{{", StringComparison.Ordinal))
                    problems.Add("The script has expressions; a Command worker command is fixed. Pass the values as parameters and read $MILVAION_PARAM_….");

                mapped = CommandMapping.Exec(name, [interpreter[0], interpreter[1], script], environment, null, $"From the Kestra task {_id}/{id}.", context.Secrets, _item.Key, [_id, id]);
            }
            else
            {
                var commands = (task["commands"] as JsonArray ?? []).Select(c => c.Text() ?? string.Empty).ToList();

                if (commands.Any(c => c.Contains("{{", StringComparison.Ordinal)))
                    problems.Add("The commands have expressions; a Command worker command is fixed. Pass the values as parameters and read $MILVAION_PARAM_….");

                var line = string.Join(" && ", commands);

                if (language is "python" or "node")
                    problems.Add($"The commands ran in a {language} environment; install it on the Command worker.");

                mapped = CommandMapping.Shell(name, line, environment, $"From the Kestra task {_id}/{id}.", context.Secrets, _item.Key, [_id, id]);
            }

            context.Commands.Add(mapped);
            problems.Add($"Add the command '{name}' to the Command worker's configuration (commands.json in the download).");

            if (task["containerImage"] != null || task["docker"] != null || task["taskRunner"] != null)
                problems.Add("The task ran in a container. The Command worker runs it on its own machine: build its image with what the task needs.");

            if (task["inputFiles"] != null || task["outputFiles"] != null)
                problems.Add("Input and output files are not imported; pass data through step results.");

            return Task(spec, id, type, mapped.JobData, context.Workers.Command, CommandMapping.CommandJobName, "Command");
        }

        private ImportStepSpec SubflowStep(JsonObject task, string id, string type, KestraScope scope, List<string> problems)
        {
            var target = $"{task.Text("namespace") ?? _namespace}.{task.Text("flowId")}";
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
                return ImportWorkflows.Placeholder(null, id, type, $"The flow '{target}' it runs is not in this import. Import it too, then pick it in this step.");
            }

            var step = new ImportStepSpec { Name = id, NodeType = WorkflowNodeType.SubWorkflow, Config = config, SourceType = type, Status = ImportItemStatus.Converted };

            if (task["inputs"] is JsonObject inputs)
                step.Input = KestraExpressions.Translate(inputs, scope, context.Secrets, _item.Key, problems);

            if (task.Bool("wait", true) == false)
                step.Notes.Add(new ImportNote(ImportNoteLevel.Info, "Kestra did not wait for the subflow; Milvaion waits for its run to end."));

            return step;
        }

        private ImportStepSpec Task(ImportWorkflowSpec spec, string id, string type, JsonObject data, string workerId, string jobName, string what)
        {
            var (fixedData, input) = ImportWorkflows.SplitExpressions(data);
            var job = context.NewJob($"{_id}/{id}", $"{_id} / {id}");

            job.Description = $"{what} step of the imported Kestra flow '{_id}'.";
            job.StepOnly = true;
            job.WorkerId = workerId ?? jobName switch
            {
                CommandMapping.HttpJobName => "http-worker",
                CommandMapping.CommandJobName => "command-worker",
                _ => "sql-worker"
            };
            job.JobName = jobName;
            job.JobData = fixedData;

            spec.Jobs.Add(job);

            var step = new ImportStepSpec
            {
                Name = id,
                NodeType = WorkflowNodeType.Task,
                JobRef = job.Ref,
                Input = input,
                SourceType = type,
                Status = ImportItemStatus.Converted,
            };

            if (workerId == null)
            {
                step.Status = ImportItemStatus.NeedsAttention;
                step.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"No worker that runs {jobName} is registered. The job is assigned to '{job.WorkerId}'; start that worker or pick another one."));
            }

            return step;
        }

        #endregion
    }
}
