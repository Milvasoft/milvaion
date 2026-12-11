using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Audit;
using Milvaion.Application.Features.AuditForwarders;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Audit;
using Milvaion.IntegrationTests.TestBase;
using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Audit;

/// <summary>
/// Delivery of the sealed audit rows to forwarders, on a real database. The destination is a fake message handler: nothing leaves the process.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
[Trait("Service Integration Tests", "AuditForwardingService: cursor, back-off, batching, filters, secrets.")]
public class AuditForwardingServiceTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _secret = "Splunk 99999999-aaaa-bbbb-cccc-dddddddddddd";
    private const string _url = "https://siem.example.com:8088/services/collector";

    private sealed class Destination(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<JsonNode> Batches { get; } = [];
        public int Calls => Batches.Count;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Batches.Add(JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)));

            return answer(Batches.Count);
        }

        public static Destination Accepting() => new(_ => new HttpResponseMessage(HttpStatusCode.OK));

        public static Destination Failing(HttpStatusCode code, string reason = null) => new(_ => new HttpResponseMessage(code) { ReasonPhrase = reason });
    }

    private sealed class CapturingLogger : ILogger<AuditForwardingService>
    {
        public List<string> Lines { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            => Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
    }

    private sealed class FakeHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private (AuditForwardingService Service, CapturingLogger Logger, ILockService Locks) Build(Destination destination)
    {
        // The real lock service (Redis), the way the API uses it.
        var locks = _serviceProvider.GetRequiredService<ILockService>();

        var logger = new CapturingLogger();
        var service = new AuditForwardingService(GetDbContext(),
                                                 _serviceProvider.GetRequiredService<IProjectContext>(),
                                                 _serviceProvider.GetRequiredService<ISecretCipher>(),
                                                 locks,
                                                 new FakeHttpFactory(destination),
                                                 logger);

        return (service, logger, locks);
    }

    private async Task<Guid> AddForwarderAsync(Action<AuditForwarder> change = null, Action<AuditForwarderSettings> changeSettings = null, string name = "siem")
    {
        var settings = new AuditForwarderSettings { Url = _url, HttpFormat = HttpAuditFormat.JsonArray, AuthHeaderName = "Authorization", AuthHeaderValue = _secret };

        changeSettings?.Invoke(settings);

        var forwarder = new AuditForwarder { Id = Guid.CreateVersion7(), Type = AuditForwarderType.Http, Name = name, NormalizedName = name.ToLowerInvariant(), Enabled = true };

        AuditForwarderRules.Encrypt(_serviceProvider.GetRequiredService<ISecretCipher>(), forwarder, settings);
        change?.Invoke(forwarder);

        var db = GetDbContext();

        db.AuditForwarders.Add(forwarder);
        await db.SaveChangesAsync();

        return forwarder.Id;
    }

    private async Task SeedRowsAsync(int count, int firstIndex = 1, Func<int, AuditOutcome> outcome = null, Func<int, UserActivity> activity = null, bool sealRows = true)
    {
        var db = GetDbContext();
        var rows = Enumerable.Range(0, count).Select(i => new ActivityLog
        {
            UserName = $"user{firstIndex + i}",
            Activity = activity?.Invoke(firstIndex + i) ?? UserActivity.UpdateScheduledJob,
            ActivityDate = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero).AddSeconds(firstIndex + i),
            ActorType = AuditActorType.User,
            Outcome = outcome?.Invoke(firstIndex + i) ?? AuditOutcome.Success,
            ChainIndex = sealRows ? firstIndex + i : null,
            Hash = sealRows ? $"hash{firstIndex + i}" : null,
            Details = "{}"
        }).ToList();

        db.ActivityLogs.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private async Task<AuditForwarder> ReadAsync(Guid id)
    {
        var db = GetDbContext();

        return await db.AuditForwarders.AsNoTracking().SingleAsync(f => f.Id == id);
    }

    private static List<long> Indexes(JsonNode batch) => [.. batch.AsArray().Select(n => (long)n["chainIndex"])];

    // ------------------------------------------------------------------ delivery and cursor

    [Fact]
    public async Task Forward_ShouldDeliverNewRowsInOrder_AndMoveTheCursor_ThenSendNothingTwice()
    {
        await InitializeAsync();
        await SeedRowsAsync(5);

        var id = await AddForwarderAsync();
        var destination = Destination.Accepting();
        var (service, _, _) = Build(destination);

        (await service.ForwardAsync()).Should().Be(5);

        Indexes(destination.Batches.Single()).Should().Equal(1, 2, 3, 4, 5);

        var row = await ReadAsync(id);

        row.LastForwardedChainIndex.Should().Be(5);
        row.ConsecutiveFailures.Should().Be(0);
        row.LastError.Should().BeNull();
        row.LastSuccessAt.Should().NotBeNull();
        row.LastAttemptAt.Should().NotBeNull();

        (await service.ForwardAsync()).Should().Be(0);
        destination.Calls.Should().Be(1, "nothing is sent twice after the destination accepted it");
    }

    [Fact]
    public async Task Forward_ShouldContinueFromTheStoredCursor_AndSkipUnsealedRows()
    {
        await InitializeAsync();
        await SeedRowsAsync(3, firstIndex: 1);
        await SeedRowsAsync(2, firstIndex: 100, sealRows: false);

        await AddForwarderAsync(f => f.LastForwardedChainIndex = 2);

        var destination = Destination.Accepting();
        var (service, _, _) = Build(destination);

        (await service.ForwardAsync()).Should().Be(1);
        Indexes(destination.Batches.Single()).Should().Equal(3);
    }

    [Fact]
    public async Task Forward_WithNothingToSend_ShouldNotCallTheDestination()
    {
        await InitializeAsync();
        await AddForwarderAsync();

        var destination = Destination.Accepting();

        (await Build(destination).Service.ForwardAsync()).Should().Be(0);
        destination.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData(199, new[] { 199 })]
    [InlineData(200, new[] { 200 })]
    [InlineData(201, new[] { 200, 1 })]
    [InlineData(400, new[] { 200, 200 })]
    [InlineData(401, new[] { 200, 200, 1 })]
    public async Task Forward_ShouldSendBatchesOf200_AndHandleTheBoundaries(int rows, int[] expectedBatchSizes)
    {
        await InitializeAsync();
        await SeedRowsAsync(rows);

        var id = await AddForwarderAsync();
        var destination = Destination.Accepting();

        (await Build(destination).Service.ForwardAsync()).Should().Be(rows);

        destination.Batches.Select(b => b.AsArray().Count).Should().Equal(expectedBatchSizes);
        destination.Batches.SelectMany(Indexes).Should().Equal(Enumerable.Range(1, rows).Select(i => (long)i), "no row is lost, repeated or reordered across batches");
        (await ReadAsync(id)).LastForwardedChainIndex.Should().Be(rows);
    }

    [Fact]
    public async Task Forward_ShouldStopAfter25BatchesPerPass_AndPickUpTheRestNextPass()
    {
        await InitializeAsync();
        await SeedRowsAsync(5001);

        var id = await AddForwarderAsync();
        var destination = Destination.Accepting();
        var (service, _, _) = Build(destination);

        (await service.ForwardAsync()).Should().Be(5000);
        destination.Calls.Should().Be(25);
        (await ReadAsync(id)).LastForwardedChainIndex.Should().Be(5000);

        (await service.ForwardAsync()).Should().Be(1);
        Indexes(destination.Batches[^1]).Should().Equal(5001);
    }

    // ------------------------------------------------------------------ failures

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "Internal Server Error")]
    [InlineData(HttpStatusCode.TooManyRequests, "Too Many Requests")]
    [InlineData(HttpStatusCode.Unauthorized, "Unauthorized")]
    public async Task Forward_WhenTheDestinationRefuses_ShouldLeaveTheCursor_RecordTheFailure_AndKeepTheSecretOutOfIt(HttpStatusCode code, string reason)
    {
        await InitializeAsync();
        await SeedRowsAsync(3);

        var id = await AddForwarderAsync();
        var (service, logger, _) = Build(Destination.Failing(code, reason));

        (await service.ForwardAsync()).Should().Be(0);

        var row = await ReadAsync(id);

        row.LastForwardedChainIndex.Should().Be(0, "a batch that was not accepted must be sent again");
        row.ConsecutiveFailures.Should().Be(1);
        row.LastError.Should().Contain($"HTTP {(int)code} {reason}");
        row.LastSuccessAt.Should().BeNull();
        row.LastAttemptAt.Should().NotBeNull();

        string.Join('\n', logger.Lines).Should().Contain("could not deliver").And.NotContain(_secret).And.NotContain("99999999");
        row.LastError.Should().NotContain(_secret);
        row.EncryptedSettings.Should().NotContain(_secret);
    }

    [Fact]
    public async Task Forward_AFailingForwarder_ShouldBackOff_ThenRetryAndCatchUpWithoutLosingOrRepeatingRows()
    {
        await InitializeAsync();
        await SeedRowsAsync(3);

        var id = await AddForwarderAsync();
        var down = true;
        var destination = new Destination(_ => new HttpResponseMessage(down ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        var (service, _, _) = Build(destination);

        await service.ForwardAsync();
        destination.Calls.Should().Be(1);

        // Straight after a failure the forwarder waits: the destination is not called again.
        await service.ForwardAsync();
        destination.Calls.Should().Be(1);
        (await ReadAsync(id)).ConsecutiveFailures.Should().Be(1);

        // Still within the wait after the second failure: pretend it ended, fail once more.
        await MakeAttemptOlderAsync(id, TimeSpan.FromSeconds(6));
        await service.ForwardAsync();
        destination.Calls.Should().Be(2);
        (await ReadAsync(id)).ConsecutiveFailures.Should().Be(2);

        // 10 seconds are due after two failures, so 6 are not enough.
        await MakeAttemptOlderAsync(id, TimeSpan.FromSeconds(6));
        await service.ForwardAsync();
        destination.Calls.Should().Be(2);

        // The destination comes back.
        down = false;
        await MakeAttemptOlderAsync(id, TimeSpan.FromSeconds(11));

        (await service.ForwardAsync()).Should().Be(3);

        var row = await ReadAsync(id);

        row.LastForwardedChainIndex.Should().Be(3);
        row.ConsecutiveFailures.Should().Be(0);
        row.LastError.Should().BeNull();
        Indexes(destination.Batches[^1]).Should().Equal(1, 2, 3);

        (await service.ForwardAsync()).Should().Be(0);
    }

    private async Task MakeAttemptOlderAsync(Guid id, TimeSpan age)
    {
        var db = GetDbContext();
        var at = DateTimeOffset.UtcNow - age;

        await db.AuditForwarders.Where(f => f.Id == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.LastAttemptAt, at));
    }

    [Fact]
    public async Task Forward_WhenALaterBatchFails_ShouldKeepTheCursorOfTheBatchesThatWereAccepted()
    {
        await InitializeAsync();
        await SeedRowsAsync(450);

        var id = await AddForwarderAsync();
        var destination = new Destination(call => new HttpResponseMessage(call == 3 ? HttpStatusCode.BadGateway : HttpStatusCode.OK));
        var (service, _, _) = Build(destination);

        (await service.ForwardAsync()).Should().Be(400);

        var row = await ReadAsync(id);

        row.LastForwardedChainIndex.Should().Be(400);
        row.ConsecutiveFailures.Should().Be(1);
        row.LastError.Should().Contain("502");

        // After the wait the third batch is sent again from row 401.
        await MakeAttemptOlderAsync(id, TimeSpan.FromMinutes(1));

        (await service.ForwardAsync()).Should().Be(50);
        Indexes(destination.Batches[^1]).First().Should().Be(401);
        (await ReadAsync(id)).LastForwardedChainIndex.Should().Be(450);
    }

    [Fact]
    public async Task Forward_ShouldCutALongFailureReasonToTheColumnSize()
    {
        await InitializeAsync();
        await SeedRowsAsync(1);

        var id = await AddForwarderAsync();

        await Build(Destination.Failing(HttpStatusCode.InternalServerError, new string('x', 2000))).Service.ForwardAsync();

        var row = await ReadAsync(id);

        row.LastError.Should().HaveLength(500);
        row.ConsecutiveFailures.Should().Be(1);
    }

    [Fact]
    public async Task Forward_WhenTheSettingsCannotBeDecrypted_ShouldRecordItAndNotCallTheDestination()
    {
        await InitializeAsync();
        await SeedRowsAsync(2);

        var id = await AddForwarderAsync(f => f.KeyId = "gone");
        var destination = Destination.Accepting();
        var (service, logger, _) = Build(destination);

        (await service.ForwardAsync()).Should().Be(0);

        var row = await ReadAsync(id);

        destination.Calls.Should().Be(0);
        row.LastError.Should().Contain("cannot be decrypted");
        row.ConsecutiveFailures.Should().Be(1);
        row.LastForwardedChainIndex.Should().Be(0);
        string.Join('\n', logger.Lines).Should().NotContain(_secret);
    }

    // ------------------------------------------------------------------ switches, locks, filters

    [Fact]
    public async Task Forward_ShouldIgnoreADisabledForwarder_AndDeliverToTheEnabledOne()
    {
        await InitializeAsync();
        await SeedRowsAsync(2);

        var off = await AddForwarderAsync(f => f.Enabled = false, name: "off");
        var on = await AddForwarderAsync(name: "on");
        var destination = Destination.Accepting();

        (await Build(destination).Service.ForwardAsync()).Should().Be(2);

        destination.Calls.Should().Be(1);
        (await ReadAsync(off)).LastForwardedChainIndex.Should().Be(0);
        (await ReadAsync(off)).LastAttemptAt.Should().BeNull();
        (await ReadAsync(on)).LastForwardedChainIndex.Should().Be(2);
    }

    [Fact]
    public async Task Forward_EachForwarderKeepsItsOwnCursor()
    {
        await InitializeAsync();
        await SeedRowsAsync(4);

        var behind = await AddForwarderAsync(name: "behind");
        var ahead = await AddForwarderAsync(f => f.LastForwardedChainIndex = 3, name: "ahead");
        var destination = Destination.Accepting();

        (await Build(destination).Service.ForwardAsync()).Should().Be(5, "4 rows for the first forwarder, 1 for the second");

        (await ReadAsync(behind)).LastForwardedChainIndex.Should().Be(4);
        (await ReadAsync(ahead)).LastForwardedChainIndex.Should().Be(4);
    }

    [Fact]
    public async Task Forward_WhenAnotherInstanceHoldsTheLock_ShouldSkipTheForwarder_AndNotReleaseTheirLock()
    {
        await InitializeAsync();
        await SeedRowsAsync(2);

        var id = await AddForwarderAsync();
        var destination = Destination.Accepting();
        var (service, _, locks) = Build(destination);
        var lockName = $"audit-forwarder:{id:N}";

        (await locks.TryAcquireNamedLockAsync(lockName, "another-instance", TimeSpan.FromMinutes(1))).Should().BeTrue();

        try
        {
            (await service.ForwardAsync()).Should().Be(0);

            destination.Calls.Should().Be(0);
            (await ReadAsync(id)).LastForwardedChainIndex.Should().Be(0);

            // Still theirs: the skipped pass did not release it.
            (await locks.TryAcquireNamedLockAsync(lockName, "third-instance", TimeSpan.FromMinutes(1))).Should().BeFalse();
        }
        finally
        {
            await locks.ReleaseNamedLockAsync(lockName, "another-instance");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Forward_ShouldReleaseTheLockOfTheForwarder_WhetherDeliveryWorkedOrNot(bool fail)
    {
        await InitializeAsync();
        await SeedRowsAsync(2);

        var id = await AddForwarderAsync();
        var (service, _, locks) = Build(fail ? Destination.Failing(HttpStatusCode.InternalServerError) : Destination.Accepting());

        await service.ForwardAsync();

        var lockName = $"audit-forwarder:{id:N}";

        (await locks.TryAcquireNamedLockAsync(lockName, "probe", TimeSpan.FromMinutes(1))).Should().BeTrue("the pass released it");
        await locks.ReleaseNamedLockAsync(lockName, "probe");
    }

    [Fact]
    public async Task Forward_ShouldApplyTheOutcomeAndActivityFilters_AndMoveTheCursorPastSkippedRows()
    {
        await InitializeAsync();
        // 1 ok, 2 failed, 3 denied, 4 failed (excluded activity), 5 ok
        await SeedRowsAsync(5,
                            outcome: i => i switch { 2 or 4 => AuditOutcome.Failed, 3 => AuditOutcome.Denied, _ => AuditOutcome.Success },
                            activity: i => i == 4 ? UserActivity.LoginFailed : UserActivity.UpdateScheduledJob);

        var id = await AddForwarderAsync(changeSettings: s =>
        {
            s.Outcomes = [AuditOutcome.Failed, AuditOutcome.Denied];
            s.ExcludedActivities = [UserActivity.LoginFailed];
        });

        var destination = Destination.Accepting();

        (await Build(destination).Service.ForwardAsync()).Should().Be(2);

        Indexes(destination.Batches.Single()).Should().Equal(2, 3);
        (await ReadAsync(id)).LastForwardedChainIndex.Should().Be(5, "rows the filter skips move the cursor as well");
    }

    [Fact]
    public async Task Forward_WhenTheFilterSkipsEverything_ShouldNotCallTheDestination_ButStillAdvance()
    {
        await InitializeAsync();
        await SeedRowsAsync(3);

        var id = await AddForwarderAsync(changeSettings: s => s.Outcomes = [AuditOutcome.Denied]);
        var destination = Destination.Accepting();

        (await Build(destination).Service.ForwardAsync()).Should().Be(0);

        destination.Calls.Should().Be(0);
        (await ReadAsync(id)).LastForwardedChainIndex.Should().Be(3);
    }

    // ------------------------------------------------------------------ test event and chain index

    [Fact]
    public async Task Test_ShouldSendOneTestEvent_AndReturnNullOnSuccess()
    {
        await InitializeAsync();

        var destination = Destination.Accepting();
        var settings = new AuditForwarderSettings { Url = _url, HttpFormat = HttpAuditFormat.JsonLines };

        (await Build(destination).Service.TestAsync(AuditForwarderType.Http, settings)).Should().BeNull();

        var body = destination.Batches.Single();

        body["activity"].ToString().Should().Be("TestAuditForwarder");
        body["details"]["reason"].ToString().Should().Contain("not part of the audit log");
        body["userName"].ToString().Should().Be("milvaion");
    }

    [Fact]
    public async Task Test_WhenTheDestinationRefuses_ShouldReturnTheReason_WithoutTheCredential()
    {
        await InitializeAsync();

        var settings = new AuditForwarderSettings { Url = _url, AuthHeaderName = "Authorization", AuthHeaderValue = _secret };
        var message = await Build(Destination.Failing(HttpStatusCode.Unauthorized, "Unauthorized")).Service.TestAsync(AuditForwarderType.Http, settings);

        message.Should().Contain("HTTP 401").And.NotContain(_secret);
    }

    [Fact]
    public async Task Test_WithAnUnknownType_ShouldReturnAMessage_NotThrow()
    {
        await InitializeAsync();

        (await Build(Destination.Accepting()).Service.TestAsync((AuditForwarderType)99, new AuditForwarderSettings())).Should().Contain("Unknown forwarder type");
    }

    [Fact]
    public async Task Test_ShouldNotTouchTheAuditLogOrAnyForwarder()
    {
        await InitializeAsync();

        var id = await AddForwarderAsync();

        await Build(Destination.Accepting()).Service.TestAsync(AuditForwarderType.Http, new AuditForwarderSettings { Url = _url });

        (await GetDbContext().ActivityLogs.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await ReadAsync(id)).LastAttemptAt.Should().BeNull();
    }

    [Fact]
    public async Task GetLastChainIndex_ShouldBeZeroWhenEmpty_TheHighestSealedIndexOtherwise_AndIgnoreUnsealedRows()
    {
        await InitializeAsync();

        var (service, _, _) = Build(Destination.Accepting());

        (await service.GetLastChainIndexAsync()).Should().Be(0);

        await SeedRowsAsync(7);
        await SeedRowsAsync(3, firstIndex: 900, sealRows: false);

        (await service.GetLastChainIndexAsync()).Should().Be(7);
    }

    [Fact]
    public void BackOff_ShouldDoubleFromFiveSeconds_AndStopAtTenMinutes()
    {
        AuditForwardingService.BackOff(0).Should().Be(TimeSpan.Zero);
        AuditForwardingService.BackOff(-3).Should().Be(TimeSpan.Zero);
        AuditForwardingService.BackOff(1).Should().Be(TimeSpan.FromSeconds(5));
        AuditForwardingService.BackOff(2).Should().Be(TimeSpan.FromSeconds(10));
        AuditForwardingService.BackOff(3).Should().Be(TimeSpan.FromSeconds(20));
        AuditForwardingService.BackOff(7).Should().Be(TimeSpan.FromSeconds(320));
        AuditForwardingService.BackOff(8).Should().Be(TimeSpan.FromSeconds(600));
        AuditForwardingService.BackOff(100).Should().Be(TimeSpan.FromSeconds(600));
        AuditForwardingService.BackOff(int.MaxValue).Should().Be(TimeSpan.FromSeconds(600));
    }
}
