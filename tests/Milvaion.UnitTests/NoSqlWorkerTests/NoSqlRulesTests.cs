using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using NoSqlWorker.Jobs;
using NoSqlWorker.Options;
using NoSqlWorker.Services;
using System.Text;
using System.Text.Json;

namespace Milvaion.UnitTests.NoSqlWorkerTests;

[Trait("Worker Unit Tests", "NoSqlWorker shared rules.")]
public class NoSqlRulesTests
{
    [Theory]
    [InlineData(100, 1000, 100)]
    [InlineData(5000, 1000, 1000)]
    [InlineData(0, 1000, 1000)]
    [InlineData(10, 0, 10)]
    public void Effective_ShouldCapRequests(int requested, int hardLimit, int expected) => NoSqlRules.Effective(requested, hardLimit).Should().Be(expected);

    [Fact]
    public void ResolveConnection_ShouldListAvailableOnes()
    {
        var connections = new Dictionary<string, MongoConnectionConfig> { ["Main"] = new() };

        NoSqlRules.ResolveConnection(connections, "Main", "MongoDB").Should().BeSameAs(connections["Main"]);
        FluentActions.Invoking(() => NoSqlRules.ResolveConnection(connections, "Other", "MongoDB"))
                     .Should().Throw<PermanentJobException>().WithMessage("*Available: Main*");
    }

    [Fact]
    public void JobCredentials_ShouldRespectAllowJobCredentials()
    {
        var config = new RedisConnectionConfig { AllowJobCredentials = false };

        FluentActions.Invoking(() => NoSqlRules.EnsureCredentialsAllowed(config, "Cache", new NoSqlCredentials { Password = "x" })).Should().Throw<PermanentJobException>();
        FluentActions.Invoking(() => NoSqlRules.EnsureCredentialsAllowed(config, "Cache", new NoSqlCredentials())).Should().NotThrow();
    }

    [Fact]
    public void ClientCacheKey_ShouldSeparateCredentialsWithoutExposingThem()
    {
        NoSqlRules.ClientCacheKey("Main", null).Should().Be("Main");

        var a = NoSqlRules.ClientCacheKey("Main", new NoSqlCredentials { Username = "u", Password = "secret-1" });
        var b = NoSqlRules.ClientCacheKey("Main", new NoSqlCredentials { Username = "u", Password = "secret-2" });

        a.Should().NotBe(b);
        a.Should().NotContain("secret-1");
    }

    [Fact]
    public void RawJsonStringConverter_ShouldAcceptObjectsAndStrings()
    {
        var fromObject = JsonSerializer.Deserialize<MongoJobData>("""{ "filter": { "status": "A" }, "pipeline": [ { "$match": {} } ] }""", new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        var fromString = JsonSerializer.Deserialize<MongoJobData>("""{ "filter": "{ \"status\": \"A\" }" }""", new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        JsonDocument.Parse(fromObject.Filter).RootElement.GetProperty("status").GetString().Should().Be("A");
        JsonDocument.Parse(fromObject.Pipeline).RootElement.GetArrayLength().Should().Be(1);
        JsonDocument.Parse(fromString.Filter).RootElement.GetProperty("status").GetString().Should().Be("A");
    }
}

[Trait("Worker Unit Tests", "NoSqlWorker MongoDB rules.")]
public class MongoRulesTests
{
    private static readonly MongoConnectionConfig _config = new();

    private static MongoJobData Job(MongoOperation operation, string filter = """{ "a": 1 }""") => new()
    {
        Connection = "Main",
        Collection = "c",
        Operation = operation,
        Filter = filter,
        Update = """{ "$set": { "b": 2 } }""",
        Pipeline = """[ { "$match": {} } ]""",
        Documents = """[ { "a": 1 } ]"""
    };

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("{}", true)]
    [InlineData("{ }", true)]
    [InlineData("""{ "a": 1 }""", false)]
    [InlineData("{ _id: ObjectId('5f1d7f') }", false)]
    public void IsEmptyFilter_ShouldDetectMatchAll(string filter, bool expected) => MongoRules.IsEmptyFilter(filter).Should().Be(expected);

    [Theory]
    [InlineData("""[ { "$match": {} } ]""", false)]
    [InlineData("""[ { "$match": {} }, { "$out": "copy" } ]""", true)]
    [InlineData("""[ { "$merge": { "into": "x" } } ]""", true)]
    [InlineData("""[ { "$match": { "note": "$out is just text here" } } ]""", false)]
    [InlineData("[ { $out: 'copy' } ]", true)]
    public void PipelineWrites_ShouldFindOutAndMerge(string pipeline, bool expected) => MongoRules.PipelineWrites(pipeline).Should().Be(expected);

    [Theory]
    [InlineData(MongoOperation.UpdateMany)]
    [InlineData(MongoOperation.DeleteOne)]
    [InlineData(MongoOperation.DeleteMany)]
    public void DestructiveOperations_ShouldNeedConfirmation(MongoOperation operation)
    {
        var job = Job(operation);

        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().Throw<PermanentJobException>().WithMessage("*ConfirmDestructive*");

        job.ConfirmDestructive = true;
        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().NotThrow();
    }

    [Theory]
    [InlineData(MongoOperation.UpdateOne)]
    [InlineData(MongoOperation.UpdateMany)]
    [InlineData(MongoOperation.DeleteMany)]
    public void EmptyFilter_ShouldNeedAllowEmptyFilter(MongoOperation operation)
    {
        var job = Job(operation, "{}");
        job.ConfirmDestructive = true;

        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().Throw<PermanentJobException>().WithMessage("*AllowEmptyFilter*");

        job.AllowEmptyFilter = true;
        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().NotThrow();
    }

    [Fact]
    public void ReadOnlyConnection_ShouldOnlyAllowReads()
    {
        var readOnly = new MongoConnectionConfig { ReadOnly = true };

        FluentActions.Invoking(() => MongoRules.EnsureAllowed(Job(MongoOperation.Find), readOnly, "Main", 1000)).Should().NotThrow();
        FluentActions.Invoking(() => MongoRules.EnsureAllowed(Job(MongoOperation.Aggregate), readOnly, "Main", 1000)).Should().NotThrow();
        FluentActions.Invoking(() => MongoRules.EnsureAllowed(Job(MongoOperation.InsertMany), readOnly, "Main", 1000)).Should().Throw<PermanentJobException>();

        var writingPipeline = Job(MongoOperation.Aggregate);
        writingPipeline.Pipeline = """[ { "$out": "copy" } ]""";

        FluentActions.Invoking(() => MongoRules.EnsureAllowed(writingPipeline, readOnly, "Main", 1000)).Should().Throw<PermanentJobException>().WithMessage("*read-only*");
    }

    [Fact]
    public void ParseBulkOperations_ShouldReadKnownModels()
    {
        var operations = MongoRules.ParseBulkOperations("""
            [
              { "insertOne": { "document": { "a": 1 } } },
              { "updateOne": { "filter": { "a": 1 }, "update": { "$set": { "b": 1 } } } },
              { "deleteMany": { "filter": { "old": true } } }
            ]
            """);

        operations.Select(o => o.Kind).Should().Equal("insertOne", "updateOne", "deleteMany");
        MongoRules.BulkFilter(operations[2].Body).Should().Contain("old");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""[ { "dropCollection": {} } ]""")]
    [InlineData("""[ { "insertOne": {}, "deleteOne": {} } ]""")]
    [InlineData("not json")]
    public void ParseBulkOperations_ShouldRejectAnythingElse(string operations)
        => FluentActions.Invoking(() => MongoRules.ParseBulkOperations(operations)).Should().Throw<PermanentJobException>();

    [Fact]
    public void Bulk_ShouldNeedConfirmationForDeletesAndRespectLimit()
    {
        var job = Job(MongoOperation.Bulk);
        job.Operations = """[ { "insertOne": { "document": {} } }, { "deleteOne": { "filter": { "a": 1 } } } ]""";

        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().Throw<PermanentJobException>().WithMessage("*ConfirmDestructive*");

        job.ConfirmDestructive = true;
        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().NotThrow();
        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1)).Should().Throw<PermanentJobException>().WithMessage("*over the limit*");
    }

    [Fact]
    public void Bulk_ShouldRefuseEmptyFilters()
    {
        var job = Job(MongoOperation.Bulk);
        job.ConfirmDestructive = true;
        job.Operations = """[ { "deleteMany": { "filter": {} } } ]""";

        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().Throw<PermanentJobException>().WithMessage("*empty filter*");
    }

    [Fact]
    public void RequiredFields_ShouldBeChecked()
    {
        var job = Job(MongoOperation.Aggregate);
        job.Pipeline = null;

        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().Throw<PermanentJobException>().WithMessage("*Pipeline*");

        job = Job(MongoOperation.Find);
        job.Collection = " ";

        FluentActions.Invoking(() => MongoRules.EnsureAllowed(job, _config, "Main", 1000)).Should().Throw<PermanentJobException>().WithMessage("*Collection*");
    }
}

[Trait("Worker Unit Tests", "NoSqlWorker Redis rules.")]
public class RedisRulesTests
{
    [Fact]
    public void Prefix_ShouldBeAppliedAndStripped()
    {
        RedisRules.ApplyPrefix("app:", "user:1").Should().Be("app:user:1");
        RedisRules.ApplyPrefix(null, "user:1").Should().Be("user:1");
        RedisRules.StripPrefix("app:", "app:user:1").Should().Be("user:1");
        RedisRules.StripPrefix("app:", "other:1").Should().Be("other:1");
        FluentActions.Invoking(() => RedisRules.ApplyPrefix("app:", "")).Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData("app:", "session:*", "app:session:*")]
    [InlineData("a*b:", "*", @"a\*b:*")]
    [InlineData("t[1]?:", "x", @"t\[1\]\?:x")]
    [InlineData("", "k*", "k*")]
    public void PatternPrefix_ShouldEscapeGlobCharacters(string prefix, string pattern, string expected)
        => RedisRules.ApplyPrefixToPattern(prefix, pattern).Should().Be(expected);

    [Theory]
    [InlineData("*", true)]
    [InlineData("**", true)]
    [InlineData("session:*", false)]
    [InlineData("", false)]
    public void IsMatchAll_ShouldDetectStarOnlyPatterns(string pattern, bool expected) => RedisRules.IsMatchAll(pattern).Should().Be(expected);

    [Fact]
    public void DeleteByPattern_ShouldNeedConfirmationAndRefuseMatchAll()
    {
        var config = new RedisConnectionConfig();
        var job = new RedisJobData { Connection = "Cache", Operation = RedisOperation.DeleteByPattern, Pattern = "session:*" };

        FluentActions.Invoking(() => RedisRules.EnsureAllowed(job, config, "Cache")).Should().Throw<PermanentJobException>().WithMessage("*ConfirmDelete*");

        job.ConfirmDelete = true;
        FluentActions.Invoking(() => RedisRules.EnsureAllowed(job, config, "Cache")).Should().NotThrow();

        job.Pattern = "*";
        FluentActions.Invoking(() => RedisRules.EnsureAllowed(job, config, "Cache")).Should().Throw<PermanentJobException>().WithMessage("*AllowMatchAll*");

        job.AllowMatchAll = true;
        FluentActions.Invoking(() => RedisRules.EnsureAllowed(job, config, "Cache")).Should().NotThrow();
    }

    [Theory]
    [InlineData(RedisOperation.Set)]
    [InlineData(RedisOperation.Delete)]
    [InlineData(RedisOperation.ListPush)]
    [InlineData(RedisOperation.ListPop)]
    [InlineData(RedisOperation.Publish)]
    public void ReadOnlyConnection_ShouldRefuseWrites(RedisOperation operation)
    {
        var job = new RedisJobData { Connection = "Cache", Operation = operation, Key = "k", Value = "v", Channel = "c", Message = "m" };

        FluentActions.Invoking(() => RedisRules.EnsureAllowed(job, new RedisConnectionConfig { ReadOnly = true }, "Cache"))
                     .Should().Throw<PermanentJobException>().WithMessage("*read-only*");
    }

    [Fact]
    public void ReadOnlyConnection_ShouldAllowReads()
    {
        var config = new RedisConnectionConfig { ReadOnly = true };

        FluentActions.Invoking(() => RedisRules.EnsureAllowed(new RedisJobData { Operation = RedisOperation.Get, Key = "k" }, config, "Cache")).Should().NotThrow();
        FluentActions.Invoking(() => RedisRules.EnsureAllowed(new RedisJobData { Operation = RedisOperation.Keys, Pattern = "*" }, config, "Cache")).Should().NotThrow();
    }

    [Theory]
    [InlineData(RedisOperation.Get)]
    [InlineData(RedisOperation.Set)]
    [InlineData(RedisOperation.ListPush)]
    [InlineData(RedisOperation.Publish)]
    [InlineData(RedisOperation.Keys)]
    public void MissingFields_ShouldBeRejected(RedisOperation operation)
        => FluentActions.Invoking(() => RedisRules.EnsureAllowed(new RedisJobData { Operation = operation }, new RedisConnectionConfig(), "Cache"))
                        .Should().Throw<PermanentJobException>();

    [Fact]
    public void DatabaseSelection_ShouldRespectConfiguration()
    {
        var config = new RedisConnectionConfig { Database = 2, AllowDatabaseSelection = false };

        FluentActions.Invoking(() => RedisRules.EnsureAllowed(new RedisJobData { Operation = RedisOperation.Get, Key = "k", Database = 0 }, config, "Cache")).Should().Throw<PermanentJobException>();
        FluentActions.Invoking(() => RedisRules.EnsureAllowed(new RedisJobData { Operation = RedisOperation.Get, Key = "k", Database = -1 }, config, "Cache")).Should().NotThrow();
        FluentActions.Invoking(() => RedisRules.EnsureAllowed(new RedisJobData { Operation = RedisOperation.Get, Key = "k", Database = 2 }, config, "Cache")).Should().NotThrow();
    }
}

[Trait("Worker Unit Tests", "NoSqlWorker Elasticsearch/OpenSearch requests.")]
public class SearchRequestBuilderTests
{
    private static JsonElement Body(SearchRequest request) => JsonDocument.Parse(request.Body).RootElement;

    [Fact]
    public void Search_ShouldWrapBareQueryAndSetSize()
    {
        var request = SearchRequestBuilder.BuildSearch("logs", """{ "match": { "level": "error" } }""", 25, 1000);

        request.Method.Should().Be(HttpMethod.Post);
        request.Path.Should().Be("/logs/_search");
        Body(request).GetProperty("query").GetProperty("match").GetProperty("level").GetString().Should().Be("error");
        Body(request).GetProperty("size").GetInt32().Should().Be(25);
    }

    [Fact]
    public void Search_ShouldKeepFullBodyAndCapItsSize()
    {
        var request = SearchRequestBuilder.BuildSearch("logs", """{ "query": { "match_all": {} }, "aggs": { "by": { "terms": { "field": "x" } } }, "size": 50000 }""", 10, 1000);

        Body(request).GetProperty("size").GetInt32().Should().Be(1000);
        Body(request).TryGetProperty("aggs", out _).Should().BeTrue();
        Body(request).GetProperty("query").TryGetProperty("match_all", out _).Should().BeTrue();
    }

    [Fact]
    public void Search_WithoutQuery_ShouldMatchAll()
    {
        var request = SearchRequestBuilder.BuildSearch("logs", null, 0, 100);

        Body(request).GetProperty("size").GetInt32().Should().Be(100);
        Body(request).TryGetProperty("query", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("not json")]
    public void Search_ShouldRejectInvalidQueries(string query)
        => FluentActions.Invoking(() => SearchRequestBuilder.BuildSearch("logs", query, 10, 100)).Should().Throw<PermanentJobException>();

    [Theory]
    [InlineData(null, true)]
    [InlineData("{}", true)]
    [InlineData("""{ "match_all": {} }""", true)]
    [InlineData("""{ "query": { "match_all": {} } }""", true)]
    [InlineData("""{ "query": { "term": { "a": 1 } } }""", false)]
    [InlineData("""{ "term": { "a": 1 } }""", false)]
    [InlineData("""{ "size": 5 }""", true)]
    public void IsMatchAll_ShouldDetectEverythingQueries(string query, bool expected) => SearchRequestBuilder.IsMatchAll(query).Should().Be(expected);

    [Fact]
    public void Count_ShouldSendOnlyTheQuery()
    {
        var request = SearchRequestBuilder.BuildCount("logs", """{ "query": { "term": { "a": 1 } }, "size": 5, "aggs": {} }""");

        request.Path.Should().Be("/logs/_count");
        Body(request).EnumerateObject().Select(p => p.Name).Should().Equal("query");

        SearchRequestBuilder.BuildCount("logs", null).Body.Should().BeNull();
    }

    [Fact]
    public void Bulk_ShouldBuildNdjsonWithIds()
    {
        var request = SearchRequestBuilder.BuildBulk("users", """[ { "id": 7, "name": "a" }, { "id": "x/y", "name": "b" } ]""", "id", SearchBulkAction.Index, SearchRefresh.WaitFor, 100);

        request.Path.Should().Be("/_bulk?refresh=wait_for");
        request.ContentType.Should().Be("application/x-ndjson");
        request.Body.Should().EndWith("\n");

        var lines = request.Body.TrimEnd('\n').Split('\n');

        lines.Should().HaveCount(4);
        JsonDocument.Parse(lines[0]).RootElement.GetProperty("index").GetProperty("_index").GetString().Should().Be("users");
        JsonDocument.Parse(lines[0]).RootElement.GetProperty("index").GetProperty("_id").GetString().Should().Be("7");
        JsonDocument.Parse(lines[2]).RootElement.GetProperty("index").GetProperty("_id").GetString().Should().Be("x/y");
        JsonDocument.Parse(lines[3]).RootElement.GetProperty("name").GetString().Should().Be("b");
    }

    [Fact]
    public void Bulk_ShouldNotLetDocumentsBreakTheNdjson()
    {
        var request = SearchRequestBuilder.BuildBulk("users", """[ { "text": "line1\nline2 {\"index\":{}}" } ]""", null, SearchBulkAction.Index, SearchRefresh.None, 100);

        request.Body.TrimEnd('\n').Split('\n').Should().HaveCount(2);
    }

    [Theory]
    [InlineData("[]", null, SearchBulkAction.Index)]
    [InlineData("[1]", null, SearchBulkAction.Index)]
    [InlineData("""[ { "a": 1 } ]""", "id", SearchBulkAction.Index)]
    [InlineData("""[ { "id": { "x": 1 } } ]""", "id", SearchBulkAction.Index)]
    [InlineData("""[ { "a": 1 } ]""", null, SearchBulkAction.Create)]
    public void Bulk_ShouldRejectBadInput(string documents, string idField, SearchBulkAction action)
        => FluentActions.Invoking(() => SearchRequestBuilder.BuildBulk("users", documents, idField, action, SearchRefresh.None, 100)).Should().Throw<PermanentJobException>();

    [Fact]
    public void Bulk_ShouldRespectLimit()
        => FluentActions.Invoking(() => SearchRequestBuilder.BuildBulk("users", """[ {}, {}, {} ]""", null, SearchBulkAction.Index, SearchRefresh.None, 2))
                        .Should().Throw<PermanentJobException>().WithMessage("*over the limit*");

    [Fact]
    public void Index_ShouldEscapeIdAndUseCreateEndpoint()
    {
        SearchRequestBuilder.BuildIndex("users", """{ "a": 1 }""", "a/b c", SearchBulkAction.Index, SearchRefresh.True).Path.Should().Be("/users/_doc/a%2Fb%20c?refresh=true");
        SearchRequestBuilder.BuildIndex("users", """{ "a": 1 }""", "1", SearchBulkAction.Create, SearchRefresh.None).Path.Should().Be("/users/_create/1");

        var generated = SearchRequestBuilder.BuildIndex("users", """{ "a": 1 }""", null, SearchBulkAction.Index, SearchRefresh.None);

        generated.Method.Should().Be(HttpMethod.Post);
        generated.Path.Should().Be("/users/_doc");
    }

    [Fact]
    public void DeleteByQuery_ShouldCapWithMaxDocs()
    {
        var request = SearchRequestBuilder.BuildDeleteByQuery("logs", """{ "range": { "ts": { "lt": "now-30d" } } }""", 500, SearchRefresh.True);

        request.Path.Should().Be("/logs/_delete_by_query?conflicts=proceed&wait_for_completion=true&max_docs=500&refresh=true");
        Body(request).GetProperty("query").GetProperty("range").ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public void Reindex_ShouldBuildSourceDestAndMaxDocs()
    {
        var body = Body(SearchRequestBuilder.BuildReindex("old", "new", """{ "query": { "term": { "a": 1 } } }""", 1000, SearchRefresh.None));

        body.GetProperty("source").GetProperty("index").GetString().Should().Be("old");
        body.GetProperty("source").GetProperty("query").GetProperty("term").ValueKind.Should().Be(JsonValueKind.Object);
        body.GetProperty("dest").GetProperty("index").GetString().Should().Be("new");
        body.GetProperty("max_docs").GetInt32().Should().Be(1000);
    }

    [Theory]
    [InlineData("_security")]
    [InlineData("_all")]
    [InlineData("logs/../_cluster")]
    [InlineData("Logs")]
    [InlineData("-logs")]
    [InlineData("logs?x=1")]
    [InlineData("a b")]
    [InlineData(".security")]
    [InlineData("")]
    public void ValidateIndex_ShouldRejectDangerousNames(string index)
        => FluentActions.Invoking(() => SearchRequestBuilder.ValidateIndex(index, true, [])).Should().Throw<PermanentJobException>();

    [Fact]
    public void ValidateIndex_ShouldAllowPatternsOnlyForReads()
    {
        SearchRequestBuilder.ValidateIndex("logs-*,metrics", true, []).Should().Equal("logs-*", "metrics");
        FluentActions.Invoking(() => SearchRequestBuilder.ValidateIndex("logs-*", false, [])).Should().Throw<PermanentJobException>();
        FluentActions.Invoking(() => SearchRequestBuilder.ValidateIndex("a,b", false, [])).Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData("logs-*", "logs-2026", true)]
    [InlineData("logs-*", "logs-2026*", true)]
    [InlineData("logs-*", "*", false)]
    [InlineData("logs-*", "lo*", false)]
    [InlineData("logs-*", "metrics", false)]
    [InlineData("logs-*-prod", "logs-*", false)]
    [InlineData("users", "users", true)]
    [InlineData("users", "users2", false)]
    [InlineData(".kibana*", ".kibana_1", true)]
    public void PatternCovers_ShouldKeepWildcardsInsideAllowedPatterns(string allowed, string requested, bool expected)
        => SearchRequestBuilder.PatternCovers(allowed, requested).Should().Be(expected);

    [Fact]
    public void ValidateIndex_ShouldEnforceAllowedIndices()
    {
        FluentActions.Invoking(() => SearchRequestBuilder.ValidateIndex("users", true, ["logs-*"])).Should().Throw<PermanentJobException>();
        SearchRequestBuilder.ValidateIndex("logs-a,logs-b", true, ["logs-*"]).Should().HaveCount(2);
    }

    [Fact]
    public void Authorization_ShouldPreferApiKey()
    {
        SearchRequestBuilder.BuildAuthorization("u", "p", "abc==").ToString().Should().Be("ApiKey abc==");
        SearchRequestBuilder.BuildAuthorization("u", "p", null).ToString().Should().Be("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("u:p")));
        SearchRequestBuilder.BuildAuthorization(null, null, null).Should().BeNull();
    }

    [Fact]
    public void EffectiveCredentials_ShouldUseJobCredentialsAsAWhole()
    {
        var config = new SearchConnectionConfig { Username = "cfg", Password = "cfg-pass", ApiKey = "cfg-key" };

        SearchRequestBuilder.EffectiveCredentials(config, null).Should().Be(("cfg", "cfg-pass", "cfg-key"));
        SearchRequestBuilder.EffectiveCredentials(config, new NoSqlCredentials { Username = "job", Password = "job-pass" }).Should().Be(("job", "job-pass", (string)null));
    }

    [Theory]
    [InlineData(400, true)]
    [InlineData(401, true)]
    [InlineData(404, true)]
    [InlineData(409, true)]
    [InlineData(429, false)]
    [InlineData(503, false)]
    public void IsPermanentStatus_ShouldSeparateRetryable(int status, bool expected) => SearchRequestBuilder.IsPermanentStatus(status).Should().Be(expected);
}
