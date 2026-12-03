using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Infrastructure.Persistence;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The first-run setup, on a database that was seeded without a root password.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
public class SetupControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/setup";
    private const string _loginUrl = $"{GlobalConstant.RoutePrefix}/v1.0/account/login";
    private const string _password = "Setup-Passw0rd!";

    private static int _address;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        await new DatabaseMigrator(_serviceProvider).SeedDefaultDataAsync();
    }

    [Fact]
    public async Task Setup_WithTheToken_SetsThePasswordOnce()
    {
        var client = NewClient();
        var token = await IssueAsync();

        (await client("GET", $"{_baseUrl}/status", null)).Data.Should().BeTrue();
        (await client("POST", _loginUrl, Login(string.Empty))).Success.Should().BeFalse();
        (await client("POST", _loginUrl, Login(_password))).Success.Should().BeFalse("there is no password yet");

        (await client("POST", $"{_baseUrl}/complete", new { token, password = _password, title = "Acme Jobs" })).Success.Should().BeTrue();

        (await client("POST", _loginUrl, Login(_password))).Success.Should().BeTrue();
        (await client("GET", $"{_baseUrl}/status", null)).Data.Should().BeFalse();
        (await _serviceProvider.GetRequiredService<ISettingsProvider>().GetAsync()).Branding.Title.Should().Be("Acme Jobs");

        // Second use, with the same token and with one that was issued in spite of everything.
        (await client("POST", $"{_baseUrl}/complete", new { token, password = "Other-Passw0rd!" })).Success.Should().BeFalse();
        (await IssueAsync()).Should().BeNull("there is an administrator");
        (await client("POST", _loginUrl, Login("Other-Passw0rd!"))).Success.Should().BeFalse();
        (await client("POST", _loginUrl, Login(_password))).Success.Should().BeTrue();
    }

    [Fact]
    public async Task Setup_WithAWrongToken_IsRefused()
    {
        var client = NewClient();
        var first = await IssueAsync();
        var second = await IssueAsync();

        foreach (var token in new[] { "wrong", string.Empty, new string('0', 32), first })
            (await client("POST", $"{_baseUrl}/complete", new { token, password = _password })).Success.Should().BeFalse();

        (await GetDbContext().Users.AsNoTracking().FirstAsync(u => u.UserName == GlobalConstant.RootUsername)).PasswordHash.Should().BeNull();

        // A password that is refused does not use the token up.
        (await client("POST", $"{_baseUrl}/complete", new { token = second, password = "short" })).Success.Should().BeFalse();
        (await client("POST", $"{_baseUrl}/complete", new { token = second, password = _password })).Success.Should().BeTrue();
    }

    [Fact]
    public async Task Setup_IsClosed_OnceThereIsAnotherAdministrator()
    {
        var token = await IssueAsync();
        var db = GetDbContext();
        var roleId = (await db.Roles.AsNoTracking().FirstAsync(r => r.Name == "SuperAdmin")).Id;

        db.Users.Add(new Domain.User { UserName = "from-sso", NormalizedUserName = "FROM-SSO", Email = string.Empty, NormalizedEmail = string.Empty, Name = "a", Surname = "b", RoleRelations = [new() { RoleId = roleId }] });
        await db.SaveChangesAsync();

        (await Setup().CompleteAsync(token, _password)).Should().BeFalse();
        (await Setup().IsRequiredAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Setup_RunBySeveralAtOnce_LetsOneThrough()
    {
        var token = await IssueAsync();
        var passwords = Enumerable.Range(0, 8).Select(i => $"Race-Passw0rd-{i}!").ToList();

        var results = await Task.WhenAll(passwords.Select(p => Task.Run(() => Setup().CompleteAsync(token, p))));

        results.Count(r => r).Should().Be(1);

        var client = NewClient();

        for (var i = 0; i < passwords.Count; i++)
            (await client("POST", _loginUrl, Login(passwords[i]))).Success.Should().Be(results[i], "the winner's password is the one that counts");
    }

    [Fact]
    public async Task Setup_IsRateLimited()
    {
        var client = NewClient();

        for (var i = 0; i < 10; i++)
            (await client("POST", $"{_baseUrl}/complete", new { token = "wrong", password = _password })).Status.Should().NotBe(HttpStatusCode.TooManyRequests);

        (await client("POST", $"{_baseUrl}/complete", new { token = "wrong", password = _password })).Status.Should().Be(HttpStatusCode.TooManyRequests);
        (await NewClient()("POST", $"{_baseUrl}/complete", new { token = "wrong", password = _password })).Status.Should().NotBe(HttpStatusCode.TooManyRequests, "another address has its own limit");
    }

    private static object Login(string password) => new { userName = GlobalConstant.RootUsername, password, deviceId = "setup-test" };

    private ISetupService Setup() => _factory.Services.CreateScope().ServiceProvider.GetRequiredService<ISetupService>();

    private Task<string> IssueAsync() => Setup().IssueTokenAsync();

    /// <summary>
    /// A client with an address of its own, because the limit is per address.
    /// </summary>
    private Func<string, string, object, Task<(HttpStatusCode Status, bool Success, bool Data)>> NewClient()
    {
        var address = new IPAddress([10, 9, 8, (byte)Interlocked.Increment(ref _address)]);

        return async (method, path, body) =>
        {
            var context = await _factory.Server.SendAsync(c =>
            {
                c.Connection.RemoteIpAddress = address;
                c.Request.Method = method;
                c.Request.Path = "/" + path.TrimStart('/');
                c.Request.ContentType = "application/json";

                if (body != null)
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(body);

                    c.Request.Body = new MemoryStream(bytes);
                    c.Request.ContentLength = bytes.Length;
                }
            });

            using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);

            var text = await reader.ReadToEndAsync();
            var status = (HttpStatusCode)context.Response.StatusCode;

            if (!text.StartsWith('{'))
                return (status, false, false);

            var root = JsonDocument.Parse(text).RootElement;
            var success = root.TryGetProperty("isSuccess", out var s) && s.ValueKind == JsonValueKind.True;

            return (status, success, root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.True);
        };
    }
}
