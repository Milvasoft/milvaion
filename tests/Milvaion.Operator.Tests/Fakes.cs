using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Milvaion.Operator;
using Milvaion.Operator.Appliers;
using Milvaion.Operator.Reconciliation;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Tests;

internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

internal sealed class FakeStore : IResourceStore
{
    public List<string> Calls { get; } = [];

    public ResourceStatus LastStatus { get; private set; }

    public Task AddFinalizerAsync(MilvaionResource resource, CancellationToken cancellationToken)
    {
        Calls.Add("add-finalizer");
        return Task.CompletedTask;
    }

    public Task RemoveFinalizerAsync(MilvaionResource resource, CancellationToken cancellationToken)
    {
        Calls.Add("remove-finalizer");
        return Task.CompletedTask;
    }

    public Task WriteStatusAsync(MilvaionResource resource, ResourceStatus status, CancellationToken cancellationToken)
    {
        Calls.Add("status:" + status.Phase);
        LastStatus = status;
        return Task.CompletedTask;
    }
}

internal sealed class FakeApplier : IMilvaionApplier
{
    public Queue<Exception> Failures { get; } = new();

    public int Applies { get; private set; }

    public int Deletes { get; private set; }

    public Exception RenderError { get; set; }

    public string Render(MilvaionResource resource) => RenderError is null ? DocumentRenderer.Render(resource) : throw RenderError;

    public Task<ApplyResult> ApplyAsync(MilvaionResource resource, CancellationToken cancellationToken)
    {
        Applies++;

        return Failures.TryDequeue(out var ex) ? Task.FromException<ApplyResult>(ex) : Task.FromResult(new ApplyResult($"applied {resource.MilvaionName}", "id-1"));
    }

    public Task DeleteAsync(MilvaionResource resource, CancellationToken cancellationToken)
    {
        Deletes++;

        return Failures.TryDequeue(out var ex) ? Task.FromException(ex) : Task.CompletedTask;
    }
}

internal sealed class SingleRouter(IMilvaionApplier applier) : IApplierRouter
{
    public IMilvaionApplier For(ResourceKind kind) => applier;
}

internal sealed class FakeRunner : IProcessRunner
{
    public ProcessResult Result { get; set; } = new(0, "+ created  job nightly (1)\nApplied 1 change(s).\n", string.Empty);

    public string FileName { get; private set; }

    public IReadOnlyList<string> Arguments { get; private set; }

    public IReadOnlyDictionary<string, string> Environment { get; private set; }

    public string Input { get; private set; }

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, string standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        FileName = fileName;
        Arguments = arguments;
        Environment = environment;
        Input = standardInput;

        return Task.FromResult(Result);
    }
}

internal sealed class FakeApi() : MilvaionApiClient(new HttpClient(), Options.Create(new OperatorOptions()))
{
    public List<(HttpMethod Method, string Path, string Body)> Requests { get; } = [];

    public Dictionary<string, JsonNode> Responses { get; } = [];

    public override Task<JsonNode> SendAsync(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        var json = body is null ? null : System.Text.Json.JsonSerializer.Serialize(body, body.GetType(), MilvaionJson.Options);
        Requests.Add((method, path, json));

        return Task.FromResult(Responses.TryGetValue($"{method} {path}", out var r) ? r?.DeepClone() : null);
    }
}

internal static class Resources
{
    public static MilvaionResource Job(string name = "nightly", long generation = 1, string spec = null, Dictionary<string, string> annotations = null, bool deleting = false, ResourceStatus status = null)
        => Make(ResourceKinds.Job, name, generation, spec ?? """{"worker":"http-worker","jobName":"HttpJob","cron":"0 0 2 * * *"}""", annotations, deleting, status);

    public static MilvaionResource Calendar(string spec, string name = "holidays", ResourceStatus status = null)
        => Make(ResourceKinds.Calendar, name, 1, spec, null, false, status);

    public static MilvaionResource Make(ResourceKind kind, string name, long generation, string spec, Dictionary<string, string> annotations, bool deleting, ResourceStatus status)
        => new()
        {
            Kind = kind,
            Namespace = "jobs",
            Name = name,
            Uid = "u-1",
            ResourceVersion = "10",
            Generation = generation,
            Deleting = deleting,
            Finalizers = deleting ? [ResourceKinds.Finalizer] : [],
            Annotations = annotations ?? [],
            Spec = (JsonObject)JsonNode.Parse(spec),
            Status = status,
        };
}
