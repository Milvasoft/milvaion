using System.Net;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Stops reading answers once they are larger than a limit, while they are received. A server that streams without end, or
/// one large answer after the other, cannot fill the memory.
/// </summary>
/// <remarks>
/// The limit counts every answer that goes through one instance: give each use its own instance when it should count all
/// answers of that use, or put it into an HTTP client's pipeline to count each answer on its own.
/// </remarks>
public sealed class ResponseLimitHandler(long maxBytes, bool total = false) : DelegatingHandler
{
    private long _read;

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);

        if (response.Content.Headers.ContentLength > maxBytes)
        {
            response.Dispose();
            throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded, $"The answer is larger than {maxBytes} bytes.", statusCode: HttpStatusCode.InsufficientStorage);
        }

        response.Content = new LimitedContent(response.Content, this);

        return response;
    }

    /// <summary>
    /// Counts what was read of one answer, which has read <paramref name="answer"/> bytes so far.
    /// </summary>
    private void Count(int bytes, long answer)
    {
        if ((total ? Interlocked.Add(ref _read, bytes) : answer) > maxBytes)
            throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded, $"The answer is larger than {maxBytes} bytes.");
    }

    private sealed class LimitedContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly ResponseLimitHandler _handler;
        private long _read;

        public LimitedContent(HttpContent inner, ResponseLimitHandler handler)
        {
            (_inner, _handler) = (inner, handler);

            foreach (var header in inner.Headers)
                Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context, CancellationToken cancellationToken)
        {
            await using var source = await CreateContentReadStreamAsync(cancellationToken);

            await source.CopyToAsync(stream, cancellationToken);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => new LimitedStream(await _inner.ReadAsStreamAsync(cancellationToken), this);

        protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();

            base.Dispose(disposing);
        }

        private void Count(int bytes) => _handler.Count(bytes, _read += bytes);

        private sealed class LimitedStream(Stream inner, LimitedContent owner) : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Counted(await inner.ReadAsync(buffer, cancellationToken));

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    inner.Dispose();

                base.Dispose(disposing);
            }

            private int Counted(int read)
            {
                if (read > 0)
                    owner.Count(read);

                return read;
            }
        }
    }
}
