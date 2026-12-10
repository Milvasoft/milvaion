namespace CloudJobsWorker.Jobs;

/// <summary>
/// Result of a cloud job.
/// </summary>
public class CloudJobResult
{
    /// <summary>Provider: Aws, Databricks, Gcp or Azure.</summary>
    public string Provider { get; set; }

    /// <summary>Operation, for example GlueStartJobRun.</summary>
    public string Operation { get; set; }

    /// <summary>Id of the remote run: Glue run id, Athena query id, ECS task ARN, Databricks run id, execution name.</summary>
    public string RunId { get; set; }

    /// <summary>Last state the provider reported.</summary>
    public string State { get; set; }

    /// <summary>Whether the job waited for the run to finish.</summary>
    public bool Waited { get; set; }

    /// <summary>True when the run succeeded; null when the job did not wait.</summary>
    public bool? Succeeded { get; set; }

    /// <summary>Time the job spent, in milliseconds.</summary>
    public long DurationMs { get; set; }

    /// <summary>Message the provider gave, if any.</summary>
    public string Message { get; set; }

    /// <summary>Output: the function response, the query rows or the like.</summary>
    public object Output { get; set; }

    /// <summary>Whether Output was cut to the worker's MaxResultBytes or the row limit.</summary>
    public bool OutputTruncated { get; set; }

    /// <summary>Provider-specific details (console URL, statistics, exit codes).</summary>
    public Dictionary<string, object> Details { get; set; } = [];
}
