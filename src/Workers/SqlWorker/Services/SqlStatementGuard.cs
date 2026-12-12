using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using SqlWorker.Jobs;
using SqlWorker.Options;
using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;

namespace SqlWorker.Services;

/// <summary>
/// Applies a connection's guardrails to a job before it runs.
/// </summary>
/// <remarks>
/// <para>
/// A <see cref="SqlConnectionConfig.ReadOnly"/> connection is protected in three layers. The database user of the connection is the
/// only real boundary: give a read-only connection a database user that can only read. On top of that, the worker asks the database
/// itself to refuse writes (a read-only session and a read-only transaction on PostgreSQL and MySQL, a transaction that is always
/// rolled back and <c>ApplicationIntent=ReadOnly</c> on SQL Server), and this text check refuses anything that is not a single read.
/// </para>
/// <para>
/// The text check is defence in depth. It reads the SQL the way the database would and refuses it when two readings disagree
/// (for example, whether a backslash escapes a quote), but a parser outside the database can never be a complete security boundary.
/// </para>
/// </remarks>
public static partial class SqlStatementGuard
{
    private static string Capitalize(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static readonly string[] _readOnlyStatements = ["SELECT", "WITH", "VALUES", "SHOW"];

    /// <summary>
    /// Throws if the job is not allowed on the connection.
    /// </summary>
    public static void EnsureAllowed(SqlJobData jobData, SqlConnectionConfig config)
    {
        if (jobData.CommandType == SqlCommandType.StoredProcedure && !config.AllowStoredProcedures)
            throw new PermanentJobException($"Stored procedures are not allowed on {SqlJobData.LabelOf(jobData)}.");

        if (!config.ReadOnly)
            return;

        if (jobData.CommandType == SqlCommandType.StoredProcedure)
            throw new PermanentJobException($"{Capitalize(SqlJobData.LabelOf(jobData))} is read-only, and what a stored procedure does cannot be checked.");

        if (jobData.QueryType == SqlQueryType.NonQuery)
            throw new PermanentJobException($"{Capitalize(SqlJobData.LabelOf(jobData))} is read-only, so QueryType NonQuery is not allowed.");

        var violation = FindReadOnlyViolation(jobData.Query, config.Provider);

        if (violation != null)
            throw new PermanentJobException($"{Capitalize(SqlJobData.LabelOf(jobData))} is read-only: {violation}");
    }

    /// <summary>
    /// The row limit in effect: the smaller of what the job asks for and the connection's hard limit, where 0 means no limit.
    /// </summary>
    public static int GetEffectiveMaxRows(int jobMaxRows, int hardLimit)
    {
        if (hardLimit <= 0)
            return jobMaxRows;

        return jobMaxRows > 0 ? Math.Min(jobMaxRows, hardLimit) : hardLimit;
    }

    /// <summary>
    /// Returns the connection string a read-only connection opens with: PostgreSQL sessions start with
    /// <c>default_transaction_read_only=on</c> and SQL Server connections declare <c>ApplicationIntent=ReadOnly</c>
    /// (which routes to a readable secondary where there is one). MySQL has no connection string setting for it; the worker
    /// starts a read-only transaction instead. Other connections are returned unchanged.
    /// </summary>
    public static string BuildConnectionString(SqlConnectionConfig config)
    {
        if (config?.ReadOnly != true || string.IsNullOrWhiteSpace(config.ConnectionString))
            return config?.ConnectionString;

        var builder = new DbConnectionStringBuilder { ConnectionString = config.ConnectionString };

        switch (config.Provider)
        {
            case SqlProviderType.PostgreSql:
                const string readOnlyOption = "-c default_transaction_read_only=on";

                var options = builder.TryGetValue("Options", out var existing) ? existing?.ToString() : null;

                if (options?.Contains("default_transaction_read_only", StringComparison.OrdinalIgnoreCase) != true)
                    builder["Options"] = string.IsNullOrWhiteSpace(options) ? readOnlyOption : $"{options} {readOnlyOption}";
                else
                    builder["Options"] = DefaultTransactionReadOnlyRegex().Replace(options, readOnlyOption);

                break;

            case SqlProviderType.SqlServer:
                builder["ApplicationIntent"] = "ReadOnly";
                break;
        }

        return builder.ConnectionString;
    }

    /// <summary>
    /// Returns why the SQL is not a single read-only statement, or null if it is.
    /// </summary>
    public static string FindReadOnlyViolation(string sql, SqlProviderType provider)
    {
        sql ??= string.Empty;

        if (provider == SqlProviderType.MySql && MySqlExecutableCommentRegex().IsMatch(sql))
            return "MySQL executable comments (/*! ... */) are not allowed.";

        // PostgreSQL (standard_conforming_strings) and MySQL (NO_BACKSLASH_ESCAPES) can be set either way, so a backslash
        // before a quote may or may not escape it. The SQL must pass under both readings.
        bool[] readings = provider == SqlProviderType.SqlServer ? [false] : [true, false];

        foreach (var backslashEscapes in readings)
        {
            var violation = FindViolationInCode(StripLiteralsAndComments(sql, provider, backslashEscapes), provider);

            if (violation != null)
                return violation;
        }

        return null;
    }

    private static string FindViolationInCode(string code, SqlProviderType provider)
    {
        code = code.Trim().TrimEnd(';').TrimEnd();

        if (code.Length == 0)
            return "the query is empty.";

        if (code.Contains(';'))
            return "only a single statement is allowed.";

        var firstWord = FirstWordRegex().Match(code).Value;

        if (!_readOnlyStatements.Contains(firstWord, StringComparer.OrdinalIgnoreCase))
            return $"'{firstWord}' statements are not allowed.";

        var forbidden = ForbiddenKeywordRegex().Match(code);

        if (!forbidden.Success)
        {
            forbidden = provider switch
            {
                SqlProviderType.SqlServer => SqlServerForbiddenKeywordRegex().Match(code),
                SqlProviderType.PostgreSql => PostgreSqlForbiddenFunctionRegex().Match(code),
                SqlProviderType.MySql => MySqlForbiddenKeywordRegex().Match(code),
                _ => forbidden
            };
        }

        return forbidden.Success ? $"'{forbidden.Value.Trim()}' is not allowed." : null;
    }

    /// <summary>
    /// Blanks out strings, quoted identifiers and comments so that only SQL keywords are inspected.
    /// </summary>
    private static string StripLiteralsAndComments(string sql, SqlProviderType provider, bool backslashEscapes)
    {
        var result = new StringBuilder(sql.Length);
        var i = 0;

        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            var previous = i > 0 ? sql[i - 1] : '\0';

            if (c == '-' && next == '-' && IsLineComment(sql, i, provider))
            {
                while (i < sql.Length && sql[i] != '\n')
                    i++;

                result.Append(' ');
            }
            else if (c == '#' && provider == SqlProviderType.MySql)
            {
                while (i < sql.Length && sql[i] != '\n')
                    i++;

                result.Append(' ');
            }
            else if (c == '/' && next == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);

                i = end < 0 ? sql.Length : end + 2;
                result.Append(' ');
            }
            else if (provider == SqlProviderType.PostgreSql && c == '$' && !IsIdentifierChar(previous) && TryReadDollarTag(sql, i, out var tag))
            {
                var end = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);

                i = end < 0 ? sql.Length : end + tag.Length;
                result.Append(" '' ");
            }
            else if (c == '\'' && provider == SqlProviderType.PostgreSql && previous is 'E' or 'e' && (i < 2 || !IsIdentifierChar(sql[i - 2])))
            {
                // E'...' always treats a backslash as an escape, whatever standard_conforming_strings says
                i = SkipQuoted(sql, i, '\'', true);
                result.Append(" '' ");
            }
            else if (c is '\'' or '"' or '`' || (c == '[' && provider == SqlProviderType.SqlServer))
            {
                // Only MySQL strings know backslash escapes; identifiers (`x`, [x], "x" outside MySQL) never do
                var escapes = backslashEscapes && (provider == SqlProviderType.MySql ? c is '\'' or '"' : c == '\'');

                i = SkipQuoted(sql, i, c == '[' ? ']' : c, escapes);
                result.Append(" '' ");
            }
            else
            {
                result.Append(c);
                i++;
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// MySQL needs whitespace or a control character after "--" for a comment; "--1" is "minus minus one".
    /// </summary>
    private static bool IsLineComment(string sql, int index, SqlProviderType provider)
    {
        if (provider != SqlProviderType.MySql)
            return true;

        return index + 2 >= sql.Length || char.IsWhiteSpace(sql[index + 2]) || char.IsControl(sql[index + 2]);
    }

    private static bool TryReadDollarTag(string sql, int start, out string tag)
    {
        tag = null;

        var i = start + 1;

        if (i < sql.Length && char.IsDigit(sql[i]))
            return false; // $1 is a parameter

        while (i < sql.Length && IsIdentifierChar(sql[i]) && sql[i] != '$')
            i++;

        if (i >= sql.Length || sql[i] != '$')
            return false;

        tag = sql[start..(i + 1)];

        return true;
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    private static int SkipQuoted(string sql, int start, char close, bool backslashEscapes)
    {
        var i = start + 1;

        while (i < sql.Length)
        {
            if (backslashEscapes && sql[i] == '\\')
            {
                i += 2;
            }
            else if (sql[i] != close)
            {
                i++;
            }
            else if (i + 1 < sql.Length && sql[i + 1] == close)
            {
                i += 2;
            }
            else
            {
                return i + 1;
            }
        }

        return sql.Length;
    }

    [GeneratedRegex(@"^\w*")]
    private static partial Regex FirstWordRegex();

    // INTO covers SELECT ... INTO, which creates a table on SQL Server and PostgreSQL. A WITH may wrap the data-modifying ones.
    // COMMIT and ROLLBACK would end the read-only transaction the worker runs the query in.
    [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|MERGE|UPSERT|DROP|ALTER|CREATE|TRUNCATE|GRANT|REVOKE|EXEC|EXECUTE|INTO|COMMIT|ROLLBACK)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenKeywordRegex();

    // T-SQL runs a second statement without a ';', so statements that are not caught by the list above are named here.
    // Many of them (BACKUP, RESTORE, KILL, RECONFIGURE) also refuse to run inside the transaction the worker opens.
    [GeneratedRegex(@"\b(BACKUP|RESTORE|DBCC|KILL|DENY|DISABLE|ENABLE|SHUTDOWN|WRITETEXT|UPDATETEXT|READTEXT|BULK|OPENQUERY|OPENROWSET|OPENDATASOURCE|RECONFIGURE|CHECKPOINT|SEND|RECEIVE|DECLARE|SET|BEGIN|SAVE|USE|WAITFOR|GOTO|PRINT|RAISERROR|THROW|SETUSER|REVERT)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SqlServerForbiddenKeywordRegex();

    // Functions that reach outside the read-only transaction (another session, the server's files or other backends).
    [GeneratedRegex(@"\b(dblink\w*|lo_import|lo_export|lo_unlink|lo_put|lo_from_bytea|lo_create|pg_terminate_backend|pg_cancel_backend|pg_reload_conf|pg_rotate_logfile|pg_promote|pg_switch_wal|pg_create_restore_point|pg_file_write|pg_read_file|pg_read_binary_file|pg_ls_dir|set_config|pg_logical_emit_message)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex PostgreSqlForbiddenFunctionRegex();

    // LOAD_FILE reads the server's files; INTO OUTFILE/DUMPFILE, which write them, are refused by INTO above.
    [GeneratedRegex(@"\bLOAD_FILE\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex MySqlForbiddenKeywordRegex();

    // /*! ... */ and MariaDB's /*M! ... */ are executed by the server, not ignored
    [GeneratedRegex(@"/\*[Mm]?!")]
    private static partial Regex MySqlExecutableCommentRegex();

    [GeneratedRegex(@"-c\s*default_transaction_read_only\s*=\s*\S+", RegexOptions.IgnoreCase)]
    private static partial Regex DefaultTransactionReadOnlyRegex();
}
