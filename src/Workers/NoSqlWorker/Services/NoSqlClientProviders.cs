using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using MongoDB.Driver;
using NoSqlWorker.Jobs;
using NoSqlWorker.Options;
using StackExchange.Redis;
using System.Collections.Concurrent;

namespace NoSqlWorker.Services;

/// <summary>
/// MongoDB clients, one per connection and credential set. MongoClient pools connections and is meant to be shared.
/// </summary>
public sealed class MongoClientProvider(IOptions<NoSqlWorkerOptions> options)
{
    private readonly NoSqlWorkerOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, Lazy<MongoClient>> _clients = new();

    /// <summary>
    /// Worker options.
    /// </summary>
    public NoSqlWorkerOptions Options => _options;

    /// <summary>
    /// The configuration of a connection.
    /// </summary>
    public MongoConnectionConfig GetConfig(string connectionName) => NoSqlRules.ResolveConnection(_options.MongoDb, connectionName, "MongoDB");

    /// <summary>
    /// The client of a connection, with the job's credentials when it sets any.
    /// </summary>
    public MongoClient GetClient(string connectionName, NoSqlCredentials credentials)
    {
        var config = GetConfig(connectionName);

        NoSqlRules.EnsureCredentialsAllowed(config, connectionName, credentials);

        if (string.IsNullOrWhiteSpace(config.ConnectionString))
            throw new PermanentJobException($"MongoDB connection '{connectionName}' has no ConnectionString.");

        return _clients.GetOrAdd(NoSqlRules.ClientCacheKey(connectionName.Trim(), credentials), _ => new Lazy<MongoClient>(() =>
        {
            var url = new MongoUrlBuilder(config.ConnectionString);

            if (credentials?.HasAny() == true)
            {
                if (!string.IsNullOrWhiteSpace(credentials.Username))
                    url.Username = credentials.Username;

                url.Password = credentials.Password;
            }

            return new MongoClient(url.ToMongoUrl());
        })).Value;
    }

    /// <summary>
    /// The database a job uses: its own, the connection's default, or the one in the connection string.
    /// </summary>
    public static string ResolveDatabase(MongoConnectionConfig config, string connectionName, string requested)
    {
        var database = !string.IsNullOrWhiteSpace(requested) ? requested.Trim()
                     : !string.IsNullOrWhiteSpace(config.DefaultDatabase) ? config.DefaultDatabase.Trim()
                     : MongoUrl.Create(config.ConnectionString).DatabaseName;

        if (string.IsNullOrWhiteSpace(database))
            throw new PermanentJobException($"Database is required: set it in the job data, as DefaultDatabase of '{connectionName}' or in its connection string.");

        if (config.AllowedDatabases?.Count > 0 && !config.AllowedDatabases.Contains(database, StringComparer.Ordinal))
            throw new PermanentJobException($"Database '{database}' is not allowed on connection '{connectionName}'.");

        return database;
    }
}

/// <summary>
/// Redis multiplexers, one per connection and credential set.
/// </summary>
public sealed class RedisConnectionProvider(IOptions<NoSqlWorkerOptions> options) : IAsyncDisposable
{
    private readonly NoSqlWorkerOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, Lazy<Task<ConnectionMultiplexer>>> _connections = new();

    /// <summary>
    /// Worker options.
    /// </summary>
    public NoSqlWorkerOptions Options => _options;

    /// <summary>
    /// The configuration of a connection.
    /// </summary>
    public RedisConnectionConfig GetConfig(string connectionName) => NoSqlRules.ResolveConnection(_options.Redis, connectionName, "Redis");

    /// <summary>
    /// The multiplexer of a connection, with the job's credentials when it sets any.
    /// </summary>
    public async Task<ConnectionMultiplexer> GetAsync(string connectionName, NoSqlCredentials credentials)
    {
        var config = GetConfig(connectionName);

        NoSqlRules.EnsureCredentialsAllowed(config, connectionName, credentials);

        if (string.IsNullOrWhiteSpace(config.ConnectionString))
            throw new PermanentJobException($"Redis connection '{connectionName}' has no ConnectionString.");

        var key = NoSqlRules.ClientCacheKey(connectionName.Trim(), credentials);

        var lazy = _connections.GetOrAdd(key, _ => new Lazy<Task<ConnectionMultiplexer>>(() =>
        {
            var redisOptions = ConfigurationOptions.Parse(config.ConnectionString);

            redisOptions.AbortOnConnectFail = false;

            if (credentials?.HasAny() == true)
            {
                if (!string.IsNullOrWhiteSpace(credentials.Username))
                    redisOptions.User = credentials.Username;

                redisOptions.Password = credentials.Password;
            }

            return ConnectionMultiplexer.ConnectAsync(redisOptions);
        }));

        try
        {
            return await lazy.Value;
        }
        catch
        {
            // Do not keep a failed connection attempt; the next job tries again
            _connections.TryRemove(new KeyValuePair<string, Lazy<Task<ConnectionMultiplexer>>>(key, lazy));
            throw;
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        foreach (var lazy in _connections.Values.Where(l => l.IsValueCreated))
        {
            try
            {
                await (await lazy.Value).DisposeAsync();
            }
            catch (Exception)
            {
                // Shutting down; a failed connection has nothing to release
            }
        }
    }
}

/// <summary>
/// HttpClients for Elasticsearch/OpenSearch connections, one per connection. Authentication is set per request.
/// </summary>
public sealed class SearchClientProvider(IOptions<NoSqlWorkerOptions> options) : IDisposable
{
    private readonly NoSqlWorkerOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, Lazy<HttpClient>> _clients = new();

    /// <summary>
    /// Worker options.
    /// </summary>
    public NoSqlWorkerOptions Options => _options;

    /// <summary>
    /// The configuration of a connection.
    /// </summary>
    public SearchConnectionConfig GetConfig(string connectionName)
    {
        var config = NoSqlRules.ResolveConnection(_options.Search, connectionName, "Search");

        if (!Uri.TryCreate(config.Url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new PermanentJobException($"Search connection '{connectionName}' needs an http or https Url.");

        return config;
    }

    /// <summary>
    /// The HttpClient of a connection.
    /// </summary>
    public HttpClient GetClient(string connectionName)
    {
        var config = GetConfig(connectionName);

        return _clients.GetOrAdd(connectionName.Trim(), _ => new Lazy<HttpClient>(() =>
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                AllowAutoRedirect = false
            };

            if (config.IgnoreSslErrors)
                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;

            return new HttpClient(handler)
            {
                BaseAddress = new Uri(config.Url.TrimEnd('/') + "/"),
                Timeout = TimeSpan.FromSeconds(config.TimeoutSeconds > 0 ? config.TimeoutSeconds : 60)
            };
        })).Value;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var lazy in _clients.Values.Where(l => l.IsValueCreated))
            lazy.Value.Dispose();
    }
}
