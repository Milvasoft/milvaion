using FluentAssertions;
using Milvaion.Application.Audit;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Audit;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using static Milvaion.UnitTests.InfrastructureTests.Audit.AuditTestSupport;

namespace Milvaion.UnitTests.InfrastructureTests.Audit;

[Trait("Infrastructure Unit Tests", "Audit syslog sender over UDP, TCP and TLS, against listeners on the loopback address only.")]
public class AuditSyslogSenderTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static AuditForwarderSettings Settings(int port, SyslogProtocol protocol, SyslogFormat format = SyslogFormat.Cef, int facility = 13, string appName = "milvaion") => new()
    {
        Host = "127.0.0.1",
        Port = port,
        Protocol = protocol,
        Format = format,
        Facility = facility,
        AppName = appName
    };

    /// <summary>Reads everything one TCP connection sends until the client closes it.</summary>
    private static async Task<byte[]> ReceiveAllAsync(TcpListener listener)
    {
        using var timeout = new CancellationTokenSource(_wait);
        using var client = await listener.AcceptTcpClientAsync(timeout.Token);
        using var buffer = new MemoryStream();

        await client.GetStream().CopyToAsync(buffer, timeout.Token);

        return buffer.ToArray();
    }

    /// <summary>Splits an RFC 6587 octet-counted stream; fails when a frame does not add up.</summary>
    private static List<string> Frames(byte[] stream)
    {
        var result = new List<string>();
        var position = 0;

        while (position < stream.Length)
        {
            var space = Array.IndexOf(stream, (byte)' ', position);
            var length = int.Parse(Encoding.ASCII.GetString(stream, position, space - position));

            result.Add(Encoding.UTF8.GetString(stream, space + 1, length));
            position = space + 1 + length;
        }

        position.Should().Be(stream.Length, "frames must account for every byte");

        return result;
    }

    private static TcpListener StartTcp()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);

        listener.Start();

        return listener;
    }

    [Fact]
    public async Task Tcp_ShouldSendOneOctetCountedFramePerEvent_InOrder()
    {
        var listener = StartTcp();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = ReceiveAllAsync(listener);

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Tcp)).SendAsync([Event(1), Event(2), Event(3)], default);

        var frames = Frames(await received);

        listener.Stop();

        frames.Should().HaveCount(3);
        frames.Should().OnlyContain(f => f.StartsWith("<") && f.Contains("CEF:0|Milvasoft|Milvaion|"));
        frames.Should().OnlyContain(f => f.Contains(" milvaion ") && f.Contains(" UpdateScheduledJob "));
    }

    [Fact]
    public async Task Tcp_Frame_ShouldCarryTheRfc5424Header_WithFacilityAndSeverityInThePriority()
    {
        var listener = StartTcp();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = ReceiveAllAsync(listener);

        // Facility 4, a denied event: severity 7 maps to syslog warning (4): 4 * 8 + 4 = 36.
        await new SyslogAuditSender(Settings(port, SyslogProtocol.Tcp, facility: 4, appName: "siem-feed"))
            .SendAsync([Event(outcome: AuditOutcome.Denied)], default);

        var frame = Frames(await received).Single();

        listener.Stop();

        frame.Should().StartWith("<36>1 2026-12-11T09:30:15.123000Z ");
        frame.Should().Contain(" siem-feed - UpdateScheduledJob - ");
    }

    [Theory]
    [InlineData(SyslogFormat.Cef, "CEF:0|Milvasoft|Milvaion|")]
    [InlineData(SyslogFormat.Leef, "LEEF:2.0|Milvasoft|Milvaion|")]
    [InlineData(SyslogFormat.Json, "{\"id\":")]
    public async Task Tcp_ShouldUseTheConfiguredBodyFormat(SyslogFormat format, string expectedStart)
    {
        var listener = StartTcp();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = ReceiveAllAsync(listener);

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Tcp, format)).SendAsync([Event()], default);

        var frame = Frames(await received).Single();

        listener.Stop();

        frame[(frame.IndexOf(" - ", frame.IndexOf("UpdateScheduledJob", StringComparison.Ordinal), StringComparison.Ordinal) + 3)..].Should().StartWith(expectedStart);
    }

    [Fact]
    public async Task Tcp_FrameLength_ShouldCountBytesNotCharacters()
    {
        var listener = StartTcp();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = ReceiveAllAsync(listener);

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Tcp, SyslogFormat.Cef)).SendAsync([Event(userName: "Buğra Kösen 🚀 日本語")], default);

        var bytes = await received;

        listener.Stop();

        var frame = Frames(bytes).Single();

        frame.Should().Contain("Buğra Kösen 🚀 日本語");
        Encoding.UTF8.GetByteCount(frame).Should().BeGreaterThan(frame.Length);
    }

    [Fact]
    public async Task Tcp_WithAVeryLongValue_ShouldNotTruncateOrSplitTheFrame()
    {
        var listener = StartTcp();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = ReceiveAllAsync(listener);

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Tcp, SyslogFormat.Json)).SendAsync([Event(userAgent: new string('u', 300_000)), Event(2)], default);

        var frames = Frames(await received);

        listener.Stop();

        frames.Should().HaveCount(2);
        JsonNode.Parse(frames[0][(frames[0].IndexOf('{'))..])["userAgent"].ToString().Should().HaveLength(300_000);
    }

    [Fact]
    public async Task Tcp_WithNewlinesAndSeparatorsInValues_ShouldStayOneFramePerEvent()
    {
        var listener = StartTcp();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = ReceiveAllAsync(listener);

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Tcp)).SendAsync([Event(1, userName: "a|b=c\nd\re^f", userAgent: "x\ny"), Event(2)], default);

        var frames = Frames(await received);

        listener.Stop();

        frames.Should().HaveCount(2);
        frames[0].Should().NotContain("\n").And.NotContain("\r");
    }

    [Fact]
    public async Task Tcp_WithNoEvents_ShouldConnectAndSendNothing()
    {
        var listener = StartTcp();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = ReceiveAllAsync(listener);

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Tcp)).SendAsync([], default);

        (await received).Should().BeEmpty();
        listener.Stop();
    }

    [Fact]
    public async Task Tcp_WithNothingListening_ShouldThrowADeliveryException()
    {
        var act = () => new SyslogAuditSender(Settings(FreePort(), SyslogProtocol.Tcp)).SendAsync([Event()], default);

        var ex = (await act.Should().ThrowAsync<AuditDeliveryException>()).Which;

        ex.Message.Should().StartWith("Connection failed: ConnectionRefused");
        ex.InnerException.Should().BeOfType<SocketException>();
    }

    [Fact]
    public async Task Tcp_WhenCancelledByTheCaller_ShouldNotBeReportedAsADeliveryFailure()
    {
        using var cts = new CancellationTokenSource();

        await cts.CancelAsync();

        var act = () => new SyslogAuditSender(Settings(FreePort(), SyslogProtocol.Tcp)).SendAsync([Event()], cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Tls_AgainstAServerThatDoesNotSpeakTls_ShouldFailTheHandshakeWithoutHanging()
    {
        var listener = StartTcp();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();

            // Read the ClientHello, answer with plain text and hang up.
            await stream.ReadAsync(new byte[512]);
            await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray());
        });

        var act = () => new SyslogAuditSender(Settings(port, SyslogProtocol.Tls)).SendAsync([Event()], default);

        var ex = (await act.Should().ThrowAsync<AuditDeliveryException>()).Which;

        ex.Message.Should().Match(m => m.StartsWith("TLS handshake failed") || m.StartsWith("The connection broke"));

        await server;
        listener.Stop();
    }

    [Fact]
    public async Task Tls_AgainstAClosedPort_ShouldReportAConnectionFailure()
    {
        var act = () => new SyslogAuditSender(Settings(FreePort(), SyslogProtocol.Tls)).SendAsync([Event()], default);

        (await act.Should().ThrowAsync<AuditDeliveryException>()).Which.Message.Should().StartWith("Connection failed:");
    }

    [Fact]
    public async Task Udp_ShouldSendOneDatagramPerEvent_WithoutFraming()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)server.Client.LocalEndPoint).Port;

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Udp, SyslogFormat.Json)).SendAsync([Event(1), Event(2)], default);

        using var timeout = new CancellationTokenSource(_wait);
        var first = Encoding.UTF8.GetString((await server.ReceiveAsync(timeout.Token)).Buffer);
        var second = Encoding.UTF8.GetString((await server.ReceiveAsync(timeout.Token)).Buffer);

        first.Should().StartWith("<").And.NotMatchRegex(@"^\d+ <");
        first.Should().Contain("\"chainIndex\":1");
        second.Should().Contain("\"chainIndex\":2");
    }

    [Fact]
    public async Task Udp_WithAnOversizedMessage_ShouldCutTheDatagramAt8192Bytes()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)server.Client.LocalEndPoint).Port;

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Udp, SyslogFormat.Json)).SendAsync([Event(userAgent: new string('u', 20_000))], default);

        using var timeout = new CancellationTokenSource(_wait);

        (await server.ReceiveAsync(timeout.Token)).Buffer.Should().HaveCount(8192);
    }

    [Fact]
    public async Task Udp_WithAMessageJustUnderTheLimit_ShouldSendItWhole()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)server.Client.LocalEndPoint).Port;

        await new SyslogAuditSender(Settings(port, SyslogProtocol.Udp, SyslogFormat.Json)).SendAsync([Event(userAgent: new string('u', 3000))], default);

        using var timeout = new CancellationTokenSource(_wait);
        var datagram = (await server.ReceiveAsync(timeout.Token)).Buffer;

        datagram.Length.Should().BeLessThan(8192);
        Encoding.UTF8.GetString(datagram).Should().EndWith("}");
    }

    [Fact]
    public async Task Udp_ToAClosedPort_ShouldNotFail_BecauseUdpGivesNoAnswer()
    {
        var act = () => new SyslogAuditSender(Settings(FreePort(), SyslogProtocol.Udp)).SendAsync([Event()], default);

        await act.Should().NotThrowAsync();
    }
}
