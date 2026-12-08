using System.Buffers;
using System.IO.Pipelines;
using Microsoft.AspNetCore.Http.Features;

sealed class McpTraceResponseBody(IHttpResponseBodyFeature original, McpTraceExchange exchange)
    : IHttpResponseBodyFeature
{
    private PipeWriter? writer;

    public Stream Stream { get; } = new CapturingStream(original.Stream, exchange);

    public PipeWriter Writer => writer ??= new FlushingPipeWriter(
        PipeWriter.Create(Stream, new StreamPipeWriterOptions(leaveOpen: true)), original.Writer);

    public Task StartAsync(CancellationToken cancellationToken = default) => original.StartAsync(cancellationToken);

    public void DisableBuffering() => original.DisableBuffering();

    public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default)
    {
        exchange.OmitResponseBody("send_file_not_captured");
        return original.SendFileAsync(path, offset, count, cancellationToken);
    }

    public async Task CompleteAsync()
    {
        await FinishWriterAsync();
        await original.CompleteAsync();
    }

    public ValueTask FinishWriterAsync(Exception? error = null) =>
        writer?.CompleteAsync(error) ?? ValueTask.CompletedTask;

    private sealed class FlushingPipeWriter(PipeWriter capture, PipeWriter original) : PipeWriter
    {
        public override bool CanGetUnflushedBytes => true;
        public override long UnflushedBytes => capture.UnflushedBytes;
        public override void Advance(int bytes) => capture.Advance(bytes);
        public override Memory<byte> GetMemory(int sizeHint = 0) => capture.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => capture.GetSpan(sizeHint);
        public override void Complete(Exception? exception = null) => capture.Complete(exception);
        public override ValueTask CompleteAsync(Exception? exception = null) => capture.CompleteAsync(exception);

        // StreamPipeWriter does not flush its underlying stream when it has no buffered bytes.
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) =>
            UnflushedBytes == 0 ? original.FlushAsync(cancellationToken) : capture.FlushAsync(cancellationToken);

        public override ValueTask<FlushResult> WriteAsync(ReadOnlyMemory<byte> source,
            CancellationToken cancellationToken = default) =>
            source.IsEmpty ? FlushAsync(cancellationToken) : capture.WriteAsync(source, cancellationToken);

        public override void CancelPendingFlush()
        {
            if (UnflushedBytes == 0)
            {
                original.CancelPendingFlush();
            }
            else
            {
                capture.CancelPendingFlush();
            }
        }
    }

    private sealed class CapturingStream(Stream target, McpTraceExchange exchange) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => target.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => target.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => target.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            target.Write(buffer, offset, count);
            exchange.ObserveResponseBytes(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            target.Write(buffer);
            exchange.ObserveResponseBytes(buffer);
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await target.WriteAsync(buffer, offset, count, cancellationToken);
            exchange.ObserveResponseBytes(buffer.AsSpan(offset, count));
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            await target.WriteAsync(buffer, cancellationToken);
            exchange.ObserveResponseBytes(buffer.Span);
        }
    }
}

sealed class McpTraceBodyBuffer
{
    public const int Limit = 64 * 1024;
    private readonly ArrayBufferWriter<byte> bytes = new();

    public ReadOnlySpan<byte> Bytes => bytes.WrittenSpan;
    public long Count { get; private set; }
    public bool ExceedsLimit => Count > Limit;

    public void Append(ReadOnlySpan<byte> value)
    {
        var fitting = Math.Min(value.Length, Limit - bytes.WrittenCount);
        bytes.Write(value[..fitting]);
        Count += value.Length;
    }

    public void Append(byte value)
    {
        if (Count < Limit)
        {
            bytes.GetSpan(1)[0] = value;
            bytes.Advance(1);
        }

        Count++;
    }

    public void Clear()
    {
        bytes.ResetWrittenCount();
        Count = 0;
    }
}

sealed class McpTraceSseParser(McpTraceBodyBuffer frame, Action<McpTraceBodyBuffer> onFrame)
{
    private bool pendingCr;
    private bool lineHasContent;

    public void Append(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if (pendingCr)
            {
                pendingCr = false;
                if (value == '\n')
                {
                    frame.Append(value);
                    EndLine();
                    continue;
                }

                EndLine();
            }

            frame.Append(value);
            switch (value)
            {
                case (byte)'\r':
                    pendingCr = true;
                    break;
                case (byte)'\n':
                    EndLine();
                    break;
                default:
                    lineHasContent = true;
                    break;
            }
        }
    }

    public void Finish()
    {
        if (pendingCr)
        {
            pendingCr = false;
            EndLine();
        }
    }

    private void EndLine()
    {
        if (!lineHasContent)
        {
            onFrame(frame);
            frame.Clear();
        }

        lineHasContent = false;
    }
}
