using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.ExternalScheduler;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "BufferedExternalEventPublisher unit tests.")]
public class BufferedExternalEventPublisherTests
{
    [Fact]
    public async Task Enqueue_ShouldReturnAtOnce_WhenTransportHangs()
    {
        var transport = new FakeTransport { Hang = true };
        await using var publisher = new BufferedExternalEventPublisher(Options(), transport, outbox: null, logger: null);

        var stopwatch = Stopwatch.StartNew();

        for (var i = 0; i < 1000; i++)
            publisher.Enqueue("q", Body(i));

        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task Events_ShouldBeSentInOrder_WhenBrokerReturns_MemoryOnly()
    {
        var transport = new FakeTransport { Fail = true };
        await using var publisher = new BufferedExternalEventPublisher(Options(), transport, outbox: null, logger: null);

        for (var i = 0; i < 50; i++)
            publisher.Enqueue("q", Body(i));

        await Task.Delay(300);
        transport.Sent.Should().BeEmpty();

        transport.Fail = false;

        (await publisher.FlushAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        transport.SentNumbers().Should().Equal(Enumerable.Range(0, 50));
    }

    [Fact]
    public async Task FullBuffer_ShouldDropOldestAndCountThem()
    {
        var transport = new FakeTransport { Fail = true };
        await using var publisher = new BufferedExternalEventPublisher(Options(capacity: 10), transport, outbox: null, logger: null);

        for (var i = 0; i < 100; i++)
            publisher.Enqueue("q", Body(i));

        await Task.Delay(300);

        transport.Fail = false;

        (await publisher.FlushAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();

        var sent = transport.SentNumbers();

        // At most one event the loop was holding when the buffer filled, plus the newest ten.
        sent.Should().BeInAscendingOrder();
        sent.Should().EndWith(Enumerable.Range(90, 10));
        publisher.DroppedCount.Should().Be(100 - sent.Count);
        publisher.DroppedCount.Should().BeGreaterThanOrEqualTo(89);
    }

    [Fact]
    public async Task DurableOutbox_ShouldKeepEventsAcrossRestart_AndSendThemInOrder()
    {
        var file = Path.Combine(Path.GetTempPath(), "milvaion-outbox-unit", $"{Guid.CreateVersion7():N}.db");

        var down = new FakeTransport { Fail = true };

        var first = new BufferedExternalEventPublisher(Options(), down, new ExternalEventOutbox(file, 1000), logger: null);

        for (var i = 0; i < 40; i++)
            first.Enqueue("q", Body(i));

        await Task.Delay(300);

        // The application stops while the broker is still down.
        await first.DisposeAsync();

        down.Sent.Should().BeEmpty();
        new ExternalEventOutbox(file, 1000).Count().Should().Be(40);

        // It starts again and the broker is back.
        var up = new FakeTransport();
        await using var second = new BufferedExternalEventPublisher(Options(), up, new ExternalEventOutbox(file, 1000), logger: null);

        second.Enqueue("q", Body(40));

        (await second.FlushAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        up.SentNumbers().Should().Equal(Enumerable.Range(0, 41));
        second.OutboxCount.Should().Be(0);
    }

    [Fact]
    public async Task DurableOutbox_ShouldDropOldest_WhenFull()
    {
        var file = Path.Combine(Path.GetTempPath(), "milvaion-outbox-unit", $"{Guid.CreateVersion7():N}.db");
        var transport = new FakeTransport { Fail = true };

        await using var publisher = new BufferedExternalEventPublisher(Options(), transport, new ExternalEventOutbox(file, 20), logger: null);

        for (var i = 0; i < 60; i++)
            publisher.Enqueue("q", Body(i));

        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (publisher.DroppedCount < 40 && DateTime.UtcNow < deadline)
            await Task.Delay(50);

        transport.Fail = false;

        (await publisher.FlushAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();

        transport.SentNumbers().Should().Equal(Enumerable.Range(40, 20));
        publisher.DroppedCount.Should().Be(40);
    }

    private static WorkerOptions Options(int capacity = 10_000) => new()
    {
        WorkerId = "unit",
        ExternalScheduler = new MilvaionExternalSchedulerOptions
        {
            Source = "Quartz",
            BufferCapacity = capacity,
            RetryIntervalSeconds = 0
        }
    };

    private static byte[] Body(int i) => Encoding.UTF8.GetBytes(i.ToString());

    private sealed class FakeTransport : IExternalEventTransport
    {
        public volatile bool Fail;
        public volatile bool Hang;
        public ConcurrentQueue<byte[]> Sent { get; } = new();

        public List<int> SentNumbers() => [.. Sent.Select(b => int.Parse(Encoding.UTF8.GetString(b)))];

        public async Task PublishAsync(string queue, byte[] body, CancellationToken cancellationToken)
        {
            if (Hang)
                await Task.Delay(Timeout.Infinite, cancellationToken);

            if (Fail)
                throw new InvalidOperationException("broker down");

            Sent.Enqueue(body);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
