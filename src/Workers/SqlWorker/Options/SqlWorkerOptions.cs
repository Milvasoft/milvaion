namespace SqlWorker.Options;

/// <summary>
/// Configuration options for SQL Worker.
/// </summary>
public class SqlWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "SqlExecutorConfig";

    /// <summary>
    /// Named database connections available to jobs.
    /// Key is the connection alias (e.g., "MainDatabase"), value is the connection configuration.
    /// </summary>
    public Dictionary<string, SqlConnectionConfig> Connections { get; set; } = [];

    /// <summary>
    /// Whether a job may bring its own connection string (from a project secret) instead of naming a configured connection.
    /// Default: true. Turn it off to limit the worker to <see cref="Connections"/>.
    /// </summary>
    public bool AllowConnectionStrings { get; set; } = true;

    /// <summary>
    /// The guardrails of jobs that bring their own connection string. The connection string and provider of this entry are
    /// not used. Default: a connection that can write, with stored procedures, 30 s timeout and no row limit.
    /// </summary>
    public SqlConnectionConfig ConnectionStringDefaults { get; set; } = new();

    /// <summary>
    /// Gets the list of available connection names (aliases).
    /// </summary>
    public IReadOnlyList<string> GetConnectionNames() => [.. Connections.Keys];
}

/// <summary>
/// Individual database connection configuration.
/// </summary>
public class SqlConnectionConfig
{
    /// <summary>
    /// Database connection string.
    /// </summary>
    public string ConnectionString { get; set; }

    /// <summary>
    /// Database provider type.
    /// </summary>
    public SqlProviderType Provider { get; set; }

    /// <summary>
    /// Default command timeout in seconds.
    /// </summary>
    public int DefaultTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Allows only single read-only statements, run in a transaction that is always rolled back and that PostgreSQL and MySQL
    /// also keep read-only. Stored procedures and NonQuery jobs are refused. Default: false.
    /// The real boundary is a database user that can only read: give a read-only connection such a user.
    /// </summary>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Whether jobs may call stored procedures on this connection. Default: true.
    /// </summary>
    public bool AllowStoredProcedures { get; set; } = true;

    /// <summary>
    /// Most rows a Reader job can return, whatever its own MaxRows says. 0 = no limit. Default: 0.
    /// </summary>
    public int MaxRowsHardLimit { get; set; }

    /// <summary>
    /// Approximate limit on the size of a Reader job's rows as JSON; rows past it are left out and the result is marked
    /// as truncated. 0 = no limit. Default: 0.
    /// </summary>
    public long MaxResultBytes { get; set; }
}

/// <summary>
/// Supported SQL database providers. Job data names them as text, like the other enums of the job.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum SqlProviderType
{
    /// <summary>
    /// Microsoft SQL Server (Microsoft.Data.SqlClient)
    /// </summary>
    SqlServer,

    /// <summary>
    /// PostgreSQL (Npgsql)
    /// </summary>
    PostgreSql,

    /// <summary>
    /// MySQL/MariaDB (MySqlConnector)
    /// </summary>
    MySql
}
