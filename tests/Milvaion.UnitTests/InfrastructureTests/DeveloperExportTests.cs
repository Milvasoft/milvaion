using FluentAssertions;
using Milvaion.Domain;
using Milvaion.Infrastructure.Services;
using Newtonsoft.Json;

namespace Milvaion.UnitTests.InfrastructureTests;

/// <summary>
/// MLV-INF-10: the developer export writes users to disk without their password hash or security stamp.
/// </summary>
[Trait("Infrastructure Unit Tests", "Developer export.")]
public class DeveloperExportTests
{
    [Fact]
    public void ExportedUser_ShouldNotCarryCredentials()
    {
        var user = new User { UserName = "exported.user", PasswordHash = "AQAAAAhash", SecurityStamp = "stamp-123" };

        var json = JsonConvert.SerializeObject(user, new JsonSerializerSettings { ContractResolver = new CredentialFreeContractResolver(), ReferenceLoopHandling = ReferenceLoopHandling.Ignore });

        json.Should().Contain("exported.user").And.NotContain("AQAAAAhash").And.NotContain("stamp-123");
    }
}
