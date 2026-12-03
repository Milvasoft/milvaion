using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using SqlWorker.Jobs;
using SqlWorker.Options;
using SqlWorker.Services;

namespace Milvaion.UnitTests.WorkerTests;

[Trait("Worker Unit Tests", "SqlWorker statement guard.")]
public class SqlStatementGuardTests
{
    private static SqlJobData Job(string query = "SELECT 1", SqlQueryType queryType = SqlQueryType.Reader, SqlCommandType commandType = SqlCommandType.Text)
        => new() { ConnectionName = "Db", Query = query, QueryType = queryType, CommandType = commandType };

    [Theory]
    [InlineData("DELETE FROM users")]
    [InlineData("DROP TABLE users; SELECT 1")]
    public void Defaults_ShouldAllowAnything(string query)
        => FluentActions.Invoking(() => SqlStatementGuard.EnsureAllowed(Job(query, SqlQueryType.NonQuery), new SqlConnectionConfig())).Should().NotThrow();

    [Theory]
    [InlineData("SELECT * FROM users")]
    [InlineData("  select 1;  ")]
    [InlineData("WITH a AS (SELECT 1) SELECT * FROM a")]
    [InlineData("SELECT 'DELETE; DROP' AS text")]
    [InlineData("SELECT \"update\" FROM t -- DELETE\n")]
    [InlineData("/* DROP */ SELECT REPLACE(name, 'a', 'b') FROM t")]
    public void ReadOnly_ShouldAcceptSingleReads(string sql)
        => SqlStatementGuard.FindReadOnlyViolation(sql, SqlProviderType.PostgreSql).Should().BeNull();

    [Theory]
    [InlineData("")]
    [InlineData("UPDATE users SET a = 1")]
    [InlineData("SELECT 1; DELETE FROM users")]
    [InlineData("WITH d AS (DELETE FROM users RETURNING *) SELECT * FROM d")]
    [InlineData("SELECT * INTO copy FROM users")]
    [InlineData("EXPLAIN ANALYZE DELETE FROM users")]
    [InlineData("SET SESSION CHARACTERISTICS AS TRANSACTION READ WRITE")]
    public void ReadOnly_ShouldRejectEverythingElse(string sql)
        => SqlStatementGuard.FindReadOnlyViolation(sql, SqlProviderType.PostgreSql).Should().NotBeNull();

    [Fact]
    public void ReadOnly_ShouldNotBeFooledByMySqlBackslashEscape()
        => SqlStatementGuard.FindReadOnlyViolation(@"SELECT '\'' ; DROP TABLE users; -- '", SqlProviderType.MySql).Should().NotBeNull();

    // MLV-WRK-01: SQL the database reads differently from the old check
    [Theory]
    [InlineData("SELECT 1 # '\n; SET SESSION TRANSACTION READ WRITE; DELETE FROM t; -- '")]
    [InlineData("SELECT 1 --1; DELETE FROM t")]
    [InlineData("SELECT 1 /*!50000 ; DELETE FROM t */")]
    [InlineData("SELECT 1 /*M! ; DELETE FROM t */")]
    [InlineData(@"SELECT `a\` , 1; DELETE FROM t; -- `")]
    [InlineData(@"SELECT 'a\' ; DELETE FROM t; -- '")]
    [InlineData("SELECT 1 LIMIT 1 INTO OUTFILE '/tmp/x'")]
    [InlineData("SELECT LOAD_FILE('/etc/passwd')")]
    public void ReadOnly_ShouldRejectMySqlBypasses(string sql)
        => SqlStatementGuard.FindReadOnlyViolation(sql, SqlProviderType.MySql).Should().NotBeNull();

    [Theory]
    [InlineData("SELECT 1 DISABLE TRIGGER ALL ON dbo.t")]
    [InlineData(@"SELECT 1 BACKUP DATABASE x TO DISK='\\host\share\x.bak'")]
    [InlineData("SELECT 1 KILL 57")]
    [InlineData("SELECT 1 DBCC TRACESTATUS(-1)")]
    [InlineData("SELECT 1 DENY SELECT ON t TO u")]
    [InlineData("SELECT 1 SHUTDOWN")]
    [InlineData("SELECT 1 COMMIT")]
    [InlineData("SELECT 1 SET IMPLICIT_TRANSACTIONS OFF")]
    [InlineData("SELECT * FROM OPENQUERY(linked, 'UPDATE t SET a = 1')")]
    [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'x', 'y')")]
    [InlineData("SELECT 1 RECONFIGURE")]
    public void ReadOnly_ShouldRejectSqlServerBatchesWithoutSemicolons(string sql)
        => SqlStatementGuard.FindReadOnlyViolation(sql, SqlProviderType.SqlServer).Should().NotBeNull();

    [Theory]
    [InlineData(@"SELECT E'\''; DELETE FROM t; --'")]
    [InlineData(@"SELECT e'\''; DELETE FROM t; --'")]
    [InlineData("SELECT $$'$$; DELETE FROM t; --'")]
    [InlineData("SELECT $q$'$q$; DELETE FROM t; --'")]
    [InlineData(@"SELECT 'a\'; DELETE FROM t; --'")]
    [InlineData("SELECT dblink_exec('dbname=x', 'DELETE FROM t')")]
    [InlineData("SELECT pg_terminate_backend(1)")]
    [InlineData("SELECT set_config('transaction_read_only', 'off', false)")]
    [InlineData("SELECT lo_export(1, '/tmp/x')")]
    [InlineData("SELECT 1; COMMIT")]
    public void ReadOnly_ShouldRejectPostgreSqlBypasses(string sql)
        => SqlStatementGuard.FindReadOnlyViolation(sql, SqlProviderType.PostgreSql).Should().NotBeNull();

    [Theory]
    [InlineData("SELECT $1::int", SqlProviderType.PostgreSql)]
    [InlineData("SELECT $$it's; fine$$ AS t", SqlProviderType.PostgreSql)]
    [InlineData(@"SELECT E'it\'s' AS t", SqlProviderType.PostgreSql)]
    [InlineData("SELECT a FROM t # just a comment\n", SqlProviderType.MySql)]
    [InlineData("SELECT CAST(a AS CHAR CHARACTER SET utf8mb4) FROM t", SqlProviderType.MySql)]
    [InlineData("SELECT 'a;b' AS t", SqlProviderType.MySql)]
    [InlineData("SELECT TOP 10 [Set], Enabled FROM dbo.t WITH (NOLOCK)", SqlProviderType.SqlServer)]
    [InlineData("WITH a AS (SELECT 1 AS x) SELECT x FROM a", SqlProviderType.SqlServer)]
    public void ReadOnly_ShouldStillAcceptOrdinaryReads(string sql, SqlProviderType provider)
        => SqlStatementGuard.FindReadOnlyViolation(sql, provider).Should().BeNull();

    [Fact]
    public void BuildConnectionString_ShouldAskPostgreSqlForReadOnlySessions()
        => SqlStatementGuard.BuildConnectionString(new SqlConnectionConfig { ReadOnly = true, Provider = SqlProviderType.PostgreSql, ConnectionString = "Host=db;Username=u" })
                            .Should().Contain("default_transaction_read_only=on");

    [Fact]
    public void BuildConnectionString_ShouldOverrideAReadWriteOptionOnPostgreSql()
        => SqlStatementGuard.BuildConnectionString(new SqlConnectionConfig { ReadOnly = true, Provider = SqlProviderType.PostgreSql, ConnectionString = "Host=db;Options=-c default_transaction_read_only=off" })
                            .Should().Contain("default_transaction_read_only=on").And.NotContain("=off");

    [Fact]
    public void BuildConnectionString_ShouldDeclareReadOnlyIntentOnSqlServer()
        => SqlStatementGuard.BuildConnectionString(new SqlConnectionConfig { ReadOnly = true, Provider = SqlProviderType.SqlServer, ConnectionString = "Server=db;Database=x" })
                            .Should().Contain("ApplicationIntent=ReadOnly");

    [Fact]
    public void BuildConnectionString_ShouldLeaveWritableConnectionsAlone()
        => SqlStatementGuard.BuildConnectionString(new SqlConnectionConfig { Provider = SqlProviderType.PostgreSql, ConnectionString = "Host=db" })
                            .Should().Be("Host=db");

    [Fact]
    public void EnsureAllowed_ShouldRefuseNonQuery_OnReadOnlyConnection()
        => FluentActions.Invoking(() => SqlStatementGuard.EnsureAllowed(Job(queryType: SqlQueryType.NonQuery), new SqlConnectionConfig { ReadOnly = true })).Should().Throw<PermanentJobException>();

    [Fact]
    public void EnsureAllowed_ShouldRefuseStoredProcedure_WhenDisallowed()
        => FluentActions.Invoking(() => SqlStatementGuard.EnsureAllowed(Job("sp_x", commandType: SqlCommandType.StoredProcedure), new SqlConnectionConfig { AllowStoredProcedures = false })).Should().Throw<PermanentJobException>();

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(10, 0, 10)]
    [InlineData(0, 100, 100)]
    [InlineData(10, 100, 10)]
    [InlineData(500, 100, 100)]
    public void GetEffectiveMaxRows_ShouldTakeTheStricterLimit(int jobMaxRows, int hardLimit, int expected)
        => SqlStatementGuard.GetEffectiveMaxRows(jobMaxRows, hardLimit).Should().Be(expected);
}
