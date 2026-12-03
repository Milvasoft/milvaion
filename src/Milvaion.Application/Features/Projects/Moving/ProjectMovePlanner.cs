using Milvasoft.Core.Abstractions.Localization;
using Milvaion.Ai;
using Milvaion.Application.Connectors;
using Milvaion.Application.Dtos.ProjectDtos;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Workflows;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Projects.Moving;

/// <summary>
/// A job as the planner sees it.
/// </summary>
public sealed record ProjectMoveJob(Guid Id, string Name, string JobData, string JobNameInWorker, string WorkerId, IReadOnlyList<Guid> CalendarIds, int ActiveOccurrences, long Occurrences);

/// <summary>
/// A workflow as the planner sees it.
/// </summary>
public sealed record ProjectMoveWorkflow(Guid Id, string Name, WorkflowDefinition Definition, WorkflowDefinition DraftDefinition, int ActiveRuns, long Runs);

/// <summary>
/// A connector connection as the planner sees it.
/// </summary>
public sealed record ProjectMoveConnection(string Name, string ConnectorKey, IReadOnlyCollection<string> SecretNames);

/// <summary>
/// Everything the planner needs to know about the two projects, loaded in one go.
/// </summary>
public sealed class ProjectMoveSnapshot
{
    /// <summary>Name of the source, or null when it does not exist.</summary>
    public string SourceName { get; init; }

    /// <summary>Name of the target, or null when it does not exist.</summary>
    public string TargetName { get; init; }

    /// <summary>True when the source is archived.</summary>
    public bool SourceArchived { get; init; }

    /// <summary>True when the target is archived.</summary>
    public bool TargetArchived { get; init; }

    /// <summary>Every job of the source.</summary>
    public IReadOnlyList<ProjectMoveJob> SourceJobs { get; init; } = [];

    /// <summary>Every workflow of the source.</summary>
    public IReadOnlyList<ProjectMoveWorkflow> SourceWorkflows { get; init; } = [];

    /// <summary>Secret names of the source.</summary>
    public IReadOnlySet<string> SourceSecrets { get; init; } = new HashSet<string>();

    /// <summary>Secret names of the target.</summary>
    public IReadOnlySet<string> TargetSecrets { get; init; } = new HashSet<string>();

    /// <summary>AI connections of the source: name and the secret that holds the key.</summary>
    public IReadOnlyDictionary<string, string> SourceAiConnections { get; init; } = new Dictionary<string, string>();

    /// <summary>AI connection names of the target.</summary>
    public IReadOnlySet<string> TargetAiConnections { get; init; } = new HashSet<string>();

    /// <summary>Connector connections of the source by name.</summary>
    public IReadOnlyDictionary<string, ProjectMoveConnection> SourceConnections { get; init; } = new Dictionary<string, ProjectMoveConnection>();

    /// <summary>Connector connection names of the target.</summary>
    public IReadOnlySet<string> TargetConnections { get; init; } = new HashSet<string>();

    /// <summary>Keys of the connectors imported into the source.</summary>
    public IReadOnlySet<string> SourceConnectorKeys { get; init; } = new HashSet<string>();

    /// <summary>Keys of the connectors imported into the target.</summary>
    public IReadOnlySet<string> TargetConnectorKeys { get; init; } = new HashSet<string>();

    /// <summary>Calendars of the source by id.</summary>
    public IReadOnlyDictionary<Guid, string> SourceCalendars { get; init; } = new Dictionary<Guid, string>();

    /// <summary>Calendar names of the target.</summary>
    public IReadOnlySet<string> TargetCalendars { get; init; } = new HashSet<string>();

    /// <summary>Names of the notification channels usable in the target: its own and the global ones.</summary>
    public IReadOnlySet<string> TargetChannels { get; init; } = new HashSet<string>();

    /// <summary>The project of every worker that connects through the worker gateway, by worker id in lower case.</summary>
    public IReadOnlyDictionary<string, int> GatewayProjects { get; init; } = new Dictionary<string, int>();

    /// <summary>Ids of the workers that are registered, in lower case.</summary>
    public IReadOnlySet<string> RegisteredWorkers { get; init; } = new HashSet<string>();
}

/// <summary>
/// Works out what moving jobs and workflows to another project takes, and what stops it. Pure, so it can be tested
/// without a database; the caller loads a <see cref="ProjectMoveSnapshot"/> and carries the plan out.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A workflow takes the jobs its steps run and the workflows it runs (SubWorkflow, ForEach, Agent tools) along,
/// recursively, in its published definition and its draft.</item>
/// <item>A job or workflow that moves must not be used by a workflow that stays: that workflow would point at nothing.</item>
/// <item>Secrets, AI connections, connector connections, imported connectors and calendars are referred to by name.
/// The target must have one of the same name, or it is copied when asked for. A notification channel cannot be copied.</item>
/// <item>A job with a queued or running execution, or a workflow with an active run, cannot move.</item>
/// </list>
/// </remarks>
public static class ProjectMovePlanner
{
    private static readonly StringComparer _names = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// The plan for <paramref name="request"/>.
    /// </summary>
    public static ProjectMovePlanDto Plan(ProjectMoveRequest request, ProjectMoveSnapshot snapshot, IMilvaLocalizer localizer = null)
    {
        var plan = new ProjectMovePlanDto { SourceProjectId = request.SourceProjectId, TargetProjectId = request.TargetProjectId };

        if (!CheckProjects(request, snapshot, plan))
            return plan;

        var jobs = snapshot.SourceJobs.ToDictionary(j => j.Id);
        var workflows = snapshot.SourceWorkflows.ToDictionary(w => w.Id);

        var movingJobs = new Dictionary<Guid, string>();
        var movingWorkflows = new Dictionary<Guid, string>();

        foreach (var id in (request.JobIds ?? []).Distinct())
        {
            if (jobs.ContainsKey(id))
                movingJobs[id] = null;
            else
                plan.Blockers.Add(new() { Kind = ProjectMoveResourceKind.Job, Name = id.ToString(), Message = "This job is not in the source project." });
        }

        var queue = new Queue<Guid>();

        foreach (var id in (request.WorkflowIds ?? []).Distinct())
        {
            if (workflows.ContainsKey(id))
            {
                movingWorkflows[id] = null;
                queue.Enqueue(id);
            }
            else
                plan.Blockers.Add(new() { Kind = ProjectMoveResourceKind.Workflow, Name = id.ToString(), Message = "This workflow is not in the source project." });
        }

        // Everything a moving workflow runs moves with it.
        while (queue.Count > 0)
        {
            var workflow = workflows[queue.Dequeue()];
            var references = References(workflow);

            foreach (var jobId in references.Jobs)
            {
                if (!jobs.ContainsKey(jobId))
                {
                    plan.Warnings.Add($"Workflow '{workflow.Name}' refers to a job ({jobId}) that is not in the source project; the reference stays as it is.");
                    continue;
                }

                movingJobs.TryAdd(jobId, $"used by workflow '{workflow.Name}'");
            }

            foreach (var workflowId in references.Workflows)
            {
                if (!workflows.ContainsKey(workflowId))
                {
                    plan.Warnings.Add($"Workflow '{workflow.Name}' runs a workflow ({workflowId}) that is not in the source project; the reference stays as it is.");
                    continue;
                }

                if (movingWorkflows.TryAdd(workflowId, $"run by workflow '{workflow.Name}'"))
                    queue.Enqueue(workflowId);
            }
        }

        plan.Jobs = [.. movingJobs.Select(m => new ProjectMoveItemDto { Id = m.Key, Name = jobs[m.Key].Name, Reason = m.Value }).OrderBy(i => i.Reason != null).ThenBy(i => i.Name, _names)];
        plan.Workflows = [.. movingWorkflows.Select(m => new ProjectMoveItemDto { Id = m.Key, Name = workflows[m.Key].Name, Reason = m.Value }).OrderBy(i => i.Reason != null).ThenBy(i => i.Name, _names)];

        CheckWorkflowsThatStay(snapshot, movingJobs, movingWorkflows, jobs, workflows, plan);
        CheckActivity(movingJobs.Keys.Select(id => jobs[id]), movingWorkflows.Keys.Select(id => workflows[id]), plan);
        CollectDependencies(request, snapshot, movingJobs.Keys.Select(id => jobs[id]).ToList(), movingWorkflows.Keys.Select(id => workflows[id]).ToList(), plan);

        plan.Occurrences = movingJobs.Keys.Sum(id => jobs[id].Occurrences);
        plan.WorkflowRuns = movingWorkflows.Keys.Sum(id => workflows[id].Runs);

        AddWorkerWarnings(request, snapshot, movingJobs.Keys.Select(id => jobs[id]).ToList(), plan, localizer);

        if (plan.Jobs.Count == 0 && plan.Workflows.Count == 0 && plan.Blockers.Count == 0)
            plan.Blockers.Add(new() { Kind = ProjectMoveResourceKind.Job, Name = null, Message = "Choose at least one job or workflow to move." });

        return plan;
    }

    /// <summary>
    /// Warns about moved jobs that no worker of the target serves: a gateway worker takes the jobs of its key's project
    /// only, so after the move they would wait in the queue.
    /// </summary>
    private static void AddWorkerWarnings(ProjectMoveRequest request, ProjectMoveSnapshot snapshot, List<ProjectMoveJob> jobs, ProjectMovePlanDto plan, IMilvaLocalizer localizer)
    {
        var byWorker = jobs.Where(j => !string.IsNullOrWhiteSpace(j.WorkerId))
                           .GroupBy(j => j.WorkerId, _names)
                           .OrderBy(g => g.Key, _names);

        var broker = new List<string>();

        foreach (var group in byWorker)
        {
            var workerId = group.Key;
            var registered = snapshot.RegisteredWorkers.Contains(workerId.ToLowerInvariant());
            var gatewayProject = WorkerProjects.ProjectOf(snapshot.GatewayProjects, workerId);
            var names = string.Join(", ", group.Select(j => $"'{j.Name}'"));

            if (gatewayProject is { } projectId && registered && projectId != request.TargetProjectId)
                plan.Warnings.Add(Text(localizer, MessageKey.ProjectMoveWorkerOfAnotherProject, snapshot.TargetName, workerId, names));
            else if (!registered)
                plan.Warnings.Add(Text(localizer, MessageKey.ProjectMoveWorkerNotRegistered, workerId, names));
            else if (gatewayProject is null)
                broker.Add(workerId);
        }

        if (broker.Count > 0)
            plan.Warnings.Add(Text(localizer, MessageKey.ProjectMoveWorkersOnBroker, string.Join(", ", broker), snapshot.TargetName));
    }

    /// <summary>
    /// The English texts of the worker warnings, used when there is no localizer (tests, tools). With one, the
    /// warning is in the language of the request, from the SharedResource files.
    /// </summary>
    private static readonly Dictionary<string, string> _englishWorkerWarnings = new()
    {
        [MessageKey.ProjectMoveWorkerOfAnotherProject] = "No worker in '{0}' serves {1}, which {2} run on: it connects through the worker gateway with a key of another project, and receives that project's jobs only. After the move these jobs wait in the queue until a worker serves them in '{0}': create an API key with WorkerGateway.Connect there and run a worker with it, under a new worker id.",
        [MessageKey.ProjectMoveWorkerNotRegistered] = "No worker is registered as {0}, which {1} run on.",
        [MessageKey.ProjectMoveWorkersOnBroker] = "{0} take their jobs from the message broker and keep receiving the moved jobs in '{1}'.",
    };

    private static string Text(IMilvaLocalizer localizer, string key, params object[] args)
    {
        var localized = localizer?[key, args];

        return localized?.ResourceFound == true ? localized.ToString() : string.Format(System.Globalization.CultureInfo.InvariantCulture, _englishWorkerWarnings[key], args);
    }

    private static bool CheckProjects(ProjectMoveRequest request, ProjectMoveSnapshot snapshot, ProjectMovePlanDto plan)
    {
        string problem = null;

        if (snapshot.SourceName is null)
            problem = "The source project does not exist.";
        else if (snapshot.TargetName is null)
            problem = "The target project does not exist.";
        else if (request.SourceProjectId == request.TargetProjectId)
            problem = "The source and the target are the same project.";
        else if (snapshot.SourceArchived)
            problem = $"Project '{snapshot.SourceName}' is archived. Restore it before moving anything out of it.";
        else if (snapshot.TargetArchived)
            problem = $"Project '{snapshot.TargetName}' is archived. Restore it before moving anything into it.";

        if (problem is null)
            return true;

        plan.Blockers.Add(new() { Kind = ProjectMoveResourceKind.Job, Message = problem });

        return false;
    }

    private static void CheckWorkflowsThatStay(ProjectMoveSnapshot snapshot,
                                               Dictionary<Guid, string> movingJobs,
                                               Dictionary<Guid, string> movingWorkflows,
                                               Dictionary<Guid, ProjectMoveJob> jobs,
                                               Dictionary<Guid, ProjectMoveWorkflow> workflows,
                                               ProjectMovePlanDto plan)
    {
        foreach (var staying in snapshot.SourceWorkflows.Where(w => !movingWorkflows.ContainsKey(w.Id)))
        {
            var references = References(staying);

            foreach (var jobId in references.Jobs.Where(movingJobs.ContainsKey))
                plan.Blockers.Add(new()
                {
                    Kind = ProjectMoveResourceKind.Job,
                    Name = jobs[jobId].Name,
                    Message = $"Workflow '{staying.Name}' stays in '{snapshot.SourceName}' and uses this job. Move the workflow as well, or change it first."
                });

            foreach (var workflowId in references.Workflows.Where(movingWorkflows.ContainsKey))
                plan.Blockers.Add(new()
                {
                    Kind = ProjectMoveResourceKind.Workflow,
                    Name = workflows[workflowId].Name,
                    Message = $"Workflow '{staying.Name}' stays in '{snapshot.SourceName}' and runs this workflow. Move it as well, or change it first."
                });
        }
    }

    private static void CheckActivity(IEnumerable<ProjectMoveJob> jobs, IEnumerable<ProjectMoveWorkflow> workflows, ProjectMovePlanDto plan)
    {
        foreach (var job in jobs.Where(j => j.ActiveOccurrences > 0))
            plan.Blockers.Add(new() { Kind = ProjectMoveResourceKind.Job, Name = job.Name, Message = $"{job.ActiveOccurrences} execution(s) of this job are queued or running. Wait for them to finish or cancel them." });

        foreach (var workflow in workflows.Where(w => w.ActiveRuns > 0))
            plan.Blockers.Add(new() { Kind = ProjectMoveResourceKind.Workflow, Name = workflow.Name, Message = $"{workflow.ActiveRuns} run(s) of this workflow are active. Wait for them to finish or cancel them." });
    }

    private static void CollectDependencies(ProjectMoveRequest request, ProjectMoveSnapshot snapshot, List<ProjectMoveJob> jobs, List<ProjectMoveWorkflow> workflows, ProjectMovePlanDto plan)
    {
        var dependencies = new Dictionary<(ProjectMoveResourceKind, string), ProjectMoveDependencyDto>();

        void Use(ProjectMoveResourceKind kind, string name, string user, ProjectMoveDependencyStatus status)
        {
            if (!dependencies.TryGetValue((kind, name.ToLowerInvariant()), out var dependency))
                dependencies[(kind, name.ToLowerInvariant())] = dependency = new ProjectMoveDependencyDto { Kind = kind, Name = name, Status = status };

            if (!dependency.UsedBy.Contains(user, _names))
                dependency.UsedBy.Add(user);
        }

        ProjectMoveDependencyStatus Status(bool inTarget, bool copyable) => inTarget
            ? ProjectMoveDependencyStatus.InTarget
            : copyable && request.CopyMissingDependencies ? ProjectMoveDependencyStatus.Copy : ProjectMoveDependencyStatus.Missing;

        void UseSecret(string name, string user)
        {
            // Only names of the source's own secrets: other references go to instance-wide providers (environment, Vault)
            // and work the same in every project.
            if (snapshot.SourceSecrets.Contains(name))
                Use(ProjectMoveResourceKind.Secret, name, user, Status(snapshot.TargetSecrets.Contains(name), copyable: true));
        }

        void UseSecretsIn(string text, string user)
        {
            foreach (var reference in SecretReferences.Find(text))
            {
                // {{secret:name}} or {{secret:provider:name}}.
                UseSecret(reference, user);

                var separator = reference.IndexOf(':');

                if (separator > 0)
                    UseSecret(reference[(separator + 1)..], user);
            }
        }

        void UseAiConnection(string name, string user)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;

            var status = Status(snapshot.TargetAiConnections.Contains(name), copyable: snapshot.SourceAiConnections.ContainsKey(name));

            Use(ProjectMoveResourceKind.AiConnection, name, user, status);

            // A copied connection needs its key in the target as well.
            if (status == ProjectMoveDependencyStatus.Copy && snapshot.SourceAiConnections.TryGetValue(name, out var secret) && !string.IsNullOrWhiteSpace(secret))
                UseSecret(secret, $"AI connection '{name}'");
        }

        void UseConnection(string name, string user)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;

            snapshot.SourceConnections.TryGetValue(name, out var connection);

            var status = Status(snapshot.TargetConnections.Contains(name), copyable: connection is not null);

            Use(ProjectMoveResourceKind.ConnectorConnection, name, user, status);

            if (status != ProjectMoveDependencyStatus.Copy || connection is null)
                return;

            foreach (var secret in connection.SecretNames.Where(s => !string.IsNullOrWhiteSpace(s)))
                UseSecret(secret, $"connector connection '{name}'");

            if (snapshot.SourceConnectorKeys.Contains(connection.ConnectorKey))
                Use(ProjectMoveResourceKind.Connector, connection.ConnectorKey, $"connector connection '{name}'", Status(snapshot.TargetConnectorKeys.Contains(connection.ConnectorKey), copyable: true));
            else if (!snapshot.TargetConnectorKeys.Contains(connection.ConnectorKey))
                Use(ProjectMoveResourceKind.Connector, connection.ConnectorKey, $"connector connection '{name}'", ProjectMoveDependencyStatus.Global);
        }

        foreach (var job in jobs)
        {
            var user = $"job '{job.Name}'";

            UseSecretsIn(job.JobData, user);

            if (job.JobNameInWorker == AiJobConnection.JobName)
                UseAiConnection(ReadAiConnectionName(job.JobData), user);

            if (job.JobNameInWorker == ConnectorJobData.JobName && ConnectorJobData.Parse(job.JobData) is { } connector)
                UseConnection(connector.Connection, user);

            foreach (var calendarId in job.CalendarIds ?? [])
            {
                if (snapshot.SourceCalendars.TryGetValue(calendarId, out var calendar))
                    Use(ProjectMoveResourceKind.Calendar, calendar, user, Status(snapshot.TargetCalendars.Contains(calendar), copyable: true));
            }
        }

        foreach (var workflow in workflows)
        {
            var user = $"workflow '{workflow.Name}'";

            foreach (var step in Steps(workflow))
            {
                UseSecretsIn(step.Input?.ToJsonString(), user);
                UseSecretsIn(step.Config?.ToJsonString(), user);
                UseSecretsIn(step.JobDataOverride, user);
                UseSecretsIn(step.DataMappings, user);

                if (step.NodeType == WorkflowNodeType.Agent && WorkflowAgents.TryReadConfig(step.Config) is { } agent)
                    UseAiConnection(agent.Connection, user);

                if (step.NodeType == WorkflowNodeType.Approval)
                {
                    foreach (var channel in ReadNames(step.Config?["channels"]))
                    {
                        Use(ProjectMoveResourceKind.NotificationChannel, channel, user, snapshot.TargetChannels.Contains(channel)
                            ? ProjectMoveDependencyStatus.InTarget
                            : ProjectMoveDependencyStatus.Missing);
                    }
                }
            }
        }

        plan.Dependencies = [.. dependencies.Values.OrderBy(d => d.Kind).ThenBy(d => d.Name, _names)];

        foreach (var missing in plan.Dependencies.Where(d => d.Status == ProjectMoveDependencyStatus.Missing))
        {
            var copyHint = missing.Kind == ProjectMoveResourceKind.NotificationChannel ? "Create a channel of that name in the target, or use a global one." : "Create one of that name in the target, or let the move copy it.";

            plan.Blockers.Add(new() { Kind = missing.Kind, Name = missing.Name, Message = $"'{snapshot.TargetName}' has no {Describe(missing.Kind)} named '{missing.Name}', which {string.Join(", ", missing.UsedBy)} use(s). {copyHint}" });
        }

        foreach (var shared in plan.Dependencies.Where(d => d.Status == ProjectMoveDependencyStatus.InTarget && d.Kind != ProjectMoveResourceKind.NotificationChannel))
            plan.Warnings.Add($"'{snapshot.TargetName}' already has a {Describe(shared.Kind)} named '{shared.Name}'. After the move the moved resources use that one, not the one in '{snapshot.SourceName}'.");
    }

    /// <summary>
    /// The jobs and workflows a workflow runs, in its published definition and its draft.
    /// </summary>
    public static (HashSet<Guid> Jobs, HashSet<Guid> Workflows) References(ProjectMoveWorkflow workflow)
    {
        var jobs = new HashSet<Guid>();
        var workflows = new HashSet<Guid>();

        foreach (var step in Steps(workflow))
        {
            if (step.JobId is { } jobId && jobId != Guid.Empty)
                jobs.Add(jobId);

            switch (step.NodeType)
            {
                case WorkflowNodeType.SubWorkflow or WorkflowNodeType.ForEach:
                    if (Guid.TryParse(ReadText(step.Config?["workflowId"]), out var workflowId) && workflowId != Guid.Empty)
                        workflows.Add(workflowId);

                    break;

                case WorkflowNodeType.Agent when WorkflowAgents.TryReadConfig(step.Config) is { } agent:
                    foreach (var tool in agent.Tools ?? [])
                    {
                        if (tool.Id is not { } id || id == Guid.Empty)
                            continue;

                        if (tool.Kind == AgentToolKind.Job)
                            jobs.Add(id);
                        else if (tool.Kind == AgentToolKind.Workflow)
                            workflows.Add(id);
                    }

                    break;
            }
        }

        workflows.Remove(workflow.Id);

        return (jobs, workflows);
    }

    private static IEnumerable<WorkflowStepDefinition> Steps(ProjectMoveWorkflow workflow)
        => (workflow.Definition?.Steps ?? []).Concat(workflow.DraftDefinition?.Steps ?? []);

    private static string ReadAiConnectionName(string jobData)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(jobData) || JsonNode.Parse(jobData) is not JsonObject data)
                return null;

            return ReadText(data.FirstOrDefault(p => p.Key.Equals(AiJobConnection.NameProperty, StringComparison.OrdinalIgnoreCase)).Value);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> ReadNames(JsonNode node)
        => node is JsonArray array ? array.Select(ReadText).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()) : [];

    private static string ReadText(JsonNode node)
        => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string Describe(ProjectMoveResourceKind kind) => kind switch
    {
        ProjectMoveResourceKind.Secret => "secret",
        ProjectMoveResourceKind.AiConnection => "AI connection",
        ProjectMoveResourceKind.ConnectorConnection => "connector connection",
        ProjectMoveResourceKind.Connector => "connector",
        ProjectMoveResourceKind.Calendar => "calendar",
        ProjectMoveResourceKind.NotificationChannel => "notification channel",
        _ => kind.ToString().ToLowerInvariant()
    };
}
