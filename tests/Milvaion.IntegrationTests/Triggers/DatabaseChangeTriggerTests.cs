using Dapper;
using FluentAssertions;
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
using Npgsql;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Testcontainers.PostgreSql;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Triggers;

/// <summary>
/// A resolver with fixed secrets by name.
/// </summary>
public sealed partial class NamedSecretResolver(IReadOnlyDictionary<string, string> secrets) : ISecretResolver
{
    /// <inheritdoc/>
    public Task<string> ResolveAsync(string text, CancellationToken cancellationToken = default) => ResolveAsync(text, 0, cancellationToken);

    /// <inheritdoc/>
    public Task<string> ResolveAsync(string text, int projectId, CancellationToken cancellationToken = default)
        => Task.FromResult(Reference().Replace(text, m => secrets.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value));

    [GeneratedRegex(@"\{\{secret:db:([^}]+)\}\}")]
    private static partial Regex Reference();
}

/// <summary>
/// A PostgreSQL server that streams logical changes, and one that does not.
/// </summary>
public sealed class LogicalPostgresFixture : IAsyncLifetime
{
    public PostgreSqlContainer Logical { get; } = new PostgreSqlBuilder("postgres:16-alpine").WithCommand("-c", "wal_level=logical").WithCleanUp(true).Build();

    public PostgreSqlContainer Replica { get; } = new PostgreSqlBuilder("postgres:16-alpine").WithCleanUp(true).Build();

    public Task InitializeAsync() => Task.WhenAll(Logical.StartAsync(), Replica.StartAsync());

    public async Task DisposeAsync()
    {
        await Logical.DisposeAsync();
        await Replica.DisposeAsync();
    }
}

/// <summary>
/// Database change triggers on a real PostgreSQL: runs start for rows written to the chosen tables, the trigger goes on
/// from the last change it handled, a server without logical replication is refused with a clear message, and deleting a
/// trigger drops the slot it made.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class DatabaseChangeTriggerTests(ServicesWebApplicationFactory factory, ITestOutputHelper output, LogicalPostgresFixture postgres)
    : EventTriggerTestBase(factory, output), IClassFixture<LogicalPostgresFixture>
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(60);

    private EventTriggerSecrets Secrets() => new(new NamedSecretResolver(new Dictionary<string, string>
    {
        ["orders-db"] = postgres.Logical.GetConnectionString(),
        ["replica-db"] = postgres.Replica.GetConnectionString(),
    }));

    private static IOptions<EventTriggerOptions> Options() => Microsoft.Extensions.Options.Options.Create(new EventTriggerOptions { Enabled = true, AllowPrivateAddresses = true });

    private QueueTriggerRunner NewRunner()
    {
        var store = new EventTriggerStore(ScopeFactory, TimeProvider.System);

        return new QueueTriggerRunner(NewFirer(store), store, new QueueConsumerFactory(Secrets(), Options()), TimeProvider.System, NullLogger<QueueTriggerRunner>.Instance);
    }

    private async Task<int> ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(postgres.Logical.GetConnectionString());

        return await connection.ExecuteAsync(sql);
    }

    private async Task<T> ScalarAsync<T>(string sql, object args = null)
    {
        await using var connection = new NpgsqlConnection(postgres.Logical.GetConnectionString());

        return await connection.ExecuteScalarAsync<T>(sql, args);
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow + _wait;

        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Waited in vain for {what}.");

            await Task.Delay(250);
        }
    }

    private async Task<WorkflowTrigger> SeedChangeTriggerAsync(string table, string operations = null)
    {
        var json = $$"""{"connectionSecret":"orders-db","tables":["{{table}}"]{{(operations == null ? "" : $",\"operations\":{operations}")}},"maxConcurrentRuns":100}""";
        var config = EventTriggerConfig.Parse(WorkflowTriggerKind.Database, JsonNode.Parse(json), out var errors);

        errors.Should().BeEmpty();

        return await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Database, config);
    }

    private async Task<string> SlotStateAsync(Guid triggerId)
        => await ScalarAsync<string>("SELECT CASE WHEN active THEN 'active' ELSE 'idle' END FROM pg_replication_slots WHERE slot_name = @name", new { name = $"milvaion_{triggerId:N}" });

    [Fact]
    public async Task Changes_ShouldStartRuns_GoOnFromTheLastHandled_AndTheSlotShouldGoWithTheTrigger()
    {
        await InitializeAsync();

        var table = $"orders_{Guid.NewGuid():N}"[..20];

        await ExecuteAsync($"CREATE TABLE {table} (id int PRIMARY KEY, total numeric(10,2), paid boolean, meta jsonb, note text); CREATE TABLE {table}_other (id int PRIMARY KEY)");

        var trigger = await SeedChangeTriggerAsync(table);

        using (var cts = new CancellationTokenSource())
        {
            var running = NewRunner().RunAsync(await ReloadAsync(trigger.Id), Instance, cts.Token);

            // The slot is made when the trigger starts; changes from then on start runs.
            await UntilAsync(async () => await SlotStateAsync(trigger.Id) == "active", "the replication slot");

            await ExecuteAsync($$"""
                INSERT INTO {{table}} VALUES (1, 12.50, true, '{"tags":["a"]}', 'first');
                INSERT INTO {{table}}_other VALUES (1);
                BEGIN; UPDATE {{table}} SET total = 20 WHERE id = 1; DELETE FROM {{table}} WHERE id = 1; COMMIT;
                """);

            await UntilAsync(async () => (await RunsOfAsync(trigger.Id)).Count >= 3, "three runs");

            var inputs = (await RunsOfAsync(trigger.Id)).Select(r => JsonNode.Parse(r.Input)!).OrderBy(i => (string)i["lsn"]).ToList();

            inputs.Select(i => (string)i["operation"]).Should().Equal("insert", "update", "delete");
            inputs.Should().OnlyContain(i => (string)i["table"] == table && (string)i["schema"] == "public");

            var inserted = inputs[0]["row"]!;

            inserted["id"]!.GetValue<long>().Should().Be(1);
            inserted["total"]!.GetValue<decimal>().Should().Be(12.50m);
            inserted["paid"]!.GetValue<bool>().Should().BeTrue();
            inserted["meta"]!["tags"]![0]!.GetValue<string>().Should().Be("a");
            inserted["note"]!.GetValue<string>().Should().Be("first");

            ((string)inputs[1]["commitLsn"]).Should().Be((string)inputs[2]["commitLsn"], "the update and the delete were one transaction");
            inputs[2]["oldRow"]!["id"]!.GetValue<long>().Should().Be(1);

            // The place in the stream is kept once the changes were handled.
            await UntilAsync(async () => (await ReloadAsync(trigger.Id)).Watermark != null, "the watermark");

            await cts.CancelAsync();
            (await running).Should().BeNull();
        }

        (await SlotStateAsync(trigger.Id)).Should().Be("idle", "a trigger that stopped keeps its slot");

        // Written while the trigger was away: it is read when the trigger comes back, and nothing else again.
        await ExecuteAsync($"INSERT INTO {table} VALUES (2, 1, false, null, 'while away')");

        using (var cts = new CancellationTokenSource())
        {
            var running = NewRunner().RunAsync(await ReloadAsync(trigger.Id), Instance, cts.Token);

            await UntilAsync(async () => (await RunsOfAsync(trigger.Id)).Count >= 4, "the change made while away");
            await Task.Delay(TimeSpan.FromSeconds(3));

            var runs = await RunsOfAsync(trigger.Id);

            runs.Should().HaveCount(4);
            runs.Select(r => JsonNode.Parse(r.Input)!["row"]?["note"]?.GetValue<string>()).Should().Contain("while away");

            await cts.CancelAsync();
            await running;
        }

        // Deleting the trigger drops the slot and the publication it made.
        var resources = new EventTriggerResources(Secrets(), Options(), NullLogger<EventTriggerResources>.Instance);

        (await resources.ReleaseAsync(await ReloadAsync(trigger.Id), CancellationToken.None)).Should().BeNull();
        (await SlotStateAsync(trigger.Id)).Should().BeNull();
        (await ScalarAsync<long>("SELECT count(*) FROM pg_publication WHERE pubname = @name", new { name = $"milvaion_{trigger.Id:N}" })).Should().Be(0);
    }

    [Fact]
    public async Task OnlyTheChosenOperations_ShouldStartRuns()
    {
        await InitializeAsync();

        var table = $"items_{Guid.NewGuid():N}"[..20];

        await ExecuteAsync($"CREATE TABLE {table} (id int PRIMARY KEY, name text)");

        var trigger = await SeedChangeTriggerAsync(table, """["delete"]""");

        using var cts = new CancellationTokenSource();
        var running = NewRunner().RunAsync(await ReloadAsync(trigger.Id), Instance, cts.Token);

        await UntilAsync(async () => await SlotStateAsync(trigger.Id) == "active", "the replication slot");
        await ExecuteAsync($"INSERT INTO {table} VALUES (1, 'a'); UPDATE {table} SET name = 'b'; DELETE FROM {table}");
        await UntilAsync(async () => (await RunsOfAsync(trigger.Id)).Count >= 1, "a run");
        await Task.Delay(TimeSpan.FromSeconds(2));

        var runs = await RunsOfAsync(trigger.Id);

        runs.Should().ContainSingle();
        ((string)JsonNode.Parse(runs[0].Input)!["operation"]).Should().Be("delete");

        await cts.CancelAsync();
        await running;

        await new EventTriggerResources(Secrets(), Options(), NullLogger<EventTriggerResources>.Instance).ReleaseAsync(await ReloadAsync(trigger.Id), CancellationToken.None);
    }

    [Fact]
    public async Task AServerWithoutLogicalReplication_ShouldBeRefused_SayingWhatToChange()
    {
        await InitializeAsync();

        var config = EventTriggerConfig.Parse(WorkflowTriggerKind.Database, JsonNode.Parse("""{"connectionSecret":"replica-db","tables":["orders"]}"""), out _);
        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Database, config);

        var stopped = await NewRunner().RunAsync(await ReloadAsync(trigger.Id), Instance, CancellationToken.None);

        stopped.Should().Contain("wal_level").And.Contain("logical");
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("wal_level");
    }

    [Fact]
    public async Task ATableThatIsNotThere_ShouldBeNamed()
    {
        await InitializeAsync();

        var trigger = await SeedChangeTriggerAsync("no_such_table");

        var stopped = await NewRunner().RunAsync(await ReloadAsync(trigger.Id), Instance, CancellationToken.None);

        stopped.Should().Contain("no_such_table");
        (await SlotStateAsync(trigger.Id)).Should().BeNull("nothing is made for settings that cannot work");
    }
}
