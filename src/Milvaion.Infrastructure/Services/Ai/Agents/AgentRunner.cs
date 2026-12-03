using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Milvaion.Ai;
using Milvaion.Application.Features.Ai;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Features.Ai.Assistant;
using Milvaion.Application.Features.Ai.Usage;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Workflows;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Ai.Agents;

/// <inheritdoc cref="IAgentRunner"/>
public class AgentRunner(IServiceScopeFactory scopeFactory, IAiConnectionClient client, IAgentWork work, IAgentMcp mcp, IOptions<AgentOptions> options) : IAgentRunner
{
    private const string _anyArguments = """{"type":"object"}""";

    private readonly AgentOptions _options = options.Value;

    /// <inheritdoc/>
    public async IAsyncEnumerable<AgentUpdate> RunAsync(AgentRun run, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var state = new State(run);

        if (await PrepareAsync(state, cancellationToken) is { } refused)
        {
            yield return new AgentUpdate(null, refused);
            yield break;
        }

        while (true)
        {
            if (state.LastModel is { } model)
            {
                if (OutcomeOf(model) is { } ended)
                {
                    yield return new AgentUpdate(null, ended);
                    yield break;
                }

                for (var position = 0; position < model.ToolCalls.Count; position++)
                {
                    var call = state.CallOf(model.Index, position);

                    if (call == null)
                        yield return state.Put(call = Accept(state, model, position));

                    if (call.Status == AgentIterationStatus.AwaitingApproval && Decide(state, call) is { } decided)
                        yield return state.Put(call = decided);

                    // Every state of a call is stored before the call goes on.
                    while (call.Status is AgentIterationStatus.Running or AgentIterationStatus.Waiting && await AdvanceAsync(state, call, cancellationToken) is { } next)
                        yield return state.Put(call = next);
                }

                var calls = state.CallsOf(model.Index).ToList();
                var approvals = calls.Where(c => c.Status == AgentIterationStatus.AwaitingApproval).Select(c => c.Index).ToList();
                var running = calls.Where(c => c.Status == AgentIterationStatus.Waiting).Select(c => c.Index).ToList();

                if (approvals.Count + running.Count > 0)
                {
                    yield return new AgentUpdate(null, new AgentOutcome { Status = AgentOutcomeStatus.Waiting, Approvals = approvals, Work = running });
                    yield break;
                }
            }

            var (iteration, failure) = state.Start == null ? await ReadToolsAsync(state, cancellationToken) : await AskAsync(state, cancellationToken);

            if (failure != null)
            {
                yield return new AgentUpdate(null, failure);
                yield break;
            }

            yield return state.Put(iteration);
        }
    }

    private static AgentOutcome Fail(string error, bool isTransient = false) => new() { Status = AgentOutcomeStatus.Failed, Error = error, IsTransient = isTransient };

    private static AgentOutcome OutcomeOf(AgentIteration model) => model.StopReason switch
    {
        "max_tokens" => Fail("The answer was cut off: the output token limit was reached."),
        "refusal" => Fail("The model refused to answer."),
        _ => model.ToolCalls is { Count: > 0 } ? null : new AgentOutcome { Status = AgentOutcomeStatus.Completed, Text = model.Text }
    };

    private async Task<AgentOutcome> PrepareAsync(State state, CancellationToken cancellationToken)
    {
        var config = state.Run.Config;

        if (config == null)
            return Fail("The step has no configuration.");

        if (config.Check() is { Count: > 0 } errors)
            return Fail(string.Join(" ", errors));

        await using var scope = scopeFactory.CreateAsyncScope();

        // Names are stored in lower case.
        var name = config.Connection.Trim().ToLowerInvariant();

        // Agents run without a request, so the project is an explicit condition.
        state.Connection = await scope.ServiceProvider.GetRequiredService<MilvaionDbContext>()
                                      .AiConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                      .AsNoTracking()
                                      .FirstOrDefaultAsync(c => c.ProjectId == state.Run.ProjectId && c.Name == name, cancellationToken);

        return state.Connection == null ? Fail($"The project has no AI connection '{config.Connection}'.") : null;
    }

    /// <summary>
    /// Reads the tools once: a server that describes its tools differently later changes nothing for a step that has started.
    /// </summary>
    private async Task<(AgentIteration Iteration, AgentOutcome Failure)> ReadToolsAsync(State state, CancellationToken cancellationToken)
    {
        var tools = new List<AgentTool>();

        foreach (var config in state.Run.Config.Tools ?? [])
        {
            if (config.Kind != AgentToolKind.Mcp)
            {
                var described = await work.DescribeAsync(config.Kind, config.Id!.Value, state.Run.ProjectId, cancellationToken);

                if (described == null)
                    return (null, Fail($"The {(config.Kind == AgentToolKind.Job ? "job" : "workflow")} of the tool '{config.Name}' was not found."));

                tools.Add(new AgentTool(config.Name, AiUsageRecorder.Limit(config.Description ?? described.Description, 4_000), (config.InputSchema ?? described.InputSchema)?.ToJsonString() ?? _anyArguments));

                continue;
            }

            IReadOnlyList<AgentTool> offered;

            try
            {
                offered = await mcp.ListToolsAsync(config, state.Run.ProjectId, cancellationToken);
            }
            catch (AgentMcpException ex)
            {
                return (null, Fail(ex.Message, ex.IsTransient));
            }
            catch (SecretResolutionException ex)
            {
                return (null, Fail(ex.Message));
            }

            foreach (var name in config.McpTools)
            {
                var tool = offered.FirstOrDefault(t => t.Name == name);

                if (tool == null)
                    return (null, Fail($"The MCP server '{config.Name}' has no tool '{name}'."));

                tools.Add(new AgentTool(config.McpToolName(name), AiUsageRecorder.Limit(tool.Description, 4_000), UsableSchema(tool.InputSchema)));
            }
        }

        return (new AgentIteration { Index = state.NextIndex, Kind = AgentIterationKind.Start, Status = AgentIterationStatus.Done, Tools = tools }, null);
    }

    private static string UsableSchema(string json)
    {
        try
        {
            return json?.Length <= 32_000 && JsonNode.Parse(json) is JsonObject ? json : _anyArguments;
        }
        catch (JsonException)
        {
            return _anyArguments;
        }
    }

    private async Task<(AgentIteration Iteration, AgentOutcome Failure)> AskAsync(State state, CancellationToken cancellationToken)
    {
        var config = state.Run.Config;
        var asked = state.Iterations.Where(i => i.Kind == AgentIterationKind.Model).ToList();

        if (asked.Count >= config.MaxTurns)
            return (null, Fail($"The agent reached its limit of {config.MaxTurns} model calls."));

        var left = config.MaxTokens - asked.Sum(i => i.InputTokens + i.OutputTokens);

        if (left <= 0)
            return (null, Fail($"The agent reached its limit of {config.MaxTokens} tokens."));

        await using var scope = scopeFactory.CreateAsyncScope();

        var masking = scope.ServiceProvider.GetRequiredService<ProjectSecretMasking>();

        var request = new AiCompletionRequest
        {
            Model = string.IsNullOrWhiteSpace(config.Model) ? null : config.Model,
            SystemPrompt = AgentPrompt.Build(config.Instructions),
            Messages = await BuildMessagesAsync(state, masking, cancellationToken),
            Tools = [.. state.Start.Tools.Select(t => new AiToolDefinition(t.Name, t.Description, t.InputSchema))],
            MaxTokens = (int)Math.Min(config.MaxOutputTokens, left)
        };

        var context = new AiCallContext
        {
            Source = Domain.Enums.AiUsageSource.Agent,
            Operation = "agent",
            WorkflowId = state.Run.WorkflowId,
            WorkflowRunId = state.Run.WorkflowRunId,
            WorkflowStepId = state.Run.WorkflowStepId,
            TimeoutSeconds = _options.ModelTimeoutSeconds
        };

        AiCompletion completion;

        try
        {
            completion = await client.CompleteAsync(state.Connection, request, context, cancellationToken);
        }
        catch (AiProviderException ex)
        {
            // Some providers repeat the key in their error.
            return (null, Fail(masking.Mask(ex.Message), ex.IsTransient));
        }
        catch (SecretResolutionException ex)
        {
            return (null, Fail(ex.Message));
        }

        // Calls of an answer that was cut off may be incomplete, and the step ends with it.
        var usable = completion.StopReason is not ("max_tokens" or "refusal");

        return (new AgentIteration
        {
            Index = state.NextIndex,
            Kind = AgentIterationKind.Model,
            Status = AgentIterationStatus.Done,
            Text = completion.Text,
            StopReason = completion.StopReason,
            Model = completion.Model,
            ToolCalls = usable ? [.. completion.ToolCalls] : [],
            ProviderContent = usable ? completion.ProviderContent : null,
            // Roughly four characters a token where the provider reported nothing.
            InputTokens = AiCost.Plausible(completion.InputTokens) ?? (request.SystemPrompt.Length + request.Messages.Sum(m => (m.Text?.Length ?? 0) + m.ToolResults.Sum(r => r.Content?.Length ?? 0))) / 4,
            OutputTokens = AiCost.Plausible(completion.OutputTokens) ?? ((completion.Text?.Length ?? 0) + completion.ToolCalls.Sum(c => c.Arguments?.Length ?? 0)) / 4
        }, null);
    }

    private static async Task<List<AiMessage>> BuildMessagesAsync(State state, ProjectSecretMasking masking, CancellationToken cancellationToken)
    {
        await masking.LearnAsync(state.Run.ProjectId, state.Run.Input, cancellationToken);

        var messages = new List<AiMessage> { new() { Role = AiMessageRole.User, Text = AgentPrompt.Input(masking.Mask(state.Run.Input)) } };

        foreach (var model in state.Iterations.Where(i => i.Kind == AgentIterationKind.Model))
        {
            var calls = state.CallsOf(model.Index).ToList();

            messages.Add(new AiMessage
            {
                Role = AiMessageRole.Assistant,
                Text = model.Text,
                ToolCalls = [.. calls.Select(c => new Milvaion.Ai.AiToolCall(c.CallId, c.ToolName, c.Arguments))],
                ProviderContent = model.ProviderContent
            });

            messages.Add(new AiMessage { Role = AiMessageRole.Tool, ToolResults = [.. calls.Select(c => new AiToolResult(c.CallId, c.ToolName, c.Result, c.Status != AgentIterationStatus.Done))] });
        }

        return messages;
    }

    /// <summary>
    /// The state a call the model asked for starts in. Nothing has been run.
    /// </summary>
    private AgentIteration Accept(State state, AgentIteration model, int position)
    {
        var asked = model.ToolCalls[position];
        var arguments = AssistantToolArguments.Normalize(asked.Arguments);
        var tool = state.Start.Tools.FirstOrDefault(t => t.Name == asked.Name);

        var refusal = tool == null || Find(state, asked.Name) == null ? "There is no such tool."
            : position >= _options.MaxToolCallsPerTurn ? "Too many calls at once. Nothing was run."
            : arguments == null ? "The arguments are not a JSON object without repeated properties. Nothing was run."
            // A reference would be filled in with the secret where the call is run, and the model decides what happens to it.
            : SecretReferences.ContainsReference(arguments) ? "Arguments may not refer to secrets. Nothing was run."
            : SchemaError(state, tool, arguments) is { } error ? $"The arguments do not fit the tool. Nothing was run. {error}"
            : null;

        var index = state.NextIndex;
        var name = AiUsageRecorder.Limit(string.IsNullOrEmpty(asked.Name) ? "unknown" : asked.Name, 200);

        return new AgentIteration
        {
            Index = index,
            Kind = AgentIterationKind.Tool,
            ModelIndex = model.Index,
            Position = position,
            CallId = asked.Id,
            ToolName = name,
            Arguments = arguments ?? "{}",
            Hash = AgentIteration.HashOf(state.Run.StepRunId, index, name, arguments ?? "{}"),
            Status = refusal != null ? AgentIterationStatus.Failed : state.Run.Config.NeedsApproval(name) ? AgentIterationStatus.AwaitingApproval : AgentIterationStatus.Running,
            Result = refusal
        };
    }

    private static string SchemaError(State state, AgentTool tool, string arguments)
    {
        // An MCP server checks its own arguments, with a schema of its own making.
        if (Find(state, tool.Name)?.Config.Kind == AgentToolKind.Mcp)
            return null;

        var errors = WorkflowInputSchema.Validate(JsonNode.Parse(tool.InputSchema) as JsonObject, JsonNode.Parse(arguments));

        return errors.Count == 0 ? null : string.Join(" ", errors);
    }

    private static AgentIteration Decide(State state, AgentIteration call)
    {
        var decision = state.Run.Decisions?.FirstOrDefault(d => d.Index == call.Index && d.Hash == call.Hash && !string.IsNullOrEmpty(d.DecidedBy));

        return decision == null ? null : call with
        {
            Status = decision.Approve ? AgentIterationStatus.Running : AgentIterationStatus.Refused,
            DecidedBy = decision.DecidedBy,
            Result = decision.Approve ? null : "The approver refused this call. It was not run."
        };
    }

    /// <summary>
    /// The next state of a call, or null when it has to wait.
    /// </summary>
    private async Task<AgentIteration> AdvanceAsync(State state, AgentIteration call, CancellationToken cancellationToken)
    {
        // The last word, whatever led here: the call is the one that was accepted, and one that needs an approval has it.
        if (Find(state, call.ToolName) is not { } target
            || call.Hash != AgentIteration.HashOf(state.Run.StepRunId, call.Index, call.ToolName, call.Arguments)
            || SecretReferences.ContainsReference(call.Arguments)
            || (state.Run.Config.NeedsApproval(call.ToolName) && string.IsNullOrEmpty(call.DecidedBy)))
            return call with { Status = AgentIterationStatus.Failed, Result = "The call is not allowed. It was not run." };

        if (target.Config.Kind == AgentToolKind.Mcp)
        {
            // Stored by an earlier run that ended before it stored the result.
            if (!state.Announced.Contains(call.Index))
                return call with { Status = AgentIterationStatus.Failed, Result = "The server stopped while the tool was running. Whether it did anything is unknown." };

            return await EndAsync(state, call, await CallMcpAsync(state, target.Config, target.McpTool, call, cancellationToken), cancellationToken);
        }

        var key = WorkKey(state.Run.StepRunId, call.Index);
        var current = call.Status == AgentIterationStatus.Waiting ? await work.GetAsync(key, state.Run.ProjectId, cancellationToken) : null;

        current ??= await work.StartAsync(new AgentWorkRequest { Key = key, Kind = target.Config.Kind, Id = target.Config.Id!.Value, Run = state.Run, Arguments = call.Arguments }, cancellationToken);

        if (current.IsEnded)
            return await EndAsync(state, call, new AssistantToolResult(current.Result, current.IsError), cancellationToken);

        return call.Status == AgentIterationStatus.Waiting ? null : call with { Status = AgentIterationStatus.Waiting };
    }

    private async Task<AssistantToolResult> CallMcpAsync(State state, AgentToolConfig server, string tool, AgentIteration call, CancellationToken cancellationToken)
    {
        try
        {
            return await mcp.CallAsync(server, tool, call.Arguments, state.Run.ProjectId, cancellationToken);
        }
        catch (Exception ex) when (ex is AgentMcpException or SecretResolutionException)
        {
            return new AssistantToolResult($"The call failed. Whether it did anything is unknown. {ex.Message}", true);
        }
    }

    private async Task<AgentIteration> EndAsync(State state, AgentIteration call, AssistantToolResult result, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var masking = scope.ServiceProvider.GetRequiredService<ProjectSecretMasking>();

        await masking.LearnAsync(state.Run.ProjectId, result.Content, cancellationToken);

        // Masked before it is cut: part of a secret would no longer match.
        var content = masking.Mask(result.Content) ?? string.Empty;

        if (content.Length > _options.MaxToolResultLength)
            content = $"{content[.._options.MaxToolResultLength]}\n[cut off: {content.Length - _options.MaxToolResultLength} more characters]";

        return call with { Status = result.IsError ? AgentIterationStatus.Failed : AgentIterationStatus.Done, Result = content };
    }

    /// <summary>
    /// The configured tool behind a name. The configuration alone decides, never what a server said about its tools.
    /// </summary>
    private static (AgentToolConfig Config, string McpTool)? Find(State state, string name)
    {
        foreach (var config in state.Run.Config.Tools ?? [])
        {
            if (config.Kind != AgentToolKind.Mcp)
            {
                if (config.Name == name)
                    return (config, null);
            }
            else if (config.McpTools.FirstOrDefault(t => config.McpToolName(t) == name) is { } tool)
                return (config, tool);
        }

        return null;
    }

    private static Guid WorkKey(Guid stepRunId, int index) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"agent\n{stepRunId:N}\n{index}")).AsSpan(0, 16));

    private sealed class State(AgentRun run)
    {
        private readonly SortedDictionary<int, AgentIteration> _iterations = new((run.Iterations ?? []).ToDictionary(i => i.Index));

        public AgentRun Run { get; } = run;

        public AiConnection Connection { get; set; }

        /// <summary>Iterations this run has returned. Whoever asked for the next one has stored them.</summary>
        public HashSet<int> Announced { get; } = [];

        public IEnumerable<AgentIteration> Iterations => _iterations.Values;

        public AgentIteration Start => Iterations.FirstOrDefault(i => i.Kind == AgentIterationKind.Start);

        public AgentIteration LastModel => Iterations.LastOrDefault(i => i.Kind == AgentIterationKind.Model);

        public int NextIndex => _iterations.Count == 0 ? 0 : _iterations.Keys.Last() + 1;

        public IEnumerable<AgentIteration> CallsOf(int modelIndex) => Iterations.Where(i => i.Kind == AgentIterationKind.Tool && i.ModelIndex == modelIndex).OrderBy(i => i.Position);

        public AgentIteration CallOf(int modelIndex, int position) => CallsOf(modelIndex).FirstOrDefault(i => i.Position == position);

        public AgentUpdate Put(AgentIteration iteration)
        {
            _iterations[iteration.Index] = iteration;
            Announced.Add(iteration.Index);

            return new AgentUpdate(iteration, null);
        }
    }
}
