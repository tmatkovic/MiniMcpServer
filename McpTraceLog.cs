using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

sealed record McpTraceRecord(string Event)
{
    public long Sequence { get; set; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public string? RunId { get; set; }
    public string? Direction { get; init; }
    public string? ExchangeId { get; init; }
    public string? McpSession { get; init; }
    public string? HttpMethod { get; init; }
    public string? Path { get; init; }
    public int? Status { get; init; }
    public Dictionary<string, string>? Headers { get; init; }
    public string? ContentType { get; init; }
    public double? ElapsedMs { get; init; }
    public long? BodyBytes { get; init; }
    public string? Body { get; init; }
    public JsonElement? Json { get; init; }
    public JsonElement? RpcId { get; init; }
    public string? RpcMethod { get; init; }
    public bool? Redacted { get; init; }
    public bool? CaptureComplete { get; init; }
    public bool? ResponseStarted { get; init; }
    public string? Detail { get; init; }
    public long? DroppedRecords { get; init; }
}

sealed class McpTraceLog(IHostEnvironment environment, ILogger<McpTraceLog> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string path = Path.Combine(environment.ContentRootPath, "logs", "mcp-communication.jsonl");
    private readonly string runId = Guid.NewGuid().ToString("N");
    private readonly Channel<McpTraceRecord> records = Channel.CreateBounded<McpTraceRecord>(
        new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    private long sequence;
    private long droppedRecords;

    public void Write(McpTraceRecord record)
    {
        if (!records.Writer.TryWrite(record) && Interlocked.Increment(ref droppedRecords) == 1)
        {
            logger.LogWarning(
                "MCP trace queue is full or closed. Some records will be missing from {TracePath}.", path);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Write(new McpTraceRecord("run_start"));
        FileStream? output = null;
        FileStream? ownership = null;
        var retryAfter = DateTimeOffset.MinValue;
        try
        {
            // StopAsync closes the channel so the writer can drain the tail on a normal shutdown.
            await foreach (var record in records.Reader.ReadAllAsync())
            {
                if (DateTimeOffset.UtcNow < retryAfter)
                {
                    Interlocked.Increment(ref droppedRecords);
                    continue;
                }

                var lost = Interlocked.Exchange(ref droppedRecords, 0);
                try
                {
                    if (output is null)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        ownership = new FileStream(
                            path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                        output = await OpenAsync();
                    }
                    if (lost != 0)
                    {
                        await AppendAsync(output, LossRecord(lost));
                        lost = 0;
                    }

                    await AppendAsync(output, record);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Interlocked.Add(ref droppedRecords, lost + 1);
                    logger.LogError(error,
                        "Could not write MCP trace {TracePath}. Some records will be missing.", path);
                    output?.Dispose();
                    output = null;
                    ownership?.Dispose();
                    ownership = null;
                    retryAfter = DateTimeOffset.UtcNow.AddSeconds(1);
                }
            }

            var remainingLoss = Interlocked.Exchange(ref droppedRecords, 0);
            if (remainingLoss != 0 && output is not null)
            {
                await AppendAsync(output, LossRecord(remainingLoss));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogError(error, "Could not finish MCP trace {TracePath}.", path);
        }
        finally
        {
            output?.Dispose();
            ownership?.Dispose();
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        records.Writer.TryComplete();
        return base.StopAsync(cancellationToken);
    }

    private async Task<FileStream> OpenAsync()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous,
            BufferSize = 1
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        var output = new FileStream(path, options);
        try
        {
            // If a prior process died mid-line, keep its tail separate from new records.
            if (output.Length > 0)
            {
                output.Position = output.Length - 1;
                if (output.ReadByte() != '\n')
                {
                    await output.WriteAsync("\n"u8.ToArray());
                }
            }

            return output;
        }
        catch
        {
            await output.DisposeAsync();
            throw;
        }
    }

    private async Task AppendAsync(FileStream output, McpTraceRecord record)
    {
        record.Sequence = ++sequence;
        record.RunId = runId;
        var line = JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions);
        Array.Resize(ref line, line.Length + 1);
        line[^1] = (byte)'\n';
        await output.WriteAsync(line);
        await output.FlushAsync();
    }

    private static McpTraceRecord LossRecord(long lost) => new("trace_loss")
    {
        DroppedRecords = lost,
        CaptureComplete = false
    };
}
