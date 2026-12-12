using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using SqlWorker.Jobs;
using SqlWorker.Options;

namespace SqlWorker.Services;

/// <summary>
/// Picks the connection of a job: the configured one it names, or its own connection string (from a project secret) with the
/// guardrails of <see cref="SqlWorkerOptions.ConnectionStringDefaults"/>. Knows no database driver.
/// </summary>
public static class SqlConnectionResolver
{
    /// <summary>
    /// The connection a job uses.
    /// </summary>
    /// <exception cref="PermanentJobException">If the job names no usable connection.</exception>
    public static SqlConnectionConfig Resolve(SqlWorkerOptions options, SqlJobData jobData)
    {
        if (!string.IsNullOrWhiteSpace(jobData.ConnectionName))
        {
            if (options.Connections.TryGetValue(jobData.ConnectionName, out var configured))
                return configured;

            var available = string.Join(", ", options.Connections.Keys);

            throw new PermanentJobException($"Connection '{jobData.ConnectionName}' not found. Available: {available}");
        }

        if (string.IsNullOrWhiteSpace(jobData.ConnectionString))
            throw new PermanentJobException("Name a configured connection (ConnectionName) or give a connection string (ConnectionString).");

        if (!options.AllowConnectionStrings)
            throw new PermanentJobException("This worker runs only its configured connections (SqlExecutorConfig:AllowConnectionStrings is off).");

        // A reference the API could not resolve arrives as it was written; never try to connect with it.
        if (jobData.ConnectionString.Contains("{{secret:", StringComparison.OrdinalIgnoreCase))
            throw new PermanentJobException("The connection string's secret was not resolved. Check that the secret exists in the job's project.");

        if (jobData.Provider is not { } provider)
            throw new PermanentJobException("Provider is required with a connection string: PostgreSql, SqlServer or MySql.");

        var defaults = options.ConnectionStringDefaults ?? new SqlConnectionConfig();

        return new SqlConnectionConfig
        {
            ConnectionString = jobData.ConnectionString,
            Provider = provider,
            DefaultTimeoutSeconds = defaults.DefaultTimeoutSeconds,
            ReadOnly = defaults.ReadOnly,
            AllowStoredProcedures = defaults.AllowStoredProcedures,
            MaxRowsHardLimit = defaults.MaxRowsHardLimit,
            MaxResultBytes = defaults.MaxResultBytes,
        };
    }
}
