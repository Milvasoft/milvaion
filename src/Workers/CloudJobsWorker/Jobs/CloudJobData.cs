using CloudJobsWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace CloudJobsWorker.Jobs;

#region Shared

/// <summary>
/// Wait settings of jobs that start a remote run and poll it until it finishes.
/// </summary>
public abstract class WaitableJobDataBase
{
    /// <summary>
    /// Waits until the remote run finishes and fails the job when the run fails. False returns as soon as the run started.
    /// </summary>
    [DefaultValue(true)]
    [Description("Wait for the run to finish (false returns right after it started)")]
    public bool Wait { get; set; } = true;

    /// <summary>
    /// Seconds between status checks. Empty uses the worker's default; the worker's minimum applies.
    /// </summary>
    [Range(1, 3600)]
    [Description("Seconds between status checks (empty = worker default)")]
    public int? PollIntervalSeconds { get; set; }

    /// <summary>
    /// Longest wait for the run, in minutes. The worker's MaxWaitMinutes caps it.
    /// </summary>
    [DefaultValue(60)]
    [Range(1, 10080)]
    [Description("Longest wait for the run, in minutes")]
    public int TimeoutMinutes { get; set; } = 60;

    /// <summary>
    /// Stops the remote run when the wait times out. The run is always asked to stop when the job is cancelled.
    /// </summary>
    [DefaultValue(true)]
    [Description("Stop the remote run when the wait times out")]
    public bool CancelOnTimeout { get; set; } = true;
}

#endregion

#region AWS

/// <summary>
/// Lambda invocation type.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LambdaInvocationType
{
    /// <summary>Synchronous: waits for the function and returns its response.</summary>
    RequestResponse,

    /// <summary>Asynchronous: Lambda queues the event and returns at once.</summary>
    Event,

    /// <summary>Checks parameters and permissions without running the function.</summary>
    DryRun
}

/// <summary>
/// Invokes an AWS Lambda function (Kestra aws.lambda.Invoke).
/// </summary>
public class AwsLambdaInvokeJobData
{
    /// <summary>Dynamic enum key of the AWS connection names.</summary>
    public const string ConnectionsKey = "CloudJobsWorker:Aws";

    /// <summary>AWS connection configured on the worker.</summary>
    [Description("AWS connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for keys")]
    public AwsConnection Connection { get; set; }

    /// <summary>Function name, ARN or partial ARN.</summary>
    [Required]
    [Description("Function name or ARN")]
    public string FunctionName { get; set; }

    /// <summary>Version or alias. Empty invokes $LATEST.</summary>
    [Description("Version or alias (empty = $LATEST)")]
    public string Qualifier { get; set; }

    /// <summary>
    /// Invocation type.
    /// </summary>
    [DefaultValue(LambdaInvocationType.RequestResponse)]
    [Description("RequestResponse (wait for the result), Event (async) or DryRun")]
    public LambdaInvocationType InvocationType { get; set; } = LambdaInvocationType.RequestResponse;

    /// <summary>
    /// Event payload: a JSON object, or a string holding JSON. A workflow can map an earlier step's output here.
    /// </summary>
    [Description("Event payload (JSON)")]
    [CodeEditor(EditorKinds.Json)]
    public object Payload { get; set; }

    /// <summary>
    /// Writes the last 4 KB of the function's log to the job log (RequestResponse only).
    /// </summary>
    [DefaultValue(false)]
    [Description("Copy the function's log tail into the job log")]
    public bool IncludeLogTail { get; set; }

    /// <summary>
    /// Fails the job when the function returns an error. False returns the error payload as the result.
    /// </summary>
    [DefaultValue(true)]
    [Description("Fail the job when the function returns an error")]
    public bool FailOnFunctionError { get; set; } = true;
}

/// <summary>
/// Starts an AWS Glue job run and waits for it (Kestra aws.glue.StartJobRun).
/// </summary>
public class AwsGlueStartJobRunJobData : WaitableJobDataBase
{
    /// <summary>AWS connection configured on the worker.</summary>
    [Description("AWS connection configured on the worker")]
    [DynamicEnum(AwsLambdaInvokeJobData.ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for keys")]
    public AwsConnection Connection { get; set; }

    /// <summary>Glue job name.</summary>
    [Required]
    [Description("Glue job name")]
    public string JobName { get; set; }

    /// <summary>Job arguments, for example { "--input": "s3://bucket/in" }.</summary>
    [Description("Job arguments (e.g. \"--input\": \"s3://bucket/in\")")]
    public Dictionary<string, string> Arguments { get; set; }

    /// <summary>Worker type override, for example G.1X. Empty keeps the job's.</summary>
    [Description("Worker type (empty = job default)")]
    public string WorkerType { get; set; }

    /// <summary>Number of workers override. Empty keeps the job's.</summary>
    [Description("Number of workers (empty = job default)")]
    public int? NumberOfWorkers { get; set; }

    /// <summary>Glue's own run timeout in minutes. Empty keeps the job's.</summary>
    [Description("Glue run timeout in minutes (empty = job default)")]
    public int? JobTimeoutMinutes { get; set; }
}

/// <summary>
/// Runs an Amazon Athena query, waits for it and returns its rows (Kestra aws.athena.Query).
/// </summary>
public class AwsAthenaQueryJobData : WaitableJobDataBase
{
    /// <summary>AWS connection configured on the worker.</summary>
    [Description("AWS connection configured on the worker")]
    [DynamicEnum(AwsLambdaInvokeJobData.ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for keys")]
    public AwsConnection Connection { get; set; }

    /// <summary>SQL to run. Use ? placeholders with ExecutionParameters.</summary>
    [Required]
    [Description("SQL query (? placeholders take ExecutionParameters)")]
    [CodeEditor(EditorKinds.Sql)]
    public string Query { get; set; }

    /// <summary>Database. Empty uses the query's own qualification.</summary>
    [Description("Database")]
    public string Database { get; set; }

    /// <summary>Data catalog. Default: AwsDataCatalog.</summary>
    [DefaultValue("AwsDataCatalog")]
    [Description("Data catalog")]
    public string Catalog { get; set; } = "AwsDataCatalog";

    /// <summary>Workgroup. Default: primary.</summary>
    [DefaultValue("primary")]
    [Description("Workgroup")]
    public string WorkGroup { get; set; } = "primary";

    /// <summary>S3 location for results, for example s3://bucket/athena/. Empty uses the workgroup's.</summary>
    [Description("S3 output location (empty = workgroup default)")]
    public string OutputLocation { get; set; }

    /// <summary>Values for the query's ? placeholders, in order.</summary>
    [Description("Values for ? placeholders, in order")]
    public List<string> ExecutionParameters { get; set; }

    /// <summary>
    /// Most rows to return. 0 returns none (only the query's statistics). The worker's MaxAthenaRows caps it.
    /// </summary>
    [DefaultValue(1000)]
    [Range(0, 1000000)]
    [Description("Most rows to return (0 = none)")]
    public int MaxRows { get; set; } = 1000;

    /// <summary>
    /// Returns integers, floating-point numbers, decimals and booleans as JSON values instead of text.
    /// </summary>
    [DefaultValue(true)]
    [Description("Convert numbers and booleans from text")]
    public bool ConvertTypes { get; set; } = true;
}

/// <summary>
/// An ECS container override.
/// </summary>
public class EcsContainerOverride
{
    /// <summary>Container name in the task definition.</summary>
    [Required]
    [Description("Container name")]
    public string Name { get; set; }

    /// <summary>Command that replaces the image's.</summary>
    [Description("Command")]
    public List<string> Command { get; set; }

    /// <summary>Environment variables to add or replace.</summary>
    [Description("Environment variables")]
    public Dictionary<string, string> Environment { get; set; }
}

/// <summary>
/// Runs an Amazon ECS task and waits for it to stop (Kestra aws.ecs RunTask).
/// </summary>
public class AwsEcsRunTaskJobData : WaitableJobDataBase
{
    /// <summary>AWS connection configured on the worker.</summary>
    [Description("AWS connection configured on the worker")]
    [DynamicEnum(AwsLambdaInvokeJobData.ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for keys")]
    public AwsConnection Connection { get; set; }

    /// <summary>Cluster name or ARN. Empty uses the default cluster.</summary>
    [Description("Cluster (empty = default)")]
    public string Cluster { get; set; }

    /// <summary>Task definition family[:revision] or ARN.</summary>
    [Required]
    [Description("Task definition (family[:revision] or ARN)")]
    public string TaskDefinition { get; set; }

    /// <summary>Launch type: FARGATE, EC2 or EXTERNAL. Empty uses the cluster's capacity provider strategy.</summary>
    [Description("FARGATE, EC2 or EXTERNAL (empty = cluster default)")]
    public string LaunchType { get; set; }

    /// <summary>Fargate platform version. Empty is LATEST.</summary>
    [Description("Fargate platform version")]
    public string PlatformVersion { get; set; }

    /// <summary>Subnets for awsvpc networking (required for Fargate).</summary>
    [Description("Subnets (awsvpc / Fargate)")]
    public List<string> Subnets { get; set; }

    /// <summary>Security groups for awsvpc networking.</summary>
    [Description("Security groups (awsvpc / Fargate)")]
    public List<string> SecurityGroups { get; set; }

    /// <summary>Gives the task a public IP (awsvpc).</summary>
    [DefaultValue(false)]
    [Description("Assign a public IP (awsvpc)")]
    public bool AssignPublicIp { get; set; }

    /// <summary>Container overrides.</summary>
    [Description("Container overrides: command and environment per container")]
    public List<EcsContainerOverride> ContainerOverrides { get; set; }

    /// <summary>StartedBy tag of the task. Default: milvaion.</summary>
    [DefaultValue("milvaion")]
    [Description("StartedBy tag")]
    public string StartedBy { get; set; } = "milvaion";
}

#endregion

#region Databricks

/// <summary>
/// Triggers a Databricks job (run-now) and waits for the run (Kestra databricks.job.SubmitRun / run-now).
/// </summary>
public class DatabricksRunJobData : WaitableJobDataBase
{
    /// <summary>Dynamic enum key of the Databricks workspace names.</summary>
    public const string ConnectionsKey = "CloudJobsWorker:Databricks";

    /// <summary>Databricks workspace configured on the worker.</summary>
    [Description("Databricks workspace configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for the token")]
    public DatabricksConnection Connection { get; set; }

    /// <summary>Job id.</summary>
    [Required]
    [Description("Databricks job id")]
    public long JobId { get; set; }

    /// <summary>Job-level parameters.</summary>
    [Description("Job parameters")]
    public Dictionary<string, string> JobParameters { get; set; }

    /// <summary>Notebook parameters (legacy notebook tasks).</summary>
    [Description("Notebook parameters (legacy notebook tasks)")]
    public Dictionary<string, string> NotebookParameters { get; set; }

    /// <summary>
    /// Counts a run that ended SUCCESS_WITH_FAILURES as a success.
    /// </summary>
    [DefaultValue(false)]
    [Description("Treat SUCCESS_WITH_FAILURES as success")]
    public bool AllowSuccessWithFailures { get; set; }
}

#endregion

#region Google Cloud

/// <summary>
/// Executes a Google Cloud Run job and waits for the execution (Kestra gcp.runner / Cloud Run jobs).
/// </summary>
public class GcpCloudRunJobExecuteJobData : WaitableJobDataBase
{
    /// <summary>Dynamic enum key of the Google Cloud connection names.</summary>
    public const string ConnectionsKey = "CloudJobsWorker:Gcp";

    /// <summary>Google Cloud connection configured on the worker.</summary>
    [Description("Google Cloud connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for the key JSON")]
    public GcpConnection Connection { get; set; }

    /// <summary>Job id, or its full name projects/{project}/locations/{region}/jobs/{job}.</summary>
    [Required]
    [Description("Job id or projects/{p}/locations/{r}/jobs/{j}")]
    public string JobName { get; set; }

    /// <summary>Region of the job. Empty uses the connection's.</summary>
    [Description("Region (empty = connection default)")]
    public string Region { get; set; }

    /// <summary>Container to override. Empty overrides the job's only container.</summary>
    [Description("Container name for the overrides (empty = the only container)")]
    public string ContainerName { get; set; }

    /// <summary>Arguments that replace the container's.</summary>
    [Description("Container arguments")]
    public List<string> Args { get; set; }

    /// <summary>Environment variables to add or replace.</summary>
    [Description("Environment variables")]
    public Dictionary<string, string> Environment { get; set; }

    /// <summary>Task count override. Empty keeps the job's.</summary>
    [Description("Task count (empty = job default)")]
    public int? TaskCount { get; set; }

    /// <summary>Per-task timeout override in seconds. Empty keeps the job's.</summary>
    [Description("Task timeout in seconds (empty = job default)")]
    public int? TaskTimeoutSeconds { get; set; }
}

#endregion

#region Azure

/// <summary>
/// Starts an Azure Container Apps job execution and waits for it (Kestra azure.batch / Container Apps jobs).
/// </summary>
public class AzureContainerAppsJobStartJobData : WaitableJobDataBase
{
    /// <summary>Dynamic enum key of the Azure connection names.</summary>
    public const string ConnectionsKey = "CloudJobsWorker:Azure";

    /// <summary>Azure connection configured on the worker.</summary>
    [Description("Azure connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for the client secret")]
    public AzureConnection Connection { get; set; }

    /// <summary>Resource group of the job.</summary>
    [Required]
    [Description("Resource group")]
    public string ResourceGroup { get; set; }

    /// <summary>Container Apps job name.</summary>
    [Required]
    [Description("Container Apps job name")]
    public string JobName { get; set; }

    /// <summary>
    /// Execution template override, as the API's JobExecutionTemplate: { "containers": [ { "name", "image", "args", "env" } ] }.
    /// </summary>
    [Description("Template override JSON ({ \"containers\": [...], \"initContainers\": [...] })")]
    [CodeEditor(EditorKinds.Json)]
    public object TemplateOverride { get; set; }

    /// <summary>Resource Manager API version.</summary>
    [DefaultValue("2024-03-01")]
    [Description("Microsoft.App API version")]
    public string ApiVersion { get; set; } = "2024-03-01";
}

/// <summary>
/// HTTP method of a function call.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FunctionHttpMethod
{
    /// <summary>POST.</summary>
    POST,

    /// <summary>GET.</summary>
    GET,

    /// <summary>PUT.</summary>
    PUT,

    /// <summary>PATCH.</summary>
    PATCH,

    /// <summary>DELETE.</summary>
    DELETE
}

/// <summary>
/// Calls an HTTP-triggered Azure Function with its function key (Kestra azure.functions HttpFunction).
/// </summary>
public class AzureFunctionInvokeJobData
{
    /// <summary>Dynamic enum key of the function app names.</summary>
    public const string ConnectionsKey = "CloudJobsWorker:AzureFunctions";

    /// <summary>Function app configured on the worker.</summary>
    [Description("Function app configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for the function key")]
    public AzureFunctionConnection Connection { get; set; }

    /// <summary>Function name; called at {BaseUrl}/api/{FunctionName}.</summary>
    [Description("Function name (called at {BaseUrl}/api/{FunctionName})")]
    public string FunctionName { get; set; }

    /// <summary>Full function URL, instead of the connection's BaseUrl and FunctionName.</summary>
    [Description("Full function URL (instead of BaseUrl + FunctionName)")]
    public string Url { get; set; }

    /// <summary>HTTP method.</summary>
    [DefaultValue(FunctionHttpMethod.POST)]
    [Description("HTTP method")]
    public FunctionHttpMethod Method { get; set; } = FunctionHttpMethod.POST;

    /// <summary>Request body: a JSON object (sent as application/json) or text.</summary>
    [Description("Request body (JSON or text)")]
    [CodeEditor(EditorKinds.Json)]
    public object Body { get; set; }

    /// <summary>Content type of a text body. Default: application/json for JSON, text/plain for text.</summary>
    [Description("Content type (empty = by body)")]
    public string ContentType { get; set; }

    /// <summary>Request headers.</summary>
    [Description("Headers")]
    public Dictionary<string, string> Headers { get; set; }

    /// <summary>Query parameters.</summary>
    [Description("Query parameters")]
    public Dictionary<string, string> Query { get; set; }

    /// <summary>Request timeout in seconds. HTTP-triggered functions on the Consumption plan answer within 230 seconds.</summary>
    [DefaultValue(230)]
    [Range(1, 3600)]
    [Description("Timeout in seconds")]
    public int TimeoutSeconds { get; set; } = 230;

    /// <summary>
    /// Fails the job on a non-success status code. 4xx fails without retries, 5xx and 429 are retried.
    /// </summary>
    [DefaultValue(true)]
    [Description("Fail on non-2xx status codes")]
    public bool FailOnErrorStatus { get; set; } = true;
}

#endregion
