using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using System.Text;

namespace Milvaion.IntegrationTests.TestBase;

/// <summary>
/// A throwaway directory with two users, a service account and a group. Every password is a test value.
/// </summary>
public sealed class OpenLdapFixture : IAsyncLifetime
{
    public const string BaseDn = "dc=example,dc=org";
    public const string ServiceDn = $"cn=admin,{BaseDn}";
    public const string ServicePassword = "test-service-password";
    public const string UserPassword = "test-user-password";

    private const string _seed = $"""
        dn: ou=users,{BaseDn}
        objectClass: organizationalUnit
        ou: users

        dn: cn=jane,ou=users,{BaseDn}
        objectClass: inetOrgPerson
        cn: jane
        sn: Doe
        givenName: Jane
        mail: jane@example.org
        userPassword: {UserPassword}

        dn: cn=joe,ou=users,{BaseDn}
        objectClass: inetOrgPerson
        cn: joe
        sn: Doe
        userPassword: {UserPassword}

        dn: cn=operators,{BaseDn}
        objectClass: groupOfUniqueNames
        cn: operators
        uniqueMember: cn=jane,ou=users,{BaseDn}
        """;

    private readonly IContainer _container = new ContainerBuilder("osixia/openldap:1.5.0")
        .WithEnvironment("LDAP_DOMAIN", "example.org")
        .WithEnvironment("LDAP_ORGANISATION", "Example")
        .WithEnvironment("LDAP_ADMIN_PASSWORD", ServicePassword)
        .WithEnvironment("LDAP_TLS", "false")
        .WithPortBinding(389, assignRandomHostPort: true)
        .WithCleanUp(true)
        .Build();

    public string Host => _container.Hostname;

    public int Port => _container.GetMappedPublicPort(389);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        // The image restarts its server while it bootstraps, so an open port says nothing yet.
        var deadline = DateTime.UtcNow.AddSeconds(60);

        while ((await _container.ExecAsync(["ldapsearch", "-x", "-H", "ldap://localhost", "-D", ServiceDn, "-w", ServicePassword, "-b", BaseDn, "-s", "base"])).ExitCode != 0
               || !(await _container.GetLogsAsync()).Stderr.Contains("slapd starting"))
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The directory did not start.");

            await Task.Delay(500);
        }

        await ApplyAsync("ldapadd", _seed);
    }

    /// <summary>Puts jane in the group or takes her out. A group cannot be empty, so joe stands in.</summary>
    public Task SetOperatorAsync(string user) => ApplyAsync("ldapmodify", $"""
        dn: cn=operators,{BaseDn}
        changetype: modify
        replace: uniqueMember
        uniqueMember: cn={user},ou=users,{BaseDn}
        """);

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    private async Task ApplyAsync(string tool, string ldif)
    {
        await _container.CopyAsync(Encoding.UTF8.GetBytes(ldif.ReplaceLineEndings("\n") + "\n"), "/tmp/change.ldif");

        var result = await _container.ExecAsync([tool, "-x", "-H", "ldap://localhost", "-D", ServiceDn, "-w", ServicePassword, "-f", "/tmp/change.ldif"]);

        if (result.ExitCode != 0)
            throw new InvalidOperationException($"{tool} failed: {result.Stderr}");
    }
}
