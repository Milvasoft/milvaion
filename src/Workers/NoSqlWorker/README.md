# NoSQL Worker

Built-in worker for MongoDB, Redis, Elasticsearch and OpenSearch. It covers what Kestra's `mongodb.*`, `redis.*`,
`elasticsearch.*` and `opensearch.*` tasks do. Every job returns a typed JSON result so workflow steps can map its fields.

## Jobs

| Job | Operations |
|-----|------------|
| `MongoJob` | `Find`, `Count`, `Aggregate`, `InsertMany`, `UpdateOne`, `UpdateMany`, `DeleteOne`, `DeleteMany`, `Bulk` |
| `RedisJob` | `Get`, `Set`, `Delete`, `DeleteByPattern`, `ListPush`, `ListPop`, `ListRange`, `Publish`, `Keys` (SCAN) |
| `SearchJob` | `Search`, `Count`, `Index`, `Bulk`, `DeleteByQuery`, `Reindex` (Elasticsearch 7+ and OpenSearch, plain REST) |

Every job has `Connection` (an alias from the worker configuration, offered as a dropdown) and optional `Credentials`
(`Username`, `Password`, `ApiKey`) that replace the connection's for one job. Use project secret references:
`{ "Password": "{{secret:mongo-password}}" }`. Hosts always come from the worker configuration.

JSON fields (filters, pipelines, documents, queries) can be written as JSON or as a string holding JSON. MongoDB fields
accept Extended JSON (`{ "$oid": "..." }`, `{ "$date": "..." }`).

### MongoDB examples

```json
{ "Connection": "Mongo", "Collection": "orders", "Operation": "Find",
  "Filter": { "status": "open" }, "Projection": { "_id": 0, "number": 1 }, "Sort": { "createdAt": -1 }, "Limit": 50 }
```

```json
{ "Connection": "Mongo", "Collection": "sessions", "Operation": "DeleteMany",
  "Filter": { "expiresAt": { "$lt": { "$date": "2026-12-01T00:00:00Z" } } }, "ConfirmDestructive": true, "MaxAffected": 5000 }
```

`Bulk` takes `Operations`: `[ { "insertOne": { "document": {...} } }, { "updateOne": { "filter": {...}, "update": {...}, "upsert": true } }, { "replaceOne": { "filter": {...}, "replacement": {...} } }, { "deleteOne": { "filter": {...} } } ]`.

### Redis examples

```json
{ "Connection": "Cache", "Operation": "Set", "Key": "report:last-run", "Value": { "ok": true }, "TtlSeconds": 3600 }
```

```json
{ "Connection": "Cache", "Operation": "DeleteByPattern", "Pattern": "session:*", "ConfirmDelete": true, "MaxKeys": 1000 }
```

### Elasticsearch / OpenSearch examples

```json
{ "Connection": "Elastic", "Operation": "Search", "Index": "logs-*",
  "Query": { "query": { "match": { "level": "error" } }, "sort": [ { "@timestamp": "desc" } ] }, "Size": 20 }
```

```json
{ "Connection": "Elastic", "Operation": "Bulk", "Index": "users", "Documents": [ { "id": 1, "name": "a" } ], "IdField": "id" }
```

A bare query (`{ "match": {...} }`) is wrapped in `{ "query": ... }`; a full body (with `query`, `aggs`, `sort`...) is sent as is.

## Safety

- `ReadOnly` connections refuse every write (and MongoDB aggregations with `$out`/`$merge`).
- MongoDB `UpdateMany`, `DeleteOne`, `DeleteMany` and bulk writes with deletes or `updateMany` need `ConfirmDestructive`.
  Updates and deletes with an empty filter also need `AllowEmptyFilter`. `UpdateMany`/`DeleteMany` count first and change
  nothing when more than `MaxAffected` documents match.
- Redis `DeleteByPattern` needs `ConfirmDelete`, a `*`-only pattern also `AllowMatchAll`, and it deletes nothing when more
  than `MaxKeys` keys match. Keys are scanned with `SCAN`, never `KEYS`. `KeyPrefix` confines a connection to a namespace.
- `DeleteByQuery` needs `ConfirmDelete`, a match-all query also `AllowMatchAll`; it counts first, deletes nothing when more
  than `MaxDocs` match, and passes `max_docs` too. `Reindex` passes `max_docs`.
- Index names are validated (no `_` API names, no path characters); writes need one concrete index. `AllowedIndices`
  limits a connection to patterns; system indices (`.`) need an explicit pattern.
- Every limit in job data is capped by the worker (`MaxResultItems`, `MaxResultBytes`, `MaxAffectedItems`).

## Configuration

```json
"NoSqlWorker": {
  "MaxResultItems": 1000,
  "MaxResultBytes": 4194304,
  "MaxAffectedItems": 10000,
  "MongoDb": {
    "Mongo": { "ConnectionString": "mongodb://user:pass@mongo:27017/?authSource=admin", "DefaultDatabase": "app", "AllowedDatabases": [], "ReadOnly": false }
  },
  "Redis": {
    "Cache": { "ConnectionString": "redis:6379,abortConnect=false", "Database": 1, "KeyPrefix": "app:", "AllowDatabaseSelection": true }
  },
  "Search": {
    "Elastic": { "Url": "http://elasticsearch:9200", "Flavor": "Elasticsearch", "ApiKey": "...", "DefaultIndex": "logs", "AllowedIndices": [ "logs-*" ] },
    "OpenSearch": { "Url": "https://opensearch:9200", "Flavor": "OpenSearch", "Username": "admin", "Password": "...", "IgnoreSslErrors": false }
  }
}
```

Every connection also has `ReadOnly` (default false) and `AllowJobCredentials` (default true). Values can come from
environment variables, e.g. `NoSqlWorker__MongoDb__Mongo__ConnectionString`.

## Running

### Docker

```bash
docker build -f src/Workers/NoSqlWorker/Dockerfile -t milvaion-nosql-worker .
docker run -d --name nosql-worker --network milvaion_milvaion-network \
  -e NoSqlWorker__MongoDb__Mongo__ConnectionString="mongodb://..." \
  milvaion-nosql-worker
```

### Development

```bash
cd src/Workers/NoSqlWorker
dotnet run
```
