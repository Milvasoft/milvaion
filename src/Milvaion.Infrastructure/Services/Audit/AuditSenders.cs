using Milvaion.Application.Audit;
using Milvaion.Application.Utils;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace Milvaion.Infrastructure.Services.Audit;

/// <summary>
/// Delivers a batch of audit events to one destination. Throws <see cref="AuditDeliveryException"/> when it was not accepted.
/// </summary>
public interface IAuditSender
{
    /// <summary>Sends the events, in order.</summary>
    Task SendAsync(IReadOnlyList<AuditEvent> events, CancellationToken cancellationToken);
}

/// <summary>
/// A batch the destination did not accept. The message is safe to show: it never carries the credential.
/// </summary>
public sealed class AuditDeliveryException(string message, Exception inner = null) : Exception(message, inner);

/// <summary>
/// Creates the sender of a forwarder.
/// </summary>
public static class AuditSenders
{
    /// <summary>Name of the HTTP client of the HTTP and OTLP forwarders.</summary>
    public const string HttpClientName = "milvaion-audit-forwarder";

    /// <summary>How long one delivery may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The sender for <paramref name="type"/>.
    /// </summary>
    public static IAuditSender Create(AuditForwarderType type, AuditForwarderSettings settings, IHttpClientFactory httpClientFactory) => type switch
    {
        AuditForwarderType.Syslog => new SyslogAuditSender(settings),
        AuditForwarderType.Http => new HttpAuditSender(settings, httpClientFactory),
        AuditForwarderType.Otlp => new OtlpAuditSender(settings, httpClientFactory),
        _ => throw new AuditDeliveryException($"Unknown forwarder type {type}.")
    };

    /// <summary>Host name written into the events.</summary>
    public static string HostName { get; } = Environment.MachineName;

    /// <summary>
    /// The OTLP logs address for a collector address: /v1/logs is added unless it is there.
    /// </summary>
    public static string OtlpLogsUrl(string url)
    {
        var trimmed = url.TrimEnd('/');

        return trimmed.EndsWith("/v1/logs", StringComparison.OrdinalIgnoreCase) ? trimmed : $"{trimmed}/v1/logs";
    }

    internal static async Task PostAsync(IHttpClientFactory factory, AuditForwarderSettings settings, string url, string body, string contentType, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, contentType)
        };

        if (!string.IsNullOrWhiteSpace(settings.AuthHeaderName) && !string.IsNullOrEmpty(settings.AuthHeaderValue))
            if (!request.Headers.TryAddWithoutValidation(settings.AuthHeaderName.Trim(), settings.AuthHeaderValue))
                throw new AuditDeliveryException($"The request cannot carry the credential in the '{settings.AuthHeaderName.Trim()}' header; choose another header name.");

        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Milvaion", MilvaionVersion.Current));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        HttpResponseMessage response;

        try
        {
            response = await factory.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AuditDeliveryException($"No answer within {Timeout.TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new AuditDeliveryException(ex.HttpRequestError == HttpRequestError.Unknown ? ex.Message : $"Connection failed: {ex.HttpRequestError}.", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new AuditDeliveryException($"The destination answered HTTP {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
    }
}

/// <summary>
/// Syslog over UDP, TCP or TLS. TCP and TLS use octet-counting framing; one connection carries one batch.
/// </summary>
public sealed class SyslogAuditSender(AuditForwarderSettings settings) : IAuditSender
{
    /// <inheritdoc/>
    public async Task SendAsync(IReadOnlyList<AuditEvent> events, CancellationToken cancellationToken)
    {
        var port = settings.Port ?? (settings.Protocol == SyslogProtocol.Tls ? 6514 : 514);
        var messages = events.Select(Message).ToList();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AuditSenders.Timeout);

        try
        {
            if (settings.Protocol == SyslogProtocol.Udp)
            {
                using var udp = new UdpClient();

                udp.Connect(settings.Host, port);

                foreach (var message in messages)
                {
                    var bytes = Encoding.UTF8.GetBytes(message);

                    // A datagram larger than this does not get through most networks.
                    await udp.SendAsync(bytes.Length <= 8192 ? bytes : bytes[..8192], timeout.Token);
                }

                return;
            }

            using var tcp = new TcpClient { NoDelay = true };

            await tcp.ConnectAsync(settings.Host, port, timeout.Token);

            Stream stream = tcp.GetStream();

            if (settings.Protocol == SyslogProtocol.Tls)
            {
                var tls = new SslStream(stream, leaveInnerStreamOpen: false);

                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = settings.Host }, timeout.Token);

                stream = tls;
            }

            await using (stream)
            {
                foreach (var message in messages)
                    await stream.WriteAsync(AuditEventFormatter.OctetCounted(message), timeout.Token);

                await stream.FlushAsync(timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AuditDeliveryException($"No answer within {AuditSenders.Timeout.TotalSeconds:0} seconds.");
        }
        catch (SocketException ex)
        {
            throw new AuditDeliveryException($"Connection failed: {ex.SocketErrorCode}.", ex);
        }
        catch (System.Security.Authentication.AuthenticationException ex)
        {
            throw new AuditDeliveryException($"TLS handshake failed: {ex.Message}", ex);
        }
        catch (IOException ex)
        {
            throw new AuditDeliveryException($"The connection broke: {ex.Message}", ex);
        }
    }

    private string Message(AuditEvent e)
    {
        var body = settings.Format switch
        {
            SyslogFormat.Leef => AuditEventFormatter.ToLeef(e, MilvaionVersion.Current),
            SyslogFormat.Json => AuditEventFormatter.ToJsonLine(e),
            _ => AuditEventFormatter.ToCef(e, MilvaionVersion.Current)
        };

        return AuditEventFormatter.ToSyslog(e, settings.Facility, AuditSenders.HostName, settings.AppName, body);
    }
}

/// <summary>
/// HTTP POST of a JSON array, JSON lines or Splunk HEC envelopes.
/// </summary>
public sealed class HttpAuditSender(AuditForwarderSettings settings, IHttpClientFactory httpClientFactory) : IAuditSender
{
    /// <inheritdoc/>
    public Task SendAsync(IReadOnlyList<AuditEvent> events, CancellationToken cancellationToken)
    {
        var (body, contentType) = settings.HttpFormat switch
        {
            HttpAuditFormat.JsonLines => (string.Join('\n', events.Select(AuditEventFormatter.ToJsonLine)), "application/x-ndjson"),
            HttpAuditFormat.SplunkHec => (string.Join('\n', events.Select(e => AuditEventFormatter.ToSplunkHec(e, AuditSenders.HostName, settings.SplunkIndex, settings.SplunkSourceType))), "application/json"),
            _ => (new System.Text.Json.Nodes.JsonArray([.. events.Select(e => (System.Text.Json.Nodes.JsonNode)e.ToJson())]).ToJsonString(), "application/json")
        };

        return AuditSenders.PostAsync(httpClientFactory, settings, settings.Url, body, contentType, cancellationToken);
    }
}

/// <summary>
/// OpenTelemetry logs over OTLP/HTTP with a JSON body.
/// </summary>
public sealed class OtlpAuditSender(AuditForwarderSettings settings, IHttpClientFactory httpClientFactory) : IAuditSender
{
    /// <inheritdoc/>
    public Task SendAsync(IReadOnlyList<AuditEvent> events, CancellationToken cancellationToken)
        => AuditSenders.PostAsync(httpClientFactory,
                                  settings,
                                  AuditSenders.OtlpLogsUrl(settings.Url),
                                  AuditEventFormatter.ToOtlp(events, AuditSenders.HostName, MilvaionVersion.Current),
                                  "application/json",
                                  cancellationToken);
}
