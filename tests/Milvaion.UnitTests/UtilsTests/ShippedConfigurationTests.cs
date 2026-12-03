using FluentAssertions;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.UtilsTests;

/// <summary>
/// Safe defaults in the configuration files the images ship with.
/// </summary>
[Trait("Utils Unit Tests", "Shipped configuration defaults.")]
public class ShippedConfigurationTests
{
    private static JsonNode Read(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Milvaion.slnx")))
            directory = directory.Parent;

        directory.Should().NotBeNull("the tests run inside the repository");

        return JsonNode.Parse(File.ReadAllText(Path.Combine(directory!.FullName, relativePath)), documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
    }

    // MLV-API-08: no cross-origin access unless an install asks for it
    [Fact]
    public void Api_DefaultCorsPolicy_ShouldNotAllowEveryOrigin()
    {
        var cors = Read("src/Milvaion.Api/appsettings.json")["Cors"]!;
        var policy = cors["Policies"]![cors["DefaultPolicy"]!.GetValue<string>()]!;

        policy["Origins"]!.AsArray().Select(o => o!.GetValue<string>()).Should().NotContain(o => o.Equals("All", StringComparison.OrdinalIgnoreCase));
    }

    // MLV-API-05: the scraping endpoint is limited to local and private networks
    [Fact]
    public void Api_ScrapeAllowedNetworks_ShouldNotAllowEveryone()
        => Read("src/Milvaion.Api/appsettings.json")["MilvaionConfig"]!["OpenTelemetry"]!["ScrapeAllowedNetworks"]!.AsArray()
               .Select(n => n!.GetValue<string>()).Should().NotContain(["0.0.0.0/0", "::/0"]);

    // MLV-WRK-02 / MLV-WRK-11: the HTTP worker image blocks internal targets and risky job settings
    [Fact]
    public void HttpWorker_ShouldShipWithSafeSecuritySettings()
    {
        var security = Read("src/Workers/HttpWorker/appsettings.json")["HttpWorker"]!["Security"]!;

        security["BlockPrivateNetworks"]!.GetValue<bool>().Should().BeTrue();
        security["AllowIgnoreSslErrors"]!.GetValue<bool>().Should().BeFalse();
        security["AllowThumbprintCertificates"]!.GetValue<bool>().Should().BeFalse();
        security["AllowProxy"]!.GetValue<bool>().Should().BeFalse();
    }

    // MLV-WRK-06: the SQL worker's sample connection to Milvaion's own database is read-only
    [Fact]
    public void SqlWorker_SampleConnections_ShouldBeReadOnlyWithoutStoredProcedures()
    {
        foreach (var file in new[] { "src/Workers/SqlWorker/appsettings.json", "src/Workers/SqlWorker/appsettings.Development.json" })
        {
            foreach (var (name, connection) in Read(file)["SqlExecutorConfig"]!["Connections"]!.AsObject())
            {
                connection!["ReadOnly"]?.GetValue<bool>().Should().BeTrue($"{file}: {name}");
                connection["AllowStoredProcedures"]?.GetValue<bool>().Should().BeFalse($"{file}: {name}");
                connection["ConnectionString"]!.GetValue<string>().Should().NotContain("Username=postgres", $"{file}: {name}");
            }
        }
    }
}
