using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

sealed class McpTraceMiddleware(RequestDelegate next, McpTraceLog log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (!path.Equals("/mcp", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("/mcp/", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var exchange = new McpTraceExchange(context, log);
        var originalRequest = context.Request.Body;
        var originalResponse = context.Features.GetRequiredFeature<IHttpResponseBodyFeature>();
        var responseBody = new McpTraceResponseBody(originalResponse, exchange);
        context.Features.Set<IHttpResponseBodyFeature>(responseBody);
        context.Response.OnStarting(() =>
        {
            exchange.StartResponse();
            return Task.CompletedTask;
        });
        context.Response.OnCompleted(() =>
        {
            exchange.EndResponse();
            return Task.CompletedTask;
        });

        try
        {
            await CaptureRequestAsync(context, exchange, originalRequest);
            await next(context);
            await responseBody.FinishWriterAsync();
        }
        catch (Exception error)
        {
            exchange.Failed(error);
            await responseBody.FinishWriterAsync(error);
            throw;
        }
        finally
        {
            context.Request.Body = originalRequest;
            context.Features.Set(originalResponse);
        }
    }

    private static async Task CaptureRequestAsync(HttpContext context, McpTraceExchange exchange, Stream original)
    {
        var canHaveBody = context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody;
        if (canHaveBody == false || context.Request.ContentLength == 0)
        {
            exchange.RequestBody([]);
            return;
        }

        var contentLength = context.Request.ContentLength;
        if (contentLength > McpTraceBodyBuffer.Limit)
        {
            exchange.RequestBody([], "request_capture_limit");
            return;
        }

        // Replay the prefix without disk buffering when the incoming length is unknown.
        var limit = contentLength is long length ? (int)length : McpTraceBodyBuffer.Limit + 1;
        var buffer = new byte[limit];
        var count = 0;
        try
        {
            while (count < buffer.Length)
            {
                var read = await original.ReadAsync(buffer.AsMemory(count), context.RequestAborted);
                if (read == 0)
                {
                    break;
                }

                count += read;
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or BadHttpRequestException)
        {
            exchange.RequestBody(buffer.AsSpan(0, count), "request_read_interrupted");
            throw;
        }

        if (count != 0)
        {
            context.Request.Body = new ReplayRequestStream(buffer.AsMemory(0, count), original);
        }

        var reason = count > McpTraceBodyBuffer.Limit ? "request_capture_limit"
            : contentLength > count ? "request_read_interrupted" : null;
        exchange.RequestBody(buffer.AsSpan(0, count), reason);
    }

    private sealed class ReplayRequestStream(ReadOnlyMemory<byte> prefix, Stream original) : Stream
    {
        private ReadOnlyMemory<byte> remaining = prefix;

        public override bool CanRead => original.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) =>
            remaining.IsEmpty ? original.Read(buffer) : CopyPrefix(buffer);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return remaining.IsEmpty
                ? original.ReadAsync(buffer, cancellationToken)
                : ValueTask.FromResult(CopyPrefix(buffer.Span));
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int CopyPrefix(Span<byte> target)
        {
            var count = Math.Min(remaining.Length, target.Length);
            remaining.Span[..count].CopyTo(target);
            remaining = remaining[count..];
            return count;
        }
    }
}

sealed class McpTraceExchange
{
    private const string Incoming = "client -> server";
    private const string Outgoing = "server -> client";

    private readonly HttpContext context;
    private readonly McpTraceLog log;
    private readonly long startedAt = Stopwatch.GetTimestamp();
    private readonly McpTraceRedaction redaction = new();
    private readonly McpTraceBodyBuffer responseBody = new();
    private readonly string exchangeId;
    private readonly string httpMethod;
    private readonly string path;
    private string? session;
    private JsonElement? requestId;
    private string? requestMethod;
    private McpTraceSseParser? sse;
    private string? contentType;
    private string? responseOmission;
    private long responseBytes;
    private bool responseStarted;
    private bool failed;
    private bool captureIncomplete;

    public McpTraceExchange(HttpContext context, McpTraceLog log)
    {
        this.context = context;
        this.log = log;
        exchangeId = context.TraceIdentifier;
        httpMethod = context.Request.Method;
        path = context.Request.Path.Value!;
        redaction.ObserveSensitiveHeaders(context.Request.Headers);
        session = redaction.CaptureSession(context.Request.Headers);
    }

    public void RequestBody(ReadOnlySpan<byte> bytes, string? omission = null)
    {
        var body = omission is null ? redaction.Capture(bytes) : new McpTraceBody(null, null, OmittedReason: omission);
        requestId = RpcId(body.Json);
        requestMethod = RpcMethod(body.Json);
        log.Write(Record("request", Incoming) with
        {
            Headers = redaction.Headers(context.Request.Headers),
            ContentType = context.Request.ContentType is { } type ? redaction.SafeText(type) : null,
            BodyBytes = bytes.Length,
            Body = body.Text,
            Json = body.Json,
            RpcId = requestId,
            RpcMethod = requestMethod,
            Redacted = body.Redacted,
            CaptureComplete = IsComplete(body),
            Detail = body.OmittedReason
        });
    }

    public void StartResponse()
    {
        redaction.ObserveSensitiveHeaders(context.Response.Headers);
        session = redaction.CaptureSession(context.Response.Headers) ?? session;
        var actualContentType = context.Response.ContentType;
        contentType = actualContentType is null ? null : redaction.SafeText(actualContentType);
        responseStarted = true;
        if (string.Equals(actualContentType?.Split(';', 2)[0].Trim(), "text/event-stream",
            StringComparison.OrdinalIgnoreCase))
        {
            sse = new McpTraceSseParser(responseBody, frame => WriteResponseBody("sse_event", frame, isSse: true));
        }

        log.Write(Record("response_start", Outgoing) with
        {
            Status = context.Response.StatusCode,
            ContentType = contentType,
            Headers = redaction.Headers(context.Response.Headers),
            ElapsedMs = ElapsedMs()
        });
    }

    public void ObserveResponseBytes(ReadOnlySpan<byte> bytes)
    {
        responseBytes += bytes.Length;
        if (sse is not null)
        {
            sse.Append(bytes);
        }
        else
        {
            responseBody.Append(bytes);
        }
    }

    public void OmitResponseBody(string reason) => responseOmission = reason;

    public void Failed(Exception error)
    {
        failed = true;
        var canceled = error is OperationCanceledException || context.RequestAborted.IsCancellationRequested;
        log.Write(Record(canceled ? "canceled" : "exchange_error", Outgoing) with
        {
            Detail = error.GetType().Name,
            ElapsedMs = ElapsedMs(),
            CaptureComplete = false
        });
    }

    public void EndResponse()
    {
        var aborted = context.RequestAborted.IsCancellationRequested;
        if (aborted && !failed)
        {
            log.Write(Record("canceled", Outgoing) with { Detail = "request_aborted", CaptureComplete = false });
        }

        if (sse is null)
        {
            WriteResponseBody("response_body", responseBody,
                omission: responseOmission ?? (failed || aborted ? "response_interrupted" : null));
        }
        else
        {
            sse.Finish();
            if (responseBody.Count != 0 || responseOmission is not null)
            {
                WriteResponseBody("response_body", responseBody,
                    omission: responseOmission ?? "incomplete_sse_frame");
            }
        }

        log.Write(Record("response_end", Outgoing) with
        {
            Status = responseStarted ? context.Response.StatusCode : null,
            ContentType = contentType,
            BodyBytes = responseBytes,
            ResponseStarted = responseStarted,
            CaptureComplete = responseStarted && !failed && !aborted && !captureIncomplete,
            ElapsedMs = ElapsedMs()
        });
    }

    private void WriteResponseBody(string eventName, McpTraceBodyBuffer buffer,
        bool isSse = false, string? omission = null)
    {
        if (buffer.ExceedsLimit)
        {
            omission = "response_capture_limit";
        }

        var body = omission is null
            ? redaction.Capture(buffer.Bytes, isSse)
            : new McpTraceBody(null, null, OmittedReason: omission);
        var id = RpcId(body.Json);
        var method = RpcMethod(body.Json);
        if (method is null && id is { ValueKind: not JsonValueKind.Null } && requestId is not null
            && JsonElement.DeepEquals(id.Value, requestId.Value))
        {
            method = requestMethod;
        }

        captureIncomplete |= !IsComplete(body);
        log.Write(Record(eventName, Outgoing) with
        {
            ContentType = contentType,
            BodyBytes = buffer.Count,
            Body = body.Text,
            Json = body.Json,
            RpcId = id,
            RpcMethod = method,
            Redacted = body.Redacted,
            CaptureComplete = IsComplete(body),
            Detail = body.OmittedReason,
            ElapsedMs = ElapsedMs()
        });
    }

    private McpTraceRecord Record(string eventName, string direction) => new(eventName)
    {
        Direction = direction,
        ExchangeId = exchangeId,
        HttpMethod = httpMethod,
        Path = path,
        McpSession = session
    };

    private double ElapsedMs() => Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

    private static bool IsComplete(McpTraceBody body) => body.OmittedReason is null || body.Redacted;

    private static JsonElement? RpcId(JsonElement? json) =>
        json is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("id", out var id)
            && id.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Null
            && (id.ValueKind != JsonValueKind.String || id.GetString() != "[REDACTED]") ? id : null;

    private static string? RpcMethod(JsonElement? json) =>
        json is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("method", out var method)
            && method.ValueKind == JsonValueKind.String ? method.GetString() : null;
}
