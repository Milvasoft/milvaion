using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Milvaion.IntegrationTests.TestBase;

/// <summary>
/// A TCP proxy in front of a real service that a test can switch off and on.
/// While it is down it behaves like an unreachable broker behind a load balancer or a Docker port: it accepts the
/// connection and then never answers, so a client waits until its own timeouts expire.
/// While it is up it forwards every byte to the target.
/// </summary>
public sealed class ToggleableTcpProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentBag<TcpClient> _held = [];
    private readonly ConcurrentBag<TcpClient> _forwarded = [];
    private readonly Task _acceptLoop;
    private volatile bool _up;

    public ToggleableTcpProxy(string targetHost, int targetPort, bool startUp)
    {
        _targetHost = targetHost;
        _targetPort = targetPort;
        _up = startUp;
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public bool IsUp => _up;

    /// <summary>
    /// Forward from now on. Connections held while down are closed, so clients reconnect.
    /// </summary>
    public void Up()
    {
        _up = true;

        while (_held.TryTake(out var client))
            client.Dispose();
    }

    /// <summary>
    /// Stop forwarding: open connections are cut and new ones hang.
    /// </summary>
    public void Down()
    {
        _up = false;

        while (_forwarded.TryTake(out var client))
            client.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await _listener.AcceptTcpClientAsync(_stopping.Token);
            }
            catch
            {
                return;
            }

            if (!_up)
            {
                _held.Add(client);
                continue;
            }

            _forwarded.Add(client);
            _ = Task.Run(() => ForwardAsync(client));
        }
    }

    private async Task ForwardAsync(TcpClient client)
    {
        using var target = new TcpClient();

        try
        {
            await target.ConnectAsync(_targetHost, _targetPort, _stopping.Token);
            _forwarded.Add(target);

            var a = client.GetStream();
            var b = target.GetStream();

            await Task.WhenAny(a.CopyToAsync(b, _stopping.Token), b.CopyToAsync(a, _stopping.Token));
        }
        catch
        {
            // Connection cut by Down() or by either side.
        }
        finally
        {
            client.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();

        while (_held.TryTake(out var c))
            c.Dispose();

        while (_forwarded.TryTake(out var c))
            c.Dispose();

        try
        {
            await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Stopping.
        }

        _stopping.Dispose();
    }
}
