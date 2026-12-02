using Milvaion.Infrastructure.Services.Redis.Utils;
using Npgsql;
using StackExchange.Redis;

namespace Milvaion.Infrastructure.Services.Coordination;

/// <summary>
/// Tells an unavailable coordination store from any other failure.
/// </summary>
public static class CoordinationOutage
{
    /// <summary>
    /// True when Redis or PostgreSQL could not be reached. A database error about the statement itself is not an outage.
    /// </summary>
    public static bool IsOutage(Exception exception) => exception switch
    {
        // Shutdown, crash recovery, too many connections, and everything of class 08 (connection exception).
        PostgresException postgres => postgres.SqlState is "57P01" or "57P02" or "57P03" or "53300" || postgres.SqlState.StartsWith("08", StringComparison.Ordinal),
        NpgsqlException => true,
        RedisCircuitBreakerOpenException or RedisException or TimeoutException => true,
        _ => false
    };
}
