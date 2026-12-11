using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Audit;
using Milvaion.Application.Features.AuditForwarders;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Net;
using System.Net.Http.Json;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using Xunit.Abstractions;
using WireResponse = WireMock.ResponseBuilders.Response;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The SIEM forwarder endpoints: saving, listing without secrets, keeping a secret across an update, the test button.
/// Destinations are WireMock servers on the loopback address. Saved forwarders are created disabled so the host's own audit pass never delivers to them.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for AuditForwardersController.")]
public class AuditForwardersControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/auditforwarders";
    private const string _secret = "Splunk 12345678-90ab-cdef-1234-567890abcdef";

    private readonly WireMockServer _siem = WireMockServer.Start();
    private readonly WireMockServer _other = WireMockServer.Start();

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();

        _siem.Stop();
        _siem.Dispose();
        _other.Stop();
        _other.Dispose();
    }

    private async Task<HttpClient> AdminAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        return await _factory.CreateClient().LoginAsync();
    }

    private object Http(string url = null, string name = "Splunk", bool enabled = false, string headerValue = _secret, string headerName = "Authorization", bool sendExisting = false, int type = 1, object settings = null) => new
    {
        type,
        name,
        enabled,
        sendExistingLogs = sendExisting,
        settings = settings ?? new { url = url ?? $"{_siem.Url}/ingest", httpFormat = 0, authHeaderName = headerName, authHeaderValue = headerValue, outcomes = new[] { 2 } }
    };

    private static async Task<Response<Guid>> TryCreateAsync(HttpClient client, object body)
        => await (await client.PostAsJsonAsync($"{_baseUrl}/forwarder", body)).Content.ReadFromJsonAsync<Response<Guid>>();

    private static async Task<Guid> CreateAsync(HttpClient client, object body)
    {
        var response = await TryCreateAsync(client, body);

        response.IsSuccess.Should().BeTrue(string.Join(' ', response.Messages?.Select(m => m.Message) ?? []));

        return response.Data;
    }

    private static async Task<Response<Guid>> TryUpdateAsync(HttpClient client, Guid id, string name, bool enabled, object settings)
        => await (await client.PutAsJsonAsync($"{_baseUrl}/forwarder", new { id, name, enabled, settings })).Content.ReadFromJsonAsync<Response<Guid>>();

    private static async Task<AuditForwarderListDto> ListAsync(HttpClient client)
        => (await client.GetFromJsonAsync<Response<AuditForwarderListDto>>(_baseUrl)).Data;

    private static async Task<Response<AuditForwarderTestResultDto>> TestAsync(HttpClient client, object body)
        => await (await client.PostAsJsonAsync($"{_baseUrl}/forwarder/test", body)).Content.ReadFromJsonAsync<Response<AuditForwarderTestResultDto>>();

    /// <summary>True when the call was refused: by status code, or by a body that says it did not succeed.</summary>
    private static async Task<bool> WasRefusedAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            return true;

        var body = await response.Content.ReadFromJsonAsync<Response<object>>();

        return body is null || !body.IsSuccess;
    }

    private static string Messages<T>(Response<T> response) => string.Join(' ', response.Messages?.Select(m => m.Message) ?? []);

    private void SiemAnswers(int status, WireMockServer server = null)
    {
        (server ?? _siem).Reset();
        (server ?? _siem).Given(Request.Create().WithPath("/ingest").UsingPost()).RespondWith(WireResponse.Create().WithStatusCode(status));
    }

    // ------------------------------------------------------------------ create and list

    [Fact]
    public async Task Create_ThenList_ShouldReturnTheSettings_WithoutTheSecret_AnywhereInTheResponse()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        var raw = await admin.GetStringAsync(_baseUrl);
        var list = await ListAsync(admin);

        raw.Should().NotContain(_secret).And.NotContain("12345678-90ab");

        list.EncryptionConfigured.Should().BeTrue();

        var forwarder = list.Forwarders.Should().ContainSingle().Subject;

        forwarder.Id.Should().Be(id);
        forwarder.Name.Should().Be("Splunk");
        forwarder.Enabled.Should().BeFalse();
        forwarder.HasAuthHeaderValue.Should().BeTrue();
        forwarder.Settings.AuthHeaderValue.Should().BeNull();
        forwarder.Settings.AuthHeaderName.Should().Be("Authorization");
        forwarder.Settings.Url.Should().Be($"{_siem.Url}/ingest");
        forwarder.Settings.Outcomes.Should().Equal(AuditOutcome.Failed);
        forwarder.LastError.Should().BeNull();
    }

    [Fact]
    public async Task Create_ShouldStoreTheSettingsEncrypted()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        var stored = await GetDbContext().AuditForwarders.AsNoTracking().SingleAsync(f => f.Id == id);

        stored.EncryptedSettings.Should().NotContain(_secret).And.NotContain("siem").And.NotContain("Authorization");
        stored.KeyId.Should().NotBeNullOrEmpty();
        stored.NormalizedName.Should().Be("splunk");

        var cipher = _serviceProvider.GetRequiredService<ISecretCipher>();

        AuditForwarderRules.Decrypt(cipher, stored).AuthHeaderValue.Should().Be(_secret);
    }

    [Theory]
    [InlineData(false, 0, 7)]
    [InlineData(true, 0, 7)]
    public async Task Create_ShouldStartAtTheEndOfTheLog_UnlessExistingLogsAreWanted(bool sendExisting, long expectedWhenExisting, long expectedFromNow)
    {
        var admin = await AdminAsync();
        var db = GetDbContext();

        db.ActivityLogs.Add(new ActivityLog { UserName = "x", Activity = UserActivity.Login, ActivityDate = DateTimeOffset.UtcNow, ChainIndex = 7, Hash = "h", Details = "{}" });
        await db.SaveChangesAsync();

        var id = await CreateAsync(admin, Http(sendExisting: sendExisting));
        var list = await ListAsync(admin);
        var forwarder = list.Forwarders.Single(f => f.Id == id);

        list.LastChainIndex.Should().Be(7);
        forwarder.LastForwardedChainIndex.Should().Be(sendExisting ? expectedWhenExisting : expectedFromNow);
        forwarder.Lag.Should().Be(sendExisting ? 7 : 0);
    }

    [Fact]
    public async Task Create_WithTheSameNameInAnotherCase_ShouldBeRefused()
    {
        var admin = await AdminAsync();

        await CreateAsync(admin, Http(name: "Splunk"));

        var second = await TryCreateAsync(admin, Http(name: "SPLUNK"));

        second.IsSuccess.Should().BeFalse();
        (await ListAsync(admin)).Forwarders.Should().HaveCount(1);
    }

    [Theory]
    [InlineData("name", "")]
    [InlineData("name", "   ")]
    [InlineData("name", ";drop")]
    [InlineData("url", "not a url")]
    [InlineData("url", "ftp://siem.example.com/")]
    [InlineData("url", "https://user:pw@siem.example.com/")]
    [InlineData("headerName", "Bad Header")]
    [InlineData("headerValue", "ok\r\nX-Injected: 1")]
    public async Task Create_WithInvalidInput_ShouldBeRefused_AndSaveNothing(string field, string value)
    {
        var admin = await AdminAsync();
        var body = field switch
        {
            "name" => Http(name: value),
            "url" => Http(url: value),
            "headerName" => Http(headerName: value),
            _ => Http(headerValue: value)
        };

        var response = await admin.PostAsJsonAsync($"{_baseUrl}/forwarder", body);

        (await WasRefusedAsync(response)).Should().BeTrue();

        (await ListAsync(admin)).Forwarders.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WithoutSettings_ShouldBeRefused()
    {
        var admin = await AdminAsync();

        var response = await admin.PostAsJsonAsync($"{_baseUrl}/forwarder", new { type = 1, name = "x", enabled = false });

        (await ListAsync(admin)).Forwarders.Should().BeEmpty();
        (await WasRefusedAsync(response)).Should().BeTrue();
    }

    [Fact]
    public async Task Create_WithAnUnknownType_ShouldBeRefused()
    {
        var admin = await AdminAsync();
        var response = await TryCreateAsync(admin, Http(type: 99));

        response.IsSuccess.Should().BeFalse();
        (await ListAsync(admin)).Forwarders.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_Syslog_WithABadPort_ShouldBeRefused_AndAGoodOneSaved()
    {
        var admin = await AdminAsync();

        var bad = await admin.PostAsJsonAsync($"{_baseUrl}/forwarder", new { type = 0, name = "syslog", enabled = false, settings = new { host = "siem.example.com", port = 70000, protocol = 2, format = 0, facility = 13, appName = "milvaion" } });

        (await WasRefusedAsync(bad)).Should().BeTrue();

        var good = await CreateAsync(admin, new { type = 0, name = "syslog", enabled = false, settings = new { host = "siem.example.com", port = 6514, protocol = 2, format = 1, facility = 13, appName = "milvaion", url = "https://leftover.example.com", authHeaderValue = "leftover-secret" } });
        var forwarder = (await ListAsync(admin)).Forwarders.Single(f => f.Id == good);

        forwarder.Settings.Url.Should().BeNull("fields of another type are not kept");
        forwarder.HasAuthHeaderValue.Should().BeFalse();
        forwarder.Settings.Format.Should().Be(SyslogFormat.Leef);
    }

    [Fact]
    public async Task List_WhenTheKeyOfAForwarderIsGone_ShouldShowItWithoutSettings_NotFail()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());
        var db = GetDbContext();

        await db.AuditForwarders.Where(f => f.Id == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.KeyId, "retired"));

        var forwarder = (await ListAsync(admin)).Forwarders.Single();

        forwarder.Settings.Should().BeNull();
        forwarder.HasAuthHeaderValue.Should().BeFalse();
        forwarder.Name.Should().Be("Splunk");
    }

    [Fact]
    public async Task List_ShouldBeOrderedByName()
    {
        var admin = await AdminAsync();

        await CreateAsync(admin, Http(name: "Zeta"));
        await CreateAsync(admin, Http(name: "Alpha"));
        await CreateAsync(admin, Http(name: "Mid"));

        (await ListAsync(admin)).Forwarders.Select(f => f.Name).Should().Equal("Alpha", "Mid", "Zeta");
    }

    // ------------------------------------------------------------------ update

    [Fact]
    public async Task Update_WithABlankHeaderValue_ShouldKeepTheStoredSecret_AndTheCursor()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());
        var db = GetDbContext();

        await db.AuditForwarders.Where(f => f.Id == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.LastForwardedChainIndex, 42L).SetProperty(f => f.ConsecutiveFailures, 3));

        var update = await TryUpdateAsync(admin, id, "Splunk renamed", false, new { url = $"{_siem.Url}/ingest", httpFormat = 1, authHeaderName = "Authorization", authHeaderValue = "" });

        update.IsSuccess.Should().BeTrue(Messages(update));

        var forwarder = (await ListAsync(admin)).Forwarders.Single();

        forwarder.Name.Should().Be("Splunk renamed");
        forwarder.HasAuthHeaderValue.Should().BeTrue();
        forwarder.Settings.HttpFormat.Should().Be(HttpAuditFormat.JsonLines);
        forwarder.LastForwardedChainIndex.Should().Be(42, "the delivery state belongs to the forwarding service");
        forwarder.ConsecutiveFailures.Should().Be(3);

        var stored = await GetDbContext().AuditForwarders.AsNoTracking().SingleAsync();

        AuditForwarderRules.Decrypt(_serviceProvider.GetRequiredService<ISecretCipher>(), stored).AuthHeaderValue.Should().Be(_secret);
    }

    [Fact]
    public async Task Update_PointingTheForwarderAtAnotherHost_WithABlankValue_ShouldNotCarryTheSecretOver()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        var update = await TryUpdateAsync(admin, id, "Splunk", false, new { url = $"{_other.Url}/ingest", httpFormat = 0, authHeaderName = "Authorization", authHeaderValue = "" });

        update.IsSuccess.Should().BeTrue(Messages(update));

        (await ListAsync(admin)).Forwarders.Single().HasAuthHeaderValue.Should().BeFalse("the credential must not reach a host it was not entered for");

        var stored = await GetDbContext().AuditForwarders.AsNoTracking().SingleAsync();

        AuditForwarderRules.Decrypt(_serviceProvider.GetRequiredService<ISecretCipher>(), stored).AuthHeaderValue.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Update_WithANewHeaderValue_ShouldReplaceTheSecret()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        await TryUpdateAsync(admin, id, "Splunk", false, new { url = $"{_siem.Url}/ingest", authHeaderName = "Authorization", authHeaderValue = "Bearer rotated" });

        var stored = await GetDbContext().AuditForwarders.AsNoTracking().SingleAsync();

        AuditForwarderRules.Decrypt(_serviceProvider.GetRequiredService<ISecretCipher>(), stored).AuthHeaderValue.Should().Be("Bearer rotated");
    }

    [Fact]
    public async Task Update_OfAnUnknownForwarder_ShouldFail()
    {
        var admin = await AdminAsync();

        var response = await TryUpdateAsync(admin, Guid.NewGuid(), "x", false, new { url = $"{_siem.Url}/ingest" });

        response.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Update_ToTheNameOfAnotherForwarder_ShouldFail_ButKeepingItsOwnNameIsFine()
    {
        var admin = await AdminAsync();
        var first = await CreateAsync(admin, Http(name: "First"));

        await CreateAsync(admin, Http(name: "Second"));

        var settings = new { url = $"{_siem.Url}/ingest", authHeaderName = "Authorization", authHeaderValue = "v" };

        (await TryUpdateAsync(admin, first, "second", false, settings)).IsSuccess.Should().BeFalse();
        (await TryUpdateAsync(admin, first, "FIRST", false, settings)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Update_WithAnInvalidUrl_ShouldFail_AndLeaveTheStoredSettingsAlone()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        var response = await TryUpdateAsync(admin, id, "Splunk", false, new { url = "ftp://nope", authHeaderName = "Authorization", authHeaderValue = "" });

        response.IsSuccess.Should().BeFalse();
        (await ListAsync(admin)).Forwarders.Single().Settings.Url.Should().Be($"{_siem.Url}/ingest");
    }

    // ------------------------------------------------------------------ delete

    [Fact]
    public async Task Delete_ShouldRemoveTheForwarder_AndFailForAnUnknownOne()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        var removed = await (await admin.DeleteAsync($"{_baseUrl}/forwarder?ForwarderId={id}")).Content.ReadFromJsonAsync<Response<Guid>>();

        removed.IsSuccess.Should().BeTrue();
        (await ListAsync(admin)).Forwarders.Should().BeEmpty();

        var again = await (await admin.DeleteAsync($"{_baseUrl}/forwarder?ForwarderId={id}")).Content.ReadFromJsonAsync<Response<Guid>>();

        again.IsSuccess.Should().BeFalse();
    }

    // ------------------------------------------------------------------ test button

    [Fact]
    public async Task Test_WithUnsavedSettings_ShouldSendOneEventWithTheCredential_AndReportSuccess()
    {
        var admin = await AdminAsync();

        SiemAnswers(200);

        var result = await TestAsync(admin, new { type = 1, settings = new { url = $"{_siem.Url}/ingest", httpFormat = 2, authHeaderName = "Authorization", authHeaderValue = _secret } });

        result.IsSuccess.Should().BeTrue(Messages(result));
        result.Data.Success.Should().BeTrue();
        result.Data.Error.Should().BeNull();

        var call = _siem.LogEntries.Should().ContainSingle().Subject;

        call.RequestMessage.Headers["Authorization"].Should().Equal(_secret);
        call.RequestMessage.Body.Should().Contain("TestAuditForwarder").And.Contain("milvaion:audit");
    }

    [Theory]
    [InlineData(500, "500")]
    [InlineData(429, "429")]
    [InlineData(401, "401")]
    public async Task Test_WhenTheDestinationRefuses_ShouldSayWhy_WithoutTheCredential(int status, string expected)
    {
        var admin = await AdminAsync();

        SiemAnswers(status);

        var result = await TestAsync(admin, new { type = 1, settings = new { url = $"{_siem.Url}/ingest", authHeaderName = "Authorization", authHeaderValue = _secret } });

        result.IsSuccess.Should().BeTrue("the call worked; the destination did not");
        result.Data.Success.Should().BeFalse();
        result.Data.Error.Should().Contain($"HTTP {expected}").And.NotContain(_secret);
    }

    [Fact]
    public async Task Test_WhenNothingListens_ShouldReportAConnectionFailure()
    {
        var admin = await AdminAsync();
        var dead = WireMockServer.Start();
        var url = dead.Url;

        dead.Stop();
        dead.Dispose();

        var result = await TestAsync(admin, new { type = 1, settings = new { url = $"{url}/ingest" } });

        result.Data.Success.Should().BeFalse();
        result.Data.Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Test_ThroughASavedForwarder_WithNoNewSettings_ShouldUseTheStoredCredential()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        SiemAnswers(200);

        var result = await TestAsync(admin, new { forwarderId = id });

        result.Data.Success.Should().BeTrue();
        _siem.LogEntries.Single().RequestMessage.Headers["Authorization"].Should().Equal(_secret);
    }

    [Fact]
    public async Task Test_ThroughASavedForwarder_WithABlankValueAndTheSameHost_ShouldStillUseTheStoredCredential()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        SiemAnswers(200);

        var result = await TestAsync(admin, new { forwarderId = id, settings = new { url = $"{_siem.Url}/ingest", authHeaderName = "Authorization", authHeaderValue = "" } });

        result.Data.Success.Should().BeTrue();
        _siem.LogEntries.Single().RequestMessage.Headers["Authorization"].Should().Equal(_secret);
    }

    [Fact]
    public async Task Test_ThroughASavedForwarder_WithAnotherHostAndABlankValue_ShouldNotSendTheStoredCredentialThere()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, Http());

        SiemAnswers(200, _other);

        var result = await TestAsync(admin, new { forwarderId = id, settings = new { url = $"{_other.Url}/ingest", authHeaderName = "Authorization", authHeaderValue = "" } });

        result.Data.Success.Should().BeTrue();

        var call = _other.LogEntries.Should().ContainSingle().Subject;

        call.RequestMessage.Headers.Should().NotContainKey("Authorization");
        call.RequestMessage.Body.Should().NotContain(_secret);
    }

    [Fact]
    public async Task Test_WithAnUnknownSavedForwarder_ShouldFail()
    {
        var admin = await AdminAsync();

        (await TestAsync(admin, new { forwarderId = Guid.NewGuid() })).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Test_WithNeitherAForwarderNorAType_ShouldFail()
    {
        var admin = await AdminAsync();

        (await TestAsync(admin, new { })).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Test_WithAnInvalidUrl_ShouldFailValidation_WithoutCallingOut()
    {
        var admin = await AdminAsync();

        var result = await TestAsync(admin, new { type = 1, settings = new { url = "file:///etc/passwd" } });

        result.IsSuccess.Should().BeFalse();
        _siem.LogEntries.Should().BeEmpty();
    }

    [Fact]
    public async Task Test_ShouldNotWriteAnAuditRowWithTheCredential()
    {
        var admin = await AdminAsync();

        SiemAnswers(200);
        await TestAsync(admin, new { type = 1, settings = new { url = $"{_siem.Url}/ingest", authHeaderName = "Authorization", authHeaderValue = _secret } });
        await CreateAsync(admin, Http());

        // The audit rows are written as the requests finish; give the writer a moment.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        List<ActivityLog> rows;

        do
        {
            rows = await GetDbContext().ActivityLogs.IgnoreQueryFilters().AsNoTracking().ToListAsync();

            if (rows.Any(r => r.Activity == UserActivity.CreateAuditForwarder))
                break;

            await Task.Delay(200);
        }
        while (DateTime.UtcNow < deadline);

        rows.Should().Contain(r => r.Activity == UserActivity.CreateAuditForwarder);
        rows.Select(r => r.Details ?? "").Should().OnlyContain(d => !d.Contains(_secret) && !d.Contains("12345678-90ab"));
    }

    // ------------------------------------------------------------------ permissions

    [Fact]
    public async Task User_WithoutAnyForwarderPermission_ShouldBeForbiddenEverywhere()
    {
        await SeedUserWithPermissionsAsync("nobody");

        var client = await _factory.CreateClient().LoginAsync("nobody");

        (await client.GetAsync(_baseUrl)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync($"{_baseUrl}/forwarder", Http())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PutAsJsonAsync($"{_baseUrl}/forwarder", new { id = Guid.NewGuid(), name = "x", settings = new { url = "https://a.example.com" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync($"{_baseUrl}/forwarder/test", new { type = 1, settings = new { url = "https://a.example.com" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.DeleteAsync($"{_baseUrl}/forwarder?ForwarderId={Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task User_WithOnlyTheListPermission_ShouldSeeForwarders_ButNotChangeOrTestThem()
    {
        var admin = await AdminAsync();

        await CreateAsync(admin, Http());
        await SeedUserWithPermissionsAsync("viewer", permissions: PermissionCatalog.AuditForwarderManagement.List);

        var viewer = await _factory.CreateClient().LoginAsync("viewer");

        (await viewer.GetAsync(_baseUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.GetStringAsync(_baseUrl)).Should().NotContain(_secret);
        (await viewer.PostAsJsonAsync($"{_baseUrl}/forwarder", Http(name: "Other"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync($"{_baseUrl}/forwarder/test", new { type = 1, settings = new { url = $"{_siem.Url}/ingest" } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.DeleteAsync($"{_baseUrl}/forwarder?ForwarderId={Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Anonymous_ShouldBeUnauthorized()
        => (await _factory.CreateClient().GetAsync(_baseUrl)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
}
