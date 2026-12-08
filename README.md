# Mini MCP Sales Server

A .NET 10 MCP server that reads a local Excel workbook and exposes four read-only sales tools over Streamable HTTP.

## Run locally

From the project directory:

```sh
dotnet build
dotnet run
```

The endpoint is `http://127.0.0.1:5000/mcp`. To change the address, use `dotnet run -- --urls http://127.0.0.1:5050`
or set `ASPNETCORE_URLS`. The server loads `sales.xlsx` before it starts listening and exits with an error if the workbook
cannot be loaded or fails validation.

The default workbook path is relative to the ASP.NET Core content root, as is a relative `SALES_FILE` override. To run a
built server from another directory with the original workbook:

```sh
project=/absolute/path/to/MiniMcpServer
dotnet "$project/bin/Debug/net10.0/MiniMcpServer.dll" --contentRoot "$project"
```

Alternatively, set `SALES_FILE` to an absolute workbook path.

## Tools

| Tool | Arguments | Successful result fields |
|---|---|---|
| `get_customer_total_spending` | `customerId` | `customerId`, `totalSpending`, `currency` (`EUR`) |
| `get_product_sales_quantity` | `product`, `startDate`, `endDate` | `product`, `startDate`, `endDate`, `quantity` |
| `get_products` | None | `products` |
| `get_customer_purchased_products` | `customerId` | `customerId`, `products` |

Customer IDs must be positive 32-bit integers. Dates must use `YYYY-MM-DD`; the range includes both dates. Product names
are trimmed and matched case-insensitively. A known product with no sales in the range returns zero; an unknown customer
or product returns a tool error. The result is a JSON object in `structuredContent`, also available as JSON text in
`content`. Tool errors use `isError: true` and provide `error.code` and `error.message`.

MCP passes an optional `arguments` object instead of the old program's JSON-encoded string. In SDK 2.4.1 an omitted
argument object, an empty object, or `null` is accepted by `get_products`. The adapter rejects extra keys and invalid
values. The SDK deserializes argument objects into a dictionary before invoking the adapter: duplicate keys are collapsed
to the last value, and non-object values other than `null` produce a JSON-RPC error before the adapter runs. Unknown tool
names and malformed JSON-RPC requests are also handled by the SDK.

## MCP HTTP trace

The server appends to `<content-root>/logs/mcp-communication.jsonl`. The trace is separate from ASP.NET diagnostics
and only covers `/mcp`, including rejected HTTP methods there. From the content root:

```sh
tail -F logs/mcp-communication.jsonl | jq --unbuffered -c .
jq --arg id 'EXCHANGE_ID' 'select(.exchangeId == $id)' logs/mcp-communication.jsonl
```

Look for `request`, `response_start`, `sse_event` or `response_body`, and `response_end` with the same `exchangeId`.
`runId` and `sequence` give the file order within one server run. Concurrent exchanges can interleave. `body` contains
the captured text: for SSE this includes the original event framing. `json`, when present, is the parsed body or SSE
`data:` payload. `rpcId` retains its JSON type; notifications have no ID. `bodyBytes` counts observed bytes, including
bytes omitted for redaction or limits. `captureComplete` describes the application's capture. It does not confirm
delivery to the client or imply that redacted material is present.

The default SDK transport is stateless: successful RPC replies use SSE over the POST, and `GET` and `DELETE` are
rejected. Protocol failures can return JSON. A classic `notifications/initialized` produces an empty HTTP 202.
The middleware logs complete SSE events as they pass through; it does not wait for the stream to end.

The trace keeps only selected protocol headers. It uses a per-run pseudonym for MCP session headers and redacts
recognized credentials and OpenCode session metadata before writing. Redacted JSON may remain under `json`; `body` is
omitted if the original text would expose a secret. Unparseable text that looks sensitive, invalid UTF-8, and unfinished
SSE frames can be omitted with a `detail` reason. Keep the log local: arbitrary secrets placed in unlabelled free text
cannot be reliably detected.

Capture is limited to 64 KiB per request, non-SSE response, or individual SSE frame. Request capture reads and replays
small bodies locally; larger bodies still go to the SDK. Exceptions and disconnects can leave partial captures.
Responses generated outside the middleware (for example, requests rejected by Kestrel before routing) and file sends
are outside body capture. The app does not use file sends for MCP. One writer owns a trace file at a time; if disk
writes fail or the in-memory queue fills, diagnostics report the loss and a `trace_loss` record is written when possible.
