using System.Net.WebSockets;
using System.Text;

namespace Milvaion.IntegrationTests.TestBase;

/// <summary>
/// A raw connection to the jobs hub, as a browser opens it.
/// </summary>
public sealed class HubSocket : IDisposable
{
    private readonly WebSocket _socket;
    private readonly Task _closed;
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private HubSocket(WebSocket socket)
    {
        _socket = socket;
        _closed = ReadToEndAsync();
    }

    public static async Task<HubSocket> OpenAsync(CustomWebApplicationFactory factory, string token)
    {
        var socket = await factory.Server.CreateWebSocketClient().ConnectAsync(new Uri($"ws://localhost/hubs/jobs?access_token={token}"), CancellationToken.None);

        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"), WebSocketMessageType.Text, true, CancellationToken.None);

        return new HubSocket(socket);
    }

    /// <summary>True when the hub greeted the client, false when the connection ended first.</summary>
    public async Task<bool> IsConnectedAsync() => await Task.WhenAny(_connected.Task, _closed).WaitAsync(TimeSpan.FromSeconds(20)) == _connected.Task;

    public async Task<bool> IsClosedWithinAsync(TimeSpan time) => await Task.WhenAny(_closed, Task.Delay(time)) == _closed;

    private async Task ReadToEndAsync()
    {
        var buffer = new byte[4096];
        var text = new StringBuilder();

        try
        {
            while (true)
            {
                var result = await _socket.ReceiveAsync(buffer, CancellationToken.None);

                if (result.MessageType == WebSocketMessageType.Close)
                    return;

                if (text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count)).ToString().Contains("\"Connected\""))
                    _connected.TrySetResult();
            }
        }
        catch (Exception)
        {
            // Aborted by the server.
        }
    }

    public void Dispose() => _socket.Dispose();
}
