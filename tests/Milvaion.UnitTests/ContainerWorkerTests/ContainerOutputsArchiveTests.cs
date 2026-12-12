using ContainerWorker.Services;
using FluentAssertions;
using System.Formats.Tar;

namespace Milvaion.UnitTests.ContainerWorkerTests;

[Trait("Worker Unit Tests", "ContainerWorker reads the outputs file from the chunked archive Docker sends.")]
public class ContainerOutputsArchiveTests
{
    [Fact]
    public async Task ReadSingleFileAsync_ShouldReadANonSeekableChunkedStream()
    {
        var bytes = OutputsArchive("{\"total\":42,\"name\":\"" + new string('x', 3000) + "\"}");

        using var stream = new ChunkedStream(bytes, chunkSize: 7, throwAtEnd: false);

        var text = await ContainerRunPlanner.ReadSingleFileAsync(stream, 64 * 1024, CancellationToken.None);

        text.Should().StartWith("{\"total\":42,").And.EndWith("\"}");
    }

    [Fact]
    public async Task ReadSingleFileAsync_ShouldKeepTheData_WhenTheStreamEndsWithEndOfStream()
    {
        var bytes = OutputsArchive("{\"ok\":true}");

        using var stream = new ChunkedStream(bytes, chunkSize: 100, throwAtEnd: true);

        (await ContainerRunPlanner.ReadSingleFileAsync(stream, 1024, CancellationToken.None)).Should().Be("{\"ok\":true}");
    }

    [Fact]
    public async Task ReadSingleFileAsync_ShouldStopBuffering_PastTheLimitAndTheTarOverhead()
    {
        var bytes = OutputsArchive(new string('x', 200 * 1024));

        using var stream = new ChunkedStream(bytes, chunkSize: 4096, throwAtEnd: false);

        var act = () => ContainerRunPlanner.ReadSingleFileAsync(stream, 1024, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidDataException>();
        stream.Position.Should().BeLessThan(bytes.Length, "the copy stops once the limit is passed");
    }

    private static byte[] OutputsArchive(string content)
    {
        using var stream = new MemoryStream();

        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "outputs.json")
            {
                DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)),
            });
        }

        return stream.ToArray();
    }

    /// <summary>A forward-only stream handing out at most <c>chunkSize</c> bytes per read, like Docker's chunked HTTP stream.</summary>
    private sealed class ChunkedStream(byte[] data, int chunkSize, bool throwAtEnd) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= data.Length)
                return throwAtEnd ? throw new EndOfStreamException("Attempted to read past the end of the stream.") : 0;

            var n = Math.Min(Math.Min(count, chunkSize), data.Length - _position);

            Array.Copy(data, _position, buffer, offset, n);
            _position += n;

            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
