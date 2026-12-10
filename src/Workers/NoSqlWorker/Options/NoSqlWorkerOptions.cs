namespace NoSqlWorker.Options;

/// <summary>
/// Configuration options of the NoSQL Worker.
/// </summary>
public class NoSqlWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "NoSqlWorker";

    /// <summary>
    /// MongoDB connections by alias.
    /// </summary>
    public Dictionary<string, MongoConnectionConfig> MongoDb { get; set; } = [];

    /// <summary>
    /// Redis connections by alias.
    /// </summary>
    public Dictionary<string, RedisConnectionConfig> Redis { get; set; } = [];

    /// <summary>
    /// Elasticsearch and OpenSearch connections by alias.
    /// </summary>
    public Dictionary<string, SearchConnectionConfig> Search { get; set; } = [];

    /// <summary>
    /// Most documents, hits, keys or list items one job may return, whatever the job asks for. Default: 1000.
    /// </summary>
    public int MaxResultItems { get; set; } = 1000;

    /// <summary>
    /// Approximate limit on the size of the returned documents as JSON; documents past it are left out and the result is marked
    /// as truncated. 0 = no limit. Default: 4 MiB.
    /// </summary>
    public long MaxResultBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>
    /// Most documents or keys one destructive job (MongoDB UpdateMany/DeleteMany/Bulk, Redis delete, delete-by-query, reindex)
    /// may change, whatever the job asks for. A job that would change more fails before changing anything where the store
    /// allows counting first. Default: 10000.
    /// </summary>
    public int MaxAffectedItems { get; set; } = 10_000;
}

/// <summary>
/// Settings every NoSQL connection shares.
/// </summary>
public abstract class NoSqlConnectionConfig
{
    /// <summary>
    /// Refuses every job that writes or deletes through this connection. Default: false.
    /// </summary>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Whether job data may replace the user name, password or API key of this connection (for example with a project secret
    /// reference such as {{secret:mongo-password}}). The host always comes from this configuration. Default: true.
    /// </summary>
    public bool AllowJobCredentials { get; set; } = true;
}

/// <summary>
/// A MongoDB connection.
/// </summary>
public class MongoConnectionConfig : NoSqlConnectionConfig
{
    /// <summary>
    /// MongoDB connection string, for example mongodb://user:pass@mongo:27017/?authSource=admin.
    /// </summary>
    public string ConnectionString { get; set; }

    /// <summary>
    /// Database jobs use when they name none. Empty uses the database of the connection string.
    /// </summary>
    public string DefaultDatabase { get; set; }

    /// <summary>
    /// Databases jobs may use. Empty allows any.
    /// </summary>
    public List<string> AllowedDatabases { get; set; } = [];
}

/// <summary>
/// A Redis connection.
/// </summary>
public class RedisConnectionConfig : NoSqlConnectionConfig
{
    /// <summary>
    /// StackExchange.Redis configuration string, for example redis:6379,ssl=false,abortConnect=false.
    /// </summary>
    public string ConnectionString { get; set; }

    /// <summary>
    /// Database number jobs use when they name none. Default: 0.
    /// </summary>
    public int Database { get; set; }

    /// <summary>
    /// Prefix put in front of every key and key pattern, and removed from returned keys. Confines jobs to a namespace, for
    /// example "app:". Channels are not prefixed.
    /// </summary>
    public string KeyPrefix { get; set; }

    /// <summary>
    /// Whether jobs may choose another database than <see cref="Database"/>. Default: true.
    /// </summary>
    public bool AllowDatabaseSelection { get; set; } = true;
}

/// <summary>
/// An Elasticsearch or OpenSearch connection.
/// </summary>
public class SearchConnectionConfig : NoSqlConnectionConfig
{
    /// <summary>
    /// Base URL, for example http://elasticsearch:9200.
    /// </summary>
    public string Url { get; set; }

    /// <summary>
    /// Elasticsearch or OpenSearch. Both speak the same REST API for the operations of this worker.
    /// </summary>
    public SearchFlavor Flavor { get; set; } = SearchFlavor.Elasticsearch;

    /// <summary>
    /// User name for basic authentication.
    /// </summary>
    public string Username { get; set; }

    /// <summary>
    /// Password for basic authentication.
    /// </summary>
    public string Password { get; set; }

    /// <summary>
    /// Elasticsearch API key (the base64 "id:key" value). Takes precedence over basic authentication.
    /// </summary>
    public string ApiKey { get; set; }

    /// <summary>
    /// Accept any TLS certificate. Only for self-signed development clusters. Default: false.
    /// </summary>
    public bool IgnoreSslErrors { get; set; }

    /// <summary>
    /// Index jobs use when they name none.
    /// </summary>
    public string DefaultIndex { get; set; }

    /// <summary>
    /// Index name patterns jobs may use, with * as wildcard (for example "logs-*"). Empty allows any index except names
    /// starting with "." (system indices).
    /// </summary>
    public List<string> AllowedIndices { get; set; } = [];

    /// <summary>
    /// Request timeout in seconds. Default: 60.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>
/// Search engine flavor.
/// </summary>
public enum SearchFlavor
{
    /// <summary>
    /// Elasticsearch 7 or later.
    /// </summary>
    Elasticsearch,

    /// <summary>
    /// OpenSearch 1 or later.
    /// </summary>
    OpenSearch
}
