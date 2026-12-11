using ClosedXML.Excel;
using FluentAssertions;
using Milvaion.Application.Dtos.ExportDtos;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The Excel export of the user list over HTTP: what the workbook holds, what special characters do to it, and who may export.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for the export endpoint.")]
public class ExportsControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _url = $"{GlobalConstant.RoutePrefix}/v1.0/exports/export";
    private const string _excel = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private async Task<HttpClient> AdminAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        return await _factory.CreateClient().LoginAsync();
    }

    private static HttpContent Body(string json) => new StringContent(json, Encoding.UTF8, "application/json");

    private static async Task<XLWorkbook> OpenAsync(HttpResponseMessage response) => new(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));

    private async Task SeedUserAsync(string userName, string name, string surname, string email)
    {
        var db = GetDbContext();
        var user = new User
        {
            UserName = userName,
            NormalizedUserName = userName.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            Name = name,
            Surname = surname,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername,
            EmailConfirmed = true,
        };

        db.Users.Add(user);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Export_OfUsers_ShouldReturnAValidWorkbook_WithAHeaderRowAndOneRowPerUser()
    {
        var admin = await AdminAsync();

        await SeedUserAsync("ada", "Ada", "Lovelace", "ada@example.com");

        var response = await admin.PostAsync(_url, Body("""{"exportType":1,"listRequest":{"pageNumber":1,"rowCount":50}}"""));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(_excel);
        response.Content.Headers.ContentDisposition!.FileName.Should().EndWith(".xlsx");

        using var workbook = await OpenAsync(response);
        var sheet = workbook.Worksheets.Single();
        var rows = sheet.RangeUsed().RowsUsed().ToList();

        rows.Should().HaveCount(3, "a header, the root user and ada");
        rows[0].Cells().Should().OnlyContain(c => c.Style.Font.Bold);

        var text = string.Join("|", rows.SelectMany(r => r.Cells().Select(c => c.GetString())));

        text.Should().Contain("ada@example.com").And.Contain("Lovelace");
        text.Should().NotContain("PasswordHash", "only the columns of the list are exported");
    }

    [Fact]
    public async Task Export_ShouldNotTurnSpecialCharactersIntoFormulasOrBreakTheWorkbook()
    {
        var admin = await AdminAsync();

        await SeedUserAsync("formula", "=1+1", "\"Quote\", comma; <b>bold</b>", "+cmd@example.com");
        await SeedUserAsync("multiline", "line one\nline two", "tab\there", "@sum@example.com");
        await SeedUserAsync("unicode", "Buğra Köşen", "日本語 🚀", "u@example.com");

        var response = await admin.PostAsync(_url, Body("""{"exportType":1,"listRequest":{"pageNumber":1,"rowCount":50}}"""));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var workbook = await OpenAsync(response);
        var cells = workbook.Worksheets.Single().CellsUsed().ToList();

        cells.Should().NotContain(c => c.HasFormula, "a value that starts with '=' must stay text");

        var values = cells.Select(c => c.GetString()).ToList();

        values.Should().Contain("=1+1");
        values.Should().Contain("\"Quote\", comma; <b>bold</b>");
        values.Should().Contain("line one\nline two");
        values.Should().Contain("Buğra Köşen").And.Contain("日本語 🚀");
        cells.Where(c => c.GetString() == "=1+1").Should().OnlyContain(c => c.DataType == XLDataType.Text);
    }

    [Fact]
    public async Task Export_OfNoMatchingRows_ShouldAnswerWithAMessageInsteadOfAnEmptyFile()
    {
        var admin = await AdminAsync();

        var response = await admin.PostAsync(_url, Body("""{"exportType":1,"listRequest":{"pageNumber":1,"rowCount":50,"filtering":{"criterias":[{"filterBy":"userName","value":"nobody-has-this-name","type":0}]}}}"""));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");

        var body = await response.Content.ReadFromJsonAsync<Response<ExportResult>>();

        body.IsSuccess.Should().BeFalse();
        body.Data.Should().BeNull();
        body.Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task Export_WithoutAListRequest_ShouldUseTheDefaultQuery()
    {
        var admin = await AdminAsync();

        var response = await admin.PostAsync(_url, Body("""{"exportType":1}"""));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(_excel);
    }

    [Fact]
    public async Task Export_ShouldHonourThePageSize()
    {
        var admin = await AdminAsync();

        await SeedUserAsync("u1", "One", "Page", "u1@example.com");
        await SeedUserAsync("u2", "Two", "Page", "u2@example.com");

        var response = await admin.PostAsync(_url, Body("""{"exportType":1,"listRequest":{"pageNumber":1,"rowCount":2}}"""));

        using var workbook = await OpenAsync(response);

        workbook.Worksheets.Single().RangeUsed().RowsUsed().Should().HaveCount(3, "a header and two rows");
    }

    [Theory]
    [InlineData("""{"exportType":0}""")]
    [InlineData("""{"exportType":99}""")]
    [InlineData("""{"exportType":-1}""")]
    public async Task Export_OfAnUnknownType_ShouldBeRefusedWithoutAFile(string json)
    {
        var admin = await AdminAsync();

        var response = await admin.PostAsync(_url, Body(json));

        response.Content.Headers.ContentType?.MediaType.Should().NotBe(_excel);

        if (response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadFromJsonAsync<Response<ExportResult>>();

            body.IsSuccess.Should().BeFalse();
            body.Data.Should().BeNull();
        }
        else
        {
            response.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        }
    }

    [Fact]
    public async Task Export_ShouldRequireSignIn_AndTheListPermissionOfTheExportedData()
    {
        using var anonymous = _factory.CreateClient();

        (await anonymous.PostAsync(_url, Body("""{"exportType":1}"""))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        await SeedUserWithPermissionsAsync("nopermissionuser");
        var nobody = await _factory.CreateClient().LoginAsync("nopermissionuser");

        var refused = await nobody.PostAsync(_url, Body("""{"exportType":1}"""));

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        refused.Content.Headers.ContentType?.MediaType.Should().NotBe(_excel);
    }

    [Fact]
    public async Task Export_ByAUserWithTheListPermission_ShouldWork()
    {
        await SeedUserWithPermissionsAsync("userlister", permissions: "UserManagement.List");
        var lister = await _factory.CreateClient().LoginAsync("userlister");

        var response = await lister.PostAsync(_url, Body("""{"exportType":1,"listRequest":{"pageNumber":1,"rowCount":10}}"""));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(_excel);
    }
}
