using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.KvDtos;
using Milvaion.Application.Features.KeyValue;
using Milvaion.Application.KeyValue;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The key/value API over HTTP and a real database: versions, expiry, limits, paging and permissions.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for the key/value controller.")]
public class KvControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/kv";

    private async Task<HttpClient> AdminAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        return await _factory.CreateClient().LoginAsync();
    }

    private static async Task<Response<KvEntryDto>> SetAsync(HttpClient client, string key, JsonNode value, string ns = null, long? ttl = null, long? expectedVersion = null)
        => await (await client.PutAsJsonAsync($"{_baseUrl}/entry", new SetKvEntryCommand { Namespace = ns, Key = key, Value = value, TtlSeconds = ttl, ExpectedVersion = expectedVersion })).Content.ReadFromJsonAsync<Response<KvEntryDto>>();

    private static async Task<Response<KvEntryDto>> GetAsync(HttpClient client, string key, string ns = null)
        => await (await client.GetAsync($"{_baseUrl}/entry?key={Uri.EscapeDataString(key)}" + (ns == null ? "" : $"&namespace={ns}"))).Content.ReadFromJsonAsync<Response<KvEntryDto>>();

    private static async Task<Response<KvEntryDto>> DeleteAsync(HttpClient client, string key, string ns = null, long? expectedVersion = null)
        => await (await client.DeleteAsync($"{_baseUrl}/entry?key={Uri.EscapeDataString(key)}" + (ns == null ? "" : $"&namespace={ns}") + (expectedVersion == null ? "" : $"&expectedVersion={expectedVersion}"))).Content.ReadFromJsonAsync<Response<KvEntryDto>>();

    private static async Task<ListResponse<KvEntryListDto>> ListAsync(HttpClient client, GetKvEntryListQuery query)
        => await (await client.PatchAsJsonAsync(_baseUrl, query)).Content.ReadFromJsonAsync<ListResponse<KvEntryListDto>>();

    /// <summary>Validation and rule errors come back as an answer with isSuccess false, or as a 4xx.</summary>
    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            return;

        (await response.Content.ReadFromJsonAsync<Response<KvEntryDto>>()).IsSuccess.Should().BeFalse();
    }

    private static string FirstMessage<T>(Response<T> response) => response.Messages?.FirstOrDefault()?.Message;

    #region Values and versions

    [Fact]
    public async Task Set_ThenGet_ShouldRoundTripAnyJson_AtVersionOne_ThenRiseWithEveryWrite()
    {
        var admin = await AdminAsync();

        var first = await SetAsync(admin, "state", JsonNode.Parse("""{"cursor":42,"tags":["a","b"],"nested":{"ok":true}}"""));

        first.IsSuccess.Should().BeTrue();
        first.Data.Version.Should().Be(1);
        first.Data.Namespace.Should().Be("default");
        first.Data.ValueType.Should().Be(KvValueType.Object);

        var read = await GetAsync(admin, "state");

        JsonNode.DeepEquals(read.Data.Value, JsonNode.Parse("""{"cursor":42,"tags":["a","b"],"nested":{"ok":true}}""")).Should().BeTrue();

        var second = await SetAsync(admin, "state", JsonValue.Create("plain text"));

        second.Data.Version.Should().Be(2);
        second.Data.ValueType.Should().Be(KvValueType.String);
    }

    [Theory]
    [InlineData("null", KvValueType.Null)]
    [InlineData("12.50", KvValueType.Number)]
    [InlineData("true", KvValueType.Boolean)]
    [InlineData("\"text\"", KvValueType.String)]
    [InlineData("[1,2,3]", KvValueType.Array)]
    public async Task Set_ShouldRecordTheJsonTypeOfTheValue(string json, KvValueType expected)
    {
        var admin = await AdminAsync();

        var response = await SetAsync(admin, "typed", JsonNode.Parse(json));

        response.IsSuccess.Should().BeTrue();
        response.Data.ValueType.Should().Be(expected);
    }

    [Fact]
    public async Task Set_WithAnExpectedVersion_ShouldConflictWhenItIsStale_AndReportTheCurrentEntry()
    {
        var admin = await AdminAsync();

        (await SetAsync(admin, "k", JsonValue.Create(1), expectedVersion: 0)).IsSuccess.Should().BeTrue("zero means only if absent");

        var absentAgain = await SetAsync(admin, "k", JsonValue.Create(2), expectedVersion: 0);

        absentAgain.IsSuccess.Should().BeFalse();
        FirstMessage(absentAgain).Should().StartWith("VersionConflict:");
        absentAgain.Data.Version.Should().Be(1);
        absentAgain.Data.Value!.GetValue<int>().Should().Be(1);

        var stale = await SetAsync(admin, "k", JsonValue.Create(3), expectedVersion: 9);

        FirstMessage(stale).Should().StartWith("VersionConflict:");
        (await GetAsync(admin, "k")).Data.Value!.GetValue<int>().Should().Be(1, "a refused write changes nothing");

        var ok = await SetAsync(admin, "k", JsonValue.Create(4), expectedVersion: 1);

        ok.IsSuccess.Should().BeTrue();
        ok.Data.Version.Should().Be(2);
    }

    [Fact]
    public async Task ParallelWritesWithTheSameExpectedVersion_ShouldLetExactlyOneWin()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "race", JsonValue.Create(0));

        var results = await Task.WhenAll(Enumerable.Range(1, 12).Select(i => SetAsync(admin, "race", JsonValue.Create(i), expectedVersion: 1)));

        results.Count(r => r.IsSuccess).Should().Be(1);
        results.Where(r => !r.IsSuccess).Should().OnlyContain(r => FirstMessage(r).StartsWith("VersionConflict:"));
        (await GetAsync(admin, "race")).Data.Version.Should().Be(2);
    }

    [Fact]
    public async Task Namespaces_ShouldKeepKeysApart_AndBeNormalizedToLowerCase()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "same", JsonValue.Create("in-orders"), "Orders");
        await SetAsync(admin, "same", JsonValue.Create("in-default"));

        (await GetAsync(admin, "same", "orders")).Data.Value!.GetValue<string>().Should().Be("in-orders");
        (await GetAsync(admin, "same", "ORDERS")).Data.Value!.GetValue<string>().Should().Be("in-orders");
        (await GetAsync(admin, "same")).Data.Value!.GetValue<string>().Should().Be("in-default");
        (await GetAsync(admin, "Same")).IsSuccess.Should().BeFalse("keys are case-sensitive");
    }

    #endregion

    #region Validation

    [Theory]
    [InlineData("")]
    [InlineData("-dash")]
    [InlineData("has space")]
    [InlineData("semi;colon")]
    [InlineData("ünicode")]
    [InlineData("../etc/passwd")]
    [InlineData("%00")]
    public async Task Set_WithAnInvalidKey_ShouldBeRefused_AndStoreNothing(string key)
    {
        var admin = await AdminAsync();

        var response = await admin.PutAsJsonAsync($"{_baseUrl}/entry", new SetKvEntryCommand { Key = key, Value = JsonValue.Create(1) });

        await AssertRefusedAsync(response);

        (await GetDbContext().KvEntries.AsNoTracking().CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("bad namespace")]
    [InlineData("-ns")]
    [InlineData("ns/slash")]
    [InlineData("ns:colon")]
    public async Task Set_WithAnInvalidNamespace_ShouldBeRefused(string ns)
    {
        var admin = await AdminAsync();

        var response = await admin.PutAsJsonAsync($"{_baseUrl}/entry", new SetKvEntryCommand { Namespace = ns, Key = "k", Value = JsonValue.Create(1) });

        await AssertRefusedAsync(response);
        (await GetDbContext().KvEntries.AsNoTracking().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task KeyAndNamespace_ShouldAcceptTheirMaximumLength_AndRefuseOneMore()
    {
        var admin = await AdminAsync();

        (await SetAsync(admin, new string('k', 200), JsonValue.Create(1), new string('n', 100))).IsSuccess.Should().BeTrue();

        await AssertRefusedAsync(await admin.PutAsJsonAsync($"{_baseUrl}/entry", new SetKvEntryCommand { Key = new string('k', 201), Value = JsonValue.Create(1) }));
        await AssertRefusedAsync(await admin.PutAsJsonAsync($"{_baseUrl}/entry", new SetKvEntryCommand { Namespace = new string('n', 101), Key = "k", Value = JsonValue.Create(1) }));
        (await GetDbContext().KvEntries.AsNoTracking().CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Set_OfAValueAtTheSizeLimit_ShouldPass_AndOneByteOverShouldBeRefused()
    {
        var admin = await AdminAsync();

        // A JSON string costs its characters plus two quotes.
        var atLimit = await SetAsync(admin, "fits", JsonValue.Create(new string('x', KvRules.MaxValueBytes - 2)));
        var over = await SetAsync(admin, "too-big", JsonValue.Create(new string('x', KvRules.MaxValueBytes - 1)));

        atLimit.IsSuccess.Should().BeTrue();
        atLimit.Data.Size.Should().Be(KvRules.MaxValueBytes);
        over.IsSuccess.Should().BeFalse();
        FirstMessage(over).Should().Contain("larger than 256 KB");
        (await GetAsync(admin, "too-big")).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Set_OfAMultiByteValueOverTheLimitInBytes_ShouldBeRefused_EvenWhenItHasFewCharacters()
    {
        var admin = await AdminAsync();

        // 100,000 three-byte characters is 300 KB.
        var response = await SetAsync(admin, "wide", JsonValue.Create(new string('€', 100_000)));

        response.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(KvRules.MaxTtlSeconds + 1)]
    public async Task Set_WithAnOutOfRangeTtl_ShouldBeRefused(long ttl)
    {
        var admin = await AdminAsync();

        await AssertRefusedAsync(await admin.PutAsJsonAsync($"{_baseUrl}/entry", new SetKvEntryCommand { Key = "k", Value = JsonValue.Create(1), TtlSeconds = ttl }));
        await AssertRefusedAsync(await admin.PutAsJsonAsync($"{_baseUrl}/entry", new SetKvEntryCommand { Key = "k", Value = JsonValue.Create(1), ExpectedVersion = -1 }));
        (await GetDbContext().KvEntries.AsNoTracking().CountAsync()).Should().Be(0);
    }

    #endregion

    #region Expiry

    [Fact]
    public async Task Ttl_ShouldSetTheExpiry_AndAZeroTtlShouldMeanNoExpiry()
    {
        var admin = await AdminAsync();

        var withTtl = await SetAsync(admin, "expiring", JsonValue.Create(1), ttl: 3600);
        var forever = await SetAsync(admin, "forever", JsonValue.Create(1), ttl: 0);

        withTtl.Data.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(1), TimeSpan.FromMinutes(1));
        forever.Data.ExpiresAt.Should().BeNull();
    }

    [Fact]
    public async Task AnExpiredEntry_ShouldDisappearFromGetListAndNamespaces_AndBeWritableAsIfAbsent()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "gone-soon", JsonValue.Create("old"), "temp", ttl: 3600);
        await SetAsync(admin, "stays", JsonValue.Create("kept"), "temp");

        var db = GetDbContext();
        await db.KvEntries.Where(e => e.Key == "gone-soon").ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpiresAt, DateTime.UtcNow.AddSeconds(-5)));

        var get = await GetAsync(admin, "gone-soon", "temp");

        get.IsSuccess.Should().BeFalse();
        FirstMessage(get).Should().StartWith("NotFound:");

        var list = await ListAsync(admin, new GetKvEntryListQuery { Namespace = "temp", PageNumber = 1, RowCount = 10 });

        list.Data.Should().ContainSingle().Which.Key.Should().Be("stays");

        var namespaces = await (await admin.GetAsync($"{_baseUrl}/namespaces")).Content.ReadFromJsonAsync<Response<List<KvNamespaceDto>>>();

        namespaces.Data.Should().ContainSingle(n => n.Namespace == "temp").Which.Count.Should().Be(1);

        var again = await SetAsync(admin, "gone-soon", JsonValue.Create("new"), "temp", expectedVersion: 0);

        again.IsSuccess.Should().BeTrue("only-if-absent succeeds over an expired entry");
        again.Data.Version.Should().BeGreaterThan(1, "the version keeps rising so an old reader cannot match it");
        again.Data.ExpiresAt.Should().BeNull();
    }

    [Fact]
    public async Task AnExpiredEntry_ShouldNotBeDeletable_ButAnIncrementShouldRestartItFromZero()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "counter", JsonValue.Create(100), ttl: 3600);
        await SetAsync(admin, "other", JsonValue.Create(1), ttl: 3600);

        var db = GetDbContext();
        await db.KvEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpiresAt, DateTime.UtcNow.AddSeconds(-5)));

        FirstMessage(await DeleteAsync(admin, "other")).Should().StartWith("NotFound:");

        var incremented = await admin.PostAsJsonAsync($"{_baseUrl}/entry/increment", new IncrementKvEntryCommand { Key = "counter", By = 2 });
        var body = await incremented.Content.ReadFromJsonAsync<Response<KvEntryDto>>();

        body.IsSuccess.Should().BeTrue();
        body.Data.Value!.GetValue<decimal>().Should().Be(2m, "an expired counter counts from 0 again");
    }

    #endregion

    #region Delete and increment

    [Fact]
    public async Task Delete_OfAMissingKey_ShouldBeANotFoundError_AndNotAFailureOfTheServer()
    {
        var admin = await AdminAsync();

        var response = await DeleteAsync(admin, "never-existed");

        response.IsSuccess.Should().BeFalse();
        FirstMessage(response).Should().StartWith("NotFound:");
    }

    [Fact]
    public async Task Delete_WithAWrongVersion_ShouldConflict_AndWithTheRightOneRemoveTheEntry()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "k", JsonValue.Create(1));
        await SetAsync(admin, "k", JsonValue.Create(2));

        var wrong = await DeleteAsync(admin, "k", expectedVersion: 1);

        FirstMessage(wrong).Should().StartWith("VersionConflict:");
        wrong.Data.Version.Should().Be(2);
        (await GetAsync(admin, "k")).IsSuccess.Should().BeTrue();

        (await DeleteAsync(admin, "k", expectedVersion: 2)).IsSuccess.Should().BeTrue();
        (await GetAsync(admin, "k")).IsSuccess.Should().BeFalse();
        FirstMessage(await DeleteAsync(admin, "k")).Should().StartWith("NotFound:");
    }

    [Fact]
    public async Task Increment_ShouldCountFromZero_AddDecimals_AndRefuseNonNumbers()
    {
        var admin = await AdminAsync();

        async Task<Response<KvEntryDto>> Increment(string key, decimal? by) => await (await admin.PostAsJsonAsync($"{_baseUrl}/entry/increment", new IncrementKvEntryCommand { Key = key, By = by })).Content.ReadFromJsonAsync<Response<KvEntryDto>>();

        (await Increment("hits", null)).Data.Value!.GetValue<decimal>().Should().Be(1m);
        (await Increment("hits", 2.5m)).Data.Value!.GetValue<decimal>().Should().Be(3.5m);
        (await Increment("hits", -3.5m)).Data.Value!.GetValue<decimal>().Should().Be(0m);

        await SetAsync(admin, "name", JsonValue.Create("Ada"));

        var refused = await Increment("name", 1);

        refused.IsSuccess.Should().BeFalse();
        FirstMessage(refused).Should().Contain("number");
    }

    [Fact]
    public async Task ParallelIncrements_ShouldNotLoseAnyUpdate()
    {
        var admin = await AdminAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => admin.PostAsJsonAsync($"{_baseUrl}/entry/increment", new IncrementKvEntryCommand { Key = "parallel" })));

        results.Should().OnlyContain(r => r.IsSuccessStatusCode);
        (await GetAsync(admin, "parallel")).Data.Value!.GetValue<int>().Should().Be(25);
    }

    #endregion

    #region List

    [Fact]
    public async Task List_ShouldPage_AndReportTheTotal()
    {
        var admin = await AdminAsync();

        for (var i = 0; i < 5; i++)
            await SetAsync(admin, $"key-{i}", JsonValue.Create(i));

        var first = await ListAsync(admin, new GetKvEntryListQuery { PageNumber = 1, RowCount = 2 });
        var last = await ListAsync(admin, new GetKvEntryListQuery { PageNumber = 3, RowCount = 2 });
        var beyond = await ListAsync(admin, new GetKvEntryListQuery { PageNumber = 4, RowCount = 2 });

        first.Data.Should().HaveCount(2);
        first.TotalDataCount.Should().Be(5);
        last.Data.Should().HaveCount(1);
        beyond.Data.Should().BeNullOrEmpty();

        var all = (await ListAsync(admin, new GetKvEntryListQuery { PageNumber = 1, RowCount = 3 })).Data.Concat((await ListAsync(admin, new GetKvEntryListQuery { PageNumber = 2, RowCount = 3 })).Data);

        all.Select(e => e.Key).Should().OnlyHaveUniqueItems().And.HaveCount(5);
    }

    [Fact]
    public async Task List_ShouldFilterByNamespace_AndSearchKeysLiterally()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "a_b", JsonValue.Create(1), "one");
        await SetAsync(admin, "axb", JsonValue.Create(2), "one");
        await SetAsync(admin, "a.b", JsonValue.Create(3), "one");
        await SetAsync(admin, "a_b", JsonValue.Create(4), "two");

        (await ListAsync(admin, new GetKvEntryListQuery { Namespace = "one", PageNumber = 1, RowCount = 10 })).Data.Should().HaveCount(3);
        (await ListAsync(admin, new GetKvEntryListQuery { Namespace = " TWO ", PageNumber = 1, RowCount = 10 })).Data.Should().ContainSingle().Which.Key.Should().Be("a_b");
        (await ListAsync(admin, new GetKvEntryListQuery { Namespace = "missing", PageNumber = 1, RowCount = 10 })).Data.Should().BeNullOrEmpty();

        (await ListAsync(admin, new GetKvEntryListQuery { Namespace = "one", SearchTerm = "a_b", PageNumber = 1, RowCount = 10 })).Data.Select(e => e.Key).Should().Equal("a_b");
        (await ListAsync(admin, new GetKvEntryListQuery { Namespace = "one", SearchTerm = "a%b", PageNumber = 1, RowCount = 10 })).Data.Should().BeNullOrEmpty("a percent sign is searched for, not taken as a wildcard");
        (await ListAsync(admin, new GetKvEntryListQuery { SearchTerm = "A_B", PageNumber = 1, RowCount = 10 })).Data.Should().HaveCount(2, "the search ignores case");
    }

    [Fact]
    public async Task List_ShouldCutLongValuesToAPreview_AndLeaveOutHugeOnes()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "long", JsonValue.Create(new string('x', 1000)));
        await SetAsync(admin, "huge", JsonValue.Create(new string('x', 5000)));
        await SetAsync(admin, "short", JsonValue.Create("s"));

        var items = (await ListAsync(admin, new GetKvEntryListQuery { PageNumber = 1, RowCount = 10 })).Data.ToDictionary(e => e.Key);

        items["long"].ValuePreview.Should().HaveLength(201).And.EndWith("…");
        items["short"].ValuePreview.Should().Be("\"s\"");
        items["long"].Size.Should().Be(1002);
        items["huge"].ValuePreview.Should().BeNull("values over 2 KB are not read for the list");
        items["huge"].Size.Should().Be(5002);
    }

    [Fact]
    public async Task Namespaces_ShouldCountLiveKeysPerNamespace_InOrder()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "a", JsonValue.Create(1), "zeta");
        await SetAsync(admin, "b", JsonValue.Create(1), "alpha");
        await SetAsync(admin, "c", JsonValue.Create(1), "alpha");

        var namespaces = await (await admin.GetAsync($"{_baseUrl}/namespaces")).Content.ReadFromJsonAsync<Response<List<KvNamespaceDto>>>();

        namespaces.Data.Should().Equal(new KvNamespaceDto("alpha", 2), new KvNamespaceDto("zeta", 1));
    }

    #endregion

    #region Permissions

    [Fact]
    public async Task EveryEndpoint_ShouldRequireSignIn_AndRefuseAUserWithoutPermissions()
    {
        using var anonymous = _factory.CreateClient();
        await SeedUserWithPermissionsAsync("nopermissionuser");
        var nobody = await _factory.CreateClient().LoginAsync("nopermissionuser");

        foreach (var client in new[] { anonymous, nobody })
        {
            var expected = client == anonymous ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;

            foreach (var request in Requests())
                (await client.SendAsync(request)).StatusCode.Should().Be(expected, $"{request.Method} {request.RequestUri}");
        }
    }

    [Fact]
    public async Task AReader_ShouldReadAndList_ButNotWriteOrDelete()
    {
        var admin = await AdminAsync();

        await SetAsync(admin, "k", JsonValue.Create(1));
        await SeedUserWithPermissionsAsync("kvreader", permissions: "KvStoreManagement.List");

        var reader = await _factory.CreateClient().LoginAsync("kvreader");

        (await GetAsync(reader, "k")).Data.Value!.GetValue<int>().Should().Be(1);
        (await ListAsync(reader, new GetKvEntryListQuery { PageNumber = 1, RowCount = 10 })).Data.Should().HaveCount(1);
        (await reader.GetAsync($"{_baseUrl}/namespaces")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await reader.PutAsJsonAsync($"{_baseUrl}/entry", new SetKvEntryCommand { Key = "k", Value = JsonValue.Create(2) })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reader.PostAsJsonAsync($"{_baseUrl}/entry/increment", new IncrementKvEntryCommand { Key = "k" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reader.DeleteAsync($"{_baseUrl}/entry?key=k")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetAsync(admin, "k")).Data.Value!.GetValue<int>().Should().Be(1);
    }

    [Fact]
    public async Task AWriterWithoutDelete_ShouldWriteAndIncrement_ButNotDeleteOrRead()
    {
        await SeedUserWithPermissionsAsync("kvwriter", permissions: "KvStoreManagement.Update");

        var writer = await _factory.CreateClient().LoginAsync("kvwriter");

        (await SetAsync(writer, "k", JsonValue.Create(1))).IsSuccess.Should().BeTrue();
        (await writer.PostAsJsonAsync($"{_baseUrl}/entry/increment", new IncrementKvEntryCommand { Key = "n" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await writer.DeleteAsync($"{_baseUrl}/entry?key=k")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await writer.GetAsync($"{_baseUrl}/entry?key=k")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task TheWriterOfAnEntry_ShouldBeRecordedAsItsUpdater()
    {
        await SeedUserWithPermissionsAsync("kvwriter", permissions: "KvStoreManagement.Update");

        var writer = await _factory.CreateClient().LoginAsync("kvwriter");

        (await SetAsync(writer, "who", JsonValue.Create(1))).Data.UpdatedBy.Should().Be("kvwriter");
    }

    private static IEnumerable<HttpRequestMessage> Requests()
    {
        yield return new HttpRequestMessage(HttpMethod.Patch, _baseUrl) { Content = JsonContent.Create(new { }) };
        yield return new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/namespaces");
        yield return new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/entry?key=k");
        yield return new HttpRequestMessage(HttpMethod.Put, $"{_baseUrl}/entry") { Content = JsonContent.Create(new { key = "k", value = 1 }) };
        yield return new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/entry/increment") { Content = JsonContent.Create(new { key = "k" }) };
        yield return new HttpRequestMessage(HttpMethod.Delete, $"{_baseUrl}/entry?key=k");
    }

    #endregion
}
