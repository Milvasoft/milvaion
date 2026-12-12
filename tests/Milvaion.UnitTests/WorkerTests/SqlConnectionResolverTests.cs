using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using SqlWorker.Jobs;
using SqlWorker.Options;
using SqlWorker.Services;

namespace Milvaion.UnitTests.WorkerTests;

[Trait("SQL Worker", "Which connection a job uses: a configured one or its own connection string.")]
public class SqlConnectionResolverTests
{
    private static Resolver Factory(bool allowConnectionStrings = true, SqlConnectionConfig defaults = null) => new(new SqlWorkerOptions
    {
        Connections = new() { ["Reports"] = new SqlConnectionConfig { ConnectionString = "Host=reports", Provider = SqlProviderType.PostgreSql, ReadOnly = true } },
        AllowConnectionStrings = allowConnectionStrings,
        ConnectionStringDefaults = defaults ?? new SqlConnectionConfig(),
    });

    private sealed record Resolver(SqlWorkerOptions Options)
    {
        public SqlConnectionConfig Resolve(SqlJobData jobData) => SqlConnectionResolver.Resolve(Options, jobData);
    }

    [Fact]
    public void JobData_ShouldReadTheProviderByName_AsTheWorkflowFormWritesIt()
        => System.Text.Json.JsonSerializer.Deserialize<SqlJobData>("""{"ConnectionString":"Host=x","Provider":"PostgreSql","Query":"SELECT 1"}""")
                 .Provider.Should().Be(SqlProviderType.PostgreSql);

    [Fact]
    public void Resolve_ShouldUseTheConfiguredConnection_WhenOneIsNamed()
        => Factory().Resolve(new SqlJobData { ConnectionName = "Reports", ConnectionString = "Host=other", Provider = SqlProviderType.MySql })
                    .ConnectionString.Should().Be("Host=reports");

    [Fact]
    public void Resolve_ShouldRefuseAnUnknownName()
        => FluentActions.Invoking(() => Factory().Resolve(new SqlJobData { ConnectionName = "Nope" })).Should().Throw<PermanentJobException>().WithMessage("*Reports*");

    [Fact]
    public void Resolve_ShouldUseTheConnectionString_WithTheDefaultGuardrails()
    {
        var config = Factory(defaults: new SqlConnectionConfig { MaxRowsHardLimit = 500, AllowStoredProcedures = false })
            .Resolve(new SqlJobData { ConnectionString = "Server=orders;Database=Shop", Provider = SqlProviderType.SqlServer });

        config.ConnectionString.Should().Be("Server=orders;Database=Shop");
        config.Provider.Should().Be(SqlProviderType.SqlServer);
        config.MaxRowsHardLimit.Should().Be(500);
        config.AllowStoredProcedures.Should().BeFalse();
    }

    [Fact]
    public void Resolve_ShouldRefuseAConnectionString_WhenTheWorkerDoesNotAllowThem()
        => FluentActions.Invoking(() => Factory(allowConnectionStrings: false).Resolve(new SqlJobData { ConnectionString = "Host=x", Provider = SqlProviderType.PostgreSql }))
                        .Should().Throw<PermanentJobException>().WithMessage("*AllowConnectionStrings*");

    [Fact]
    public void Resolve_ShouldRefuseAConnectionString_WithoutProvider()
        => FluentActions.Invoking(() => Factory().Resolve(new SqlJobData { ConnectionString = "Host=x" })).Should().Throw<PermanentJobException>().WithMessage("*Provider*");

    [Fact]
    public void Resolve_ShouldRefuseASecretReferenceThatWasNotResolved()
        => FluentActions.Invoking(() => Factory().Resolve(new SqlJobData { ConnectionString = "{{secret:orders-db}}", Provider = SqlProviderType.PostgreSql }))
                        .Should().Throw<PermanentJobException>().WithMessage("*not resolved*");

    [Fact]
    public void Resolve_ShouldAskForAConnection_WhenThereIsNone()
        => FluentActions.Invoking(() => Factory().Resolve(new SqlJobData())).Should().Throw<PermanentJobException>();
}
