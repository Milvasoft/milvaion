using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using Milvaion.IntegrationTests.TestBase;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Triggers;

/// <summary>
/// A bucket on a server that lives in this process (an S3 compatible endpoint on 127.0.0.1): nothing leaves the machine.
/// </summary>
public sealed class FakeS3Server : IAsyncDisposable
{
    /// <summary>One object.</summary>
    public sealed record Obj(string Key, long Size, DateTime ModifiedAt, string ETag);

    private readonly HttpListener _listener = new();
    private readonly Task _loop;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>The objects of the bucket.</summary>
    public List<Obj> Objects { get; } = [];

    /// <summary>The requests that arrived, as <c>METHOD path</c>.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>The status every list request is answered with, when it is not 200.</summary>
    public HttpStatusCode? ListStatus { get; set; }

    /// <summary>The status every delete or copy is answered with.</summary>
    public HttpStatusCode WriteStatus { get; set; } = HttpStatusCode.NoContent;

    /// <summary>Its address.</summary>
    public string Url { get; }

    /// <summary>Starts it on a free port.</summary>
    public FakeS3Server()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        Url = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add($"{Url}/");
        _listener.Start();
        _loop = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;

            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            try
            {
                Handle(context);
            }
            catch (Exception)
            {
                context.Response.StatusCode = 500;
            }
            finally
            {
                context.Response.Close();
            }
        }
    }

    private void Handle(HttpListenerContext context)
    {
        var request = context.Request;
        Requests.Enqueue($"{request.HttpMethod} {request.Url!.AbsolutePath}");

        if (request.HttpMethod == "GET")
        {
            if (ListStatus is { } status)
            {
                context.Response.StatusCode = (int)status;
                Write(context, $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><Error><Code>AccessDenied</Code><Message>no</Message></Error>");
                return;
            }

            var prefix = request.QueryString["prefix"] ?? string.Empty;
            var contents = new StringBuilder();

            lock (Objects)
            {
                foreach (var o in Objects.Where(o => o.Key.StartsWith(prefix, StringComparison.Ordinal)))
                    contents.Append($"<Contents><Key>{o.Key}</Key><LastModified>{o.ModifiedAt:yyyy-MM-ddTHH:mm:ss.fffZ}</LastModified><ETag>&quot;{o.ETag}&quot;</ETag><Size>{o.Size}</Size><StorageClass>STANDARD</StorageClass></Contents>");
            }

            context.Response.ContentType = "application/xml";
            Write(context, $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Name>b</Name><Prefix>{prefix}</Prefix><KeyCount>{Objects.Count}</KeyCount><MaxKeys>1000</MaxKeys><IsTruncated>false</IsTruncated>{contents}</ListBucketResult>");
            return;
        }

        context.Response.StatusCode = (int)WriteStatus;

        if (WriteStatus >= HttpStatusCode.BadRequest)
        {
            context.Response.ContentType = "application/xml";
            Write(context, "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Error><Code>InternalError</Code><Message>no</Message></Error>");
            return;
        }

        if (request.HttpMethod == "PUT")
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/xml";
            Write(context, "<?xml version=\"1.0\" encoding=\"UTF-8\"?><CopyObjectResult><ETag>&quot;x&quot;</ETag><LastModified>2026-12-11T08:00:00.000Z</LastModified></CopyObjectResult>");
        }
    }

    private static void Write(HttpListenerContext context, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Close();

        try
        {
            await _loop.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // Closing.
        }
    }
}

/// <summary>
/// A resolver that gives every secret a value, so the S3 client has credentials.
/// </summary>
public sealed class FixedSecretResolver : ISecretResolver
{
    /// <inheritdoc/>
    public Task<string> ResolveAsync(string text, CancellationToken cancellationToken = default) => Task.FromResult("secret-value");

    /// <inheritdoc/>
    public Task<string> ResolveAsync(string text, int projectId, CancellationToken cancellationToken = default) => Task.FromResult("secret-value");
}

/// <summary>
/// One check of a file trigger over a bucket: which files fire, how a file is told from the same file written again, and
/// what happens to a file after its run started.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class FileTriggerCheckTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : EventTriggerTestBase(factory, output)
{
    private static readonly DateTime _written = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

    private EventTriggerChecker NewFileChecker(bool allowPrivate = true, EventTriggerStore store = null)
    {
        store ??= NewStore();

        var options = Options.Create(new EventTriggerOptions { AllowPrivateAddresses = allowPrivate });
        var secrets = new EventTriggerSecrets(new FixedSecretResolver());

        return new EventTriggerChecker(NewFirer(store),
                                       store,
                                       new HttpPollingSource(Http, secrets, options),
                                       new JobPollingSource(ScopeFactory, Clock),
                                       _serviceProvider.GetRequiredService<ImapMailSource>(),
                                       new FileSourceFactory(secrets, options),
                                       Clock,
                                       NullLogger<EventTriggerChecker>.Instance);
    }

    private static FileTriggerConfig Bucket(FakeS3Server server, Action<FileTriggerConfig> change = null)
    {
        var config = new FileTriggerConfig
        {
            Protocol = "s3",
            Bucket = "b",
            Prefix = "in/",
            Region = "eu-central-1",
            ServiceUrl = server.Url,
            AccessKeyId = "AKIATEST",
            SecretKeySecret = "s3-secret",
            Pattern = "*.csv",
            IntervalSeconds = 60,
        };

        change?.Invoke(config);

        return config;
    }

    private async Task<WorkflowTrigger> SeedFileTriggerAsync(FileTriggerConfig config, Action<WorkflowTrigger> change = null)
        => await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.File, config, change);

    private async Task<DateTime> CheckAsync(WorkflowTrigger trigger, EventTriggerChecker checker)
        => await checker.CheckAsync(await ReloadAsync(trigger.Id), Instance, CancellationToken.None);

    [Fact]
    public async Task NewFiles_ThatMatchThePattern_ShouldEachFireOnce_AndNeverAgain()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.AddRange([new("in/a.csv", 10, _written, "e1"), new("in/b.csv", 20, _written.AddMinutes(1), "e2"), new("in/readme.txt", 5, _written, "e3")]);

        var trigger = await SeedFileTriggerAsync(Bucket(server));
        var checker = NewFileChecker();

        var due = await CheckAsync(trigger, checker);
        await CheckAsync(trigger, checker);
        await CheckAsync(trigger, checker);

        due.Should().Be(Start.UtcDateTime.AddSeconds(60));

        var runs = await RunsOfAsync(trigger.Id);
        runs.Should().HaveCount(2, "only the two csv files, and each once");
        runs.Select(r => (string)JsonNode.Parse(r.Input)!["name"]).Should().BeEquivalentTo(["a.csv", "b.csv"]);
        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();
    }

    [Fact]
    public async Task AFileThatArrivesLater_ShouldFireWhenItAppears()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        var trigger = await SeedFileTriggerAsync(Bucket(server));
        var checker = NewFileChecker();

        await CheckAsync(trigger, checker);
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty("the bucket is empty");

        server.Objects.Add(new("in/late.csv", 10, _written, "e1"));
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
    }

    [Fact]
    public async Task AFileThatIsWrittenAgain_ShouldFireAgain_BecauseItIsANewFile()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.Add(new("in/a.csv", 10, _written, "e1"));

        var trigger = await SeedFileTriggerAsync(Bucket(server));
        var checker = NewFileChecker();

        await CheckAsync(trigger, checker);

        // Still being written: bigger, with a new tag.
        server.Objects[0] = new("in/a.csv", 4096, _written.AddSeconds(30), "e2");
        await CheckAsync(trigger, checker);
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(2, "one run for each version of the file");
    }

    [Fact]
    public async Task AFileThatIsGoneByTheNextCheck_ShouldBeNoErrorAndFireNothing()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.Add(new("in/a.csv", 10, _written, "e1"));

        var trigger = await SeedFileTriggerAsync(Bucket(server));
        var checker = NewFileChecker();

        await CheckAsync(trigger, checker);
        server.Objects.Clear();
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();
    }

    [Fact]
    public async Task APatternThatMatchesNothing_ShouldFireNothing_AndNotBeAnError()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.AddRange([new("in/a.csv", 10, _written, "e1"), new("in/b.json", 10, _written, "e2")]);

        var trigger = await SeedFileTriggerAsync(Bucket(server, c => c.Pattern = "*.parquet"));

        await CheckAsync(trigger, NewFileChecker());

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();
    }

    [Fact]
    public async Task FilesOutsideThePrefix_ShouldNeverBeSeen()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.AddRange([new("other/a.csv", 10, _written, "e1"), new("in/a.csv", 10, _written, "e2")]);

        var trigger = await SeedFileTriggerAsync(Bucket(server));

        await CheckAsync(trigger, NewFileChecker());

        (await RunsOfAsync(trigger.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task ConditionOnTheFile_ThatIsFalse_ShouldSkipItForGood_WithoutEvaluatingItAgain()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.AddRange([new("in/small.csv", 10, _written, "e1"), new("in/big.csv", 5000, _written, "e2")]);

        var trigger = await SeedFileTriggerAsync(Bucket(server, c => c.Condition = "{{ input.size > 1000 }}"));
        var checker = NewFileChecker();

        await CheckAsync(trigger, checker);
        await CheckAsync(trigger, checker);

        var runs = await RunsOfAsync(trigger.Id);
        runs.Should().ContainSingle();
        ((string)JsonNode.Parse(runs[0].Input)!["name"]).Should().Be("big.csv");
        (await FiringCountAsync(trigger.Id)).Should().Be(2, "the small file is remembered as seen");
    }

    [Fact]
    public async Task MoreFilesThanOneCheckTakes_ShouldBeTakenOverSeveralChecks()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();

        for (var i = 0; i < 5; i++)
            server.Objects.Add(new($"in/f{i}.csv", 10 + i, _written.AddMinutes(i), $"e{i}"));

        var trigger = await SeedFileTriggerAsync(Bucket(server, c => c.MaxFilesPerCheck = 2));
        var checker = NewFileChecker();

        await CheckAsync(trigger, checker);
        (await RunsOfAsync(trigger.Id)).Should().HaveCount(2);

        await CheckAsync(trigger, checker);
        await CheckAsync(trigger, checker);
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(5);
    }

    [Fact]
    public async Task RateLimit_ShouldHoldTheRestOfTheFilesBackUntilTheyMayStart()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.AddRange([new("in/a.csv", 1, _written, "e1"), new("in/b.csv", 2, _written.AddMinutes(1), "e2"), new("in/c.csv", 3, _written.AddMinutes(2), "e3")]);

        var trigger = await SeedFileTriggerAsync(Bucket(server), t => t.RateLimitPerMinute = 1);
        var checker = NewFileChecker();

        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("as many as it may");

        Clock.Advance(TimeSpan.FromMinutes(2));
        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(2, "the oldest of the rest is next, one a minute");
    }

    [Fact]
    public async Task DeleteAfterProcessing_ShouldDeleteTheObjectOnceItsRunStarted()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.Add(new("in/a.csv", 10, _written, "e1"));

        var trigger = await SeedFileTriggerAsync(Bucket(server, c => c.AfterProcessing = "delete"));

        await CheckAsync(trigger, NewFileChecker());

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
        server.Requests.Should().Contain("DELETE /b/in/a.csv");
    }

    [Fact]
    public async Task DeleteThatFails_ShouldKeepTheRun_ReportTheError_AndNotFireTheFileAgain()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server { WriteStatus = HttpStatusCode.Forbidden };
        server.Objects.Add(new("in/a.csv", 10, _written, "e1"));

        var trigger = await SeedFileTriggerAsync(Bucket(server, c => c.AfterProcessing = "delete"));
        var checker = NewFileChecker();

        await CheckAsync(trigger, checker);

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("was started, but the object could not be deleted");

        await CheckAsync(trigger, checker);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1, "the file is remembered even though it is still there");
    }

    [Fact]
    public async Task ABucketThatCannotBeListed_ShouldBeTheLastError_AndFireNothing()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server { ListStatus = HttpStatusCode.Forbidden };

        var trigger = await SeedFileTriggerAsync(Bucket(server));

        var due = await CheckAsync(trigger, NewFileChecker());

        due.Should().Be(Start.UtcDateTime.AddSeconds(60));
        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("could not be listed");
    }

    [Fact]
    public async Task APrivateAddress_ShouldNotBeReached_UnlessAnAdministratorAllowedIt()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.Add(new("in/a.csv", 10, _written, "e1"));

        var trigger = await SeedFileTriggerAsync(Bucket(server));

        await CheckAsync(trigger, NewFileChecker(allowPrivate: false));

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("private or local address");
        server.Requests.Should().BeEmpty("nothing was sent");
    }

    [Fact]
    public async Task APatternThatIsNotValid_ShouldBeTheLastError()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();

        var trigger = await SeedFileTriggerAsync(Bucket(server, c => c.Pattern = "[unclosed"));

        await CheckAsync(trigger, NewFileChecker());

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("file pattern is not valid");
        server.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ASftpHostOnTheLoopback_ShouldBeRefusedWithoutConnecting()
    {
        await InitializeAsync();

        var config = new FileTriggerConfig { Protocol = "sftp", Host = "127.0.0.1", Port = 1, Username = "u", PasswordSecret = "pw", Path = "/in", Pattern = "*", IntervalSeconds = 60 };
        var trigger = await SeedFileTriggerAsync(config);

        await CheckAsync(trigger, NewFileChecker(allowPrivate: false));

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("may not be reached");
    }

    [Fact]
    public async Task TheRunOfAFile_ShouldGetTheEventOfTheFile_AndNoSecret()
    {
        await InitializeAsync();

        await using var server = new FakeS3Server();
        server.Objects.Add(new("in/sub/a.csv", 10, _written, "e1"));

        var trigger = await SeedFileTriggerAsync(Bucket(server, c => { c.Recursive = true; c.Pattern = "**/*.csv"; }));

        await CheckAsync(trigger, NewFileChecker());

        var run = (await RunsOfAsync(trigger.Id)).Single();
        var input = JsonNode.Parse(run.Input)!;

        ((string)input["protocol"]).Should().Be("s3");
        ((string)input["bucket"]).Should().Be("b");
        ((string)input["path"]).Should().Be("in/sub/a.csv");
        ((string)input["relativePath"]).Should().Be("sub/a.csv");
        ((string)input["etag"]).Should().Be("e1");
        run.Input.Should().NotContain("secret-value").And.NotContain("AKIATEST");
    }
}
