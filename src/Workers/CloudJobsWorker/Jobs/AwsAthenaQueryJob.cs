using Amazon.Athena;
using Amazon.Athena.Model;
using Amazon.Runtime;
using CloudJobsWorker.Options;
using CloudJobsWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;

namespace CloudJobsWorker.Jobs;

/// <summary>
/// Runs an Amazon Athena query, polls it until it ends and returns up to MaxRows rows (Kestra aws.athena.Query).
/// </summary>
public class AwsAthenaQueryJob(IOptions<CloudJobsWorkerOptions> options) : IAsyncJobWithResult<AwsAthenaQueryJobData, CloudJobResult>
{
    private readonly CloudJobsWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<CloudJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<AwsAthenaQueryJobData>() ?? throw new PermanentJobException("AwsAthenaQueryJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Query))
            throw new PermanentJobException("Query is required.");

        if (data.MaxRows < 0)
            throw new PermanentJobException("MaxRows cannot be negative.");

        var settings = CloudJobMapping.PollSettingsFor(data, _options);
        var connection = ConnectionResolver.Resolve("AWS", _options.Aws, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var maxRows = Math.Min(data.MaxRows, _options.MaxAthenaRows);
        var stopwatch = Stopwatch.StartNew();

        using var athena = AwsClients.Create<AmazonAthenaClient, AmazonAthenaConfig>(connection, (c, cfg) => new AmazonAthenaClient(c, cfg), cfg => new AmazonAthenaClient(cfg));

        var request = new StartQueryExecutionRequest
        {
            QueryString = data.Query,
            WorkGroup = string.IsNullOrWhiteSpace(data.WorkGroup) ? null : data.WorkGroup,
            // The same occurrence (a retry) gets the same query back instead of running it twice.
            ClientRequestToken = context.OccurrenceId.ToString("N")
        };

        if (!string.IsNullOrWhiteSpace(data.Database) || !string.IsNullOrWhiteSpace(data.Catalog))
            request.QueryExecutionContext = new QueryExecutionContext { Database = NullIfEmpty(data.Database), Catalog = NullIfEmpty(data.Catalog) };

        if (!string.IsNullOrWhiteSpace(data.OutputLocation))
            request.ResultConfiguration = new ResultConfiguration { OutputLocation = data.OutputLocation };

        if (data.ExecutionParameters is { Count: > 0 })
            request.ExecutionParameters = [.. data.ExecutionParameters];

        string queryId;

        try
        {
            queryId = (await athena.StartQueryExecutionAsync(request, context.CancellationToken)).QueryExecutionId;
        }
        catch (AmazonServiceException ex) when (AwsClients.IsPermanent(ex))
        {
            throw new PermanentJobException($"Athena refused the query: {ex.ErrorCode} {ex.Message}", ex);
        }

        context.LogInformation($"Started Athena query {queryId} in workgroup '{request.WorkGroup ?? "primary"}'");

        var result = new CloudJobResult { Provider = "Aws", Operation = "AthenaQuery", RunId = queryId, State = "QUEUED", Waited = data.Wait };

        if (!data.Wait)
        {
            result.DurationMs = stopwatch.ElapsedMilliseconds;
            return result;
        }

        string statementType = null;

        var final = await RunPoller.WaitAsync($"Athena query {queryId}",
            async ct =>
            {
                var execution = (await athena.GetQueryExecutionAsync(new GetQueryExecutionRequest { QueryExecutionId = queryId }, ct)).QueryExecution;
                var state = execution?.Status?.State?.Value ?? "UNKNOWN";

                statementType = execution?.StatementType?.Value;

                return new RunStatus(RunStates.Athena(state), state, execution?.Status?.AthenaError?.ErrorMessage ?? execution?.Status?.StateChangeReason, new Dictionary<string, object>
                {
                    ["dataScannedBytes"] = execution?.Statistics?.DataScannedInBytes,
                    ["engineExecutionMs"] = execution?.Statistics?.EngineExecutionTimeInMillis,
                    ["outputLocation"] = execution?.ResultConfiguration?.OutputLocation,
                    ["statementType"] = statementType
                });
            },
            settings,
            m => context.LogInformation(m),
            m => context.LogWarning(m),
            ct => athena.StopQueryExecutionAsync(new StopQueryExecutionRequest { QueryExecutionId = queryId }, ct),
            context.CancellationToken);

        result.State = final.State;
        result.Succeeded = true;
        result.Message = final.Message;

        foreach (var (key, value) in final.Details ?? new Dictionary<string, object>())
            result.Details[key] = value;

        if (maxRows > 0)
        {
            var (rows, truncated) = await ReadRowsAsync(athena, queryId, maxRows, data.ConvertTypes, skipHeader: !string.Equals(statementType, "DDL", StringComparison.OrdinalIgnoreCase), context.CancellationToken);

            result.Output = rows;
            result.OutputTruncated = truncated;
            result.Details["rowCount"] = rows.Count;

            context.LogInformation($"Read {rows.Count} row(s){(truncated ? $" (stopped at the limit of {maxRows})" : "")}");
        }

        result.DurationMs = stopwatch.ElapsedMilliseconds;

        return result;
    }

    private static async Task<(List<Dictionary<string, object>> Rows, bool Truncated)> ReadRowsAsync(IAmazonAthena athena, string queryId, int maxRows, bool convertTypes, bool skipHeader, CancellationToken cancellationToken)
    {
        var rows = new List<Dictionary<string, object>>();
        List<(string Name, string Type)> columns = null;
        string nextToken = null;
        var first = true;

        do
        {
            var page = await athena.GetQueryResultsAsync(new GetQueryResultsRequest
            {
                QueryExecutionId = queryId,
                NextToken = nextToken,
                MaxResults = Math.Clamp(maxRows - rows.Count + (first && skipHeader ? 1 : 0), 1, 1000)
            }, cancellationToken);

            columns ??= [.. (page.ResultSet?.ResultSetMetadata?.ColumnInfo ?? []).Select(c => (c.Name, c.Type))];

            var raw = (page.ResultSet?.Rows ?? []).Select(r => (IReadOnlyList<string>)[.. (r.Data ?? []).Select(d => d.VarCharValue)]).ToList();

            // The first row of a SELECT result repeats the column names.
            if (first && skipHeader && raw.Count > 0 && CloudJobMapping.IsAthenaHeaderRow(columns, raw[0]))
                raw.RemoveAt(0);

            first = false;

            var mapped = CloudJobMapping.AthenaRows(columns, raw, convertTypes);
            var room = maxRows - rows.Count;

            rows.AddRange(mapped.Take(room));

            if (mapped.Count > room)
                return (rows, true);

            nextToken = page.NextToken;

            if (rows.Count >= maxRows)
                return (rows, !string.IsNullOrEmpty(nextToken));
        }
        while (!string.IsNullOrEmpty(nextToken));

        return (rows, false);
    }

    private static string NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
