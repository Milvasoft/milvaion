using Amazon;
using Amazon.Runtime;
using CloudJobsWorker.Options;

namespace CloudJobsWorker.Services;

/// <summary>
/// AWS service clients of a connection.
/// </summary>
public static class AwsClients
{
    /// <summary>
    /// A client for the connection: its keys, or the default AWS credential chain when it has none.
    /// </summary>
    /// <typeparam name="TClient">Service client type.</typeparam>
    /// <typeparam name="TConfig">Service client configuration type.</typeparam>
    /// <param name="connection">The connection.</param>
    /// <param name="withCredentials">Creates the client with explicit credentials.</param>
    /// <param name="withDefaultChain">Creates the client with the default credential chain.</param>
    public static TClient Create<TClient, TConfig>(AwsConnection connection, Func<AWSCredentials, TConfig, TClient> withCredentials, Func<TConfig, TClient> withDefaultChain)
        where TConfig : ClientConfig, new()
    {
        var config = new TConfig();

        if (!string.IsNullOrWhiteSpace(connection.ServiceUrl))
        {
            config.ServiceURL = connection.ServiceUrl;

            if (!string.IsNullOrWhiteSpace(connection.Region))
                config.AuthenticationRegion = connection.Region;
        }
        else if (!string.IsNullOrWhiteSpace(connection.Region))
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(connection.Region);
        }

        if (string.IsNullOrWhiteSpace(connection.AccessKeyId))
            return withDefaultChain(config);

        AWSCredentials credentials = string.IsNullOrWhiteSpace(connection.SessionToken)
            ? new BasicAWSCredentials(connection.AccessKeyId, connection.SecretAccessKey)
            : new SessionAWSCredentials(connection.AccessKeyId, connection.SecretAccessKey, connection.SessionToken);

        return withCredentials(credentials, config);
    }

    /// <summary>
    /// Whether an AWS error is the caller's fault and will not go away on retry (validation, access, missing resource).
    /// </summary>
    public static bool IsPermanent(AmazonServiceException ex)
        => ex.ErrorType == ErrorType.Sender && (int)ex.StatusCode is >= 400 and < 500 and not 429
           && ex.ErrorCode is not ("ThrottlingException" or "TooManyRequestsException" or "Throttling" or "RequestLimitExceeded" or "ConcurrentRunsExceededException" or "ResourceNumberLimitExceededException");
}
