using System.Net;
using System.Text;

namespace ScreenTrail.Api.Tests.Providers;

/// <summary>
/// A model's answer of any size, made as it is read, that counts how much of it was taken. It is the start
/// of a JSON object whose first text never ends, so a reader that stops at the first thing it cannot parse
/// has no reason to stop. With <c>stallsAt</c> it says nothing more from there until the reader gives up.
/// </summary>
internal sealed class LongAnswer(long length, long? stallsAt = null) : Stream
{
    /// <summary>What the answer says over and over, to look for where none of it belongs.</summary>
    public const string Text = "SPOOLER-ANSWER ";

    private static readonly byte[] Start = "{ \"id\": \""u8.ToArray();

    private static readonly byte[] Repeated = Encoding.ASCII.GetBytes(Text);

    /// <summary>How many bytes have been read out of it.</summary>
    public long Given { get; private set; }

    public bool Closed { get; private set; }

    public HttpResponseMessage Reply(HttpStatusCode status, bool saysItsLength)
    {
        var content = new StreamContent(this);
        content.Headers.ContentType = new("application/json");
        if (saysItsLength)
        {
            content.Headers.ContentLength = length;
        }

        return new HttpResponseMessage(status) { Content = content };
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Given >= stallsAt)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return Fill(buffer.Span);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => Fill(buffer.AsSpan(offset, count));

    private int Fill(Span<byte> buffer)
    {
        var count = (int)Math.Min(buffer.Length, (stallsAt ?? length) - Given);
        for (var i = 0; i < count; i++)
        {
            var at = Given + i;
            buffer[i] = at < Start.Length ? Start[at] : Repeated[at % Repeated.Length];
        }

        Given += count;
        return count;
    }

    protected override void Dispose(bool disposing)
    {
        Closed = true;
        base.Dispose(disposing);
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
