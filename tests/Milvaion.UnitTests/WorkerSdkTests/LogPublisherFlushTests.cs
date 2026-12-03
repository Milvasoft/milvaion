using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "LogPublisher flushes of concurrent jobs.")]
public class LogPublisherFlushTests
{
    /// <summary>
    /// A worker gateway on a local port that answers every request after a delay and counts them.
    /// </summary>
    private sealed class SlowGateway : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accepting;
        private int _logRequests;
        private int _logEntries;

        public SlowGateway(TimeSpan delay)
        {
            _listener.Start();
            _accepting = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    TcpClient client;

                    try
                    {
                        client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    _ = Task.Run(() => ServeAsync(client, delay));
                }
            });
        }

        public string BaseUrl => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public int LogRequests => Volatile.Read(ref _logRequests);

        public int LogEntries => Volatile.Read(ref _logEntries);

        private async Task ServeAsync(TcpClient client, TimeSpan delay)
        {
            using var _ = client;
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);

            try
            {
                while (true)
                {
                    var requestLine = await reader.ReadLineAsync();

                    if (string.IsNullOrEmpty(requestLine))
                        return;

                    var length = 0;
                    string line;

                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            length = int.Parse(line[15..].Trim());
                    }

                    var body = new char[length];
                    var read = 0;

                    while (read < length)
                        read += await reader.ReadAsync(body.AsMemory(read));

                    if (requestLine.Contains("/logs"))
                    {
                        Interlocked.Increment(ref _logRequests);
                        Interlocked.Add(ref _logEntries, new string(body).Split("\"OccurrenceId\"").Length - 1);
                    }

                    await Task.Delay(delay);

                    var answer = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\n\r\n{}");

                    await stream.WriteAsync(answer);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The client closed the connection.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _accepting;
        }
    }

    [Fact]
    public async Task ConcurrentFlushes_ShouldShareRequests_AndSendEveryLog()
    {
        await using var gateway = new SlowGateway(TimeSpan.FromMilliseconds(100));

        var options = new WorkerOptions
        {
            WorkerId = "flush-worker",
            Transport = new WorkerTransportSettings { Type = MessageTransportType.Http },
            Http = new HttpTransportSettings { BaseUrl = gateway.BaseUrl, ApiKey = "key" }
        };

        await using var publisher = new LogPublisher(options, NullLoggerFactory.Instance);

        // 30 jobs that each log and flush three times, as a job does around its start and end.
        var watch = Stopwatch.StartNew();

        await Task.WhenAll(Enumerable.Range(0, 30).Select(job => Task.Run(async () =>
        {
            var occurrenceId = Guid.CreateVersion7();

            for (var step = 0; step < 3; step++)
            {
                await publisher.PublishLogAsync(occurrenceId, "flush-worker", new OccurrenceLog { Timestamp = DateTime.UtcNow, Level = "Information", Message = $"{job}-{step}" });
                await publisher.FlushAsync();
            }
        })));

        watch.Stop();

        gateway.LogEntries.Should().Be(90);

        // One request per waiting caller would take 90 x 100 ms. Callers whose logs went out with another batch do not send.
        gateway.LogRequests.Should().BeLessThan(30);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4));
    }
}
