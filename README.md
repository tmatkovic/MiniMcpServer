# Mini MCP Sales Server

A .NET 10 MCP server that reads a local Excel workbook and exposes four read-only sales tools over Streamable HTTP.

## Run locally

From the project directory:

```sh
dotnet restore
dotnet build
dotnet run -- --urls http://127.0.0.1:5000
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

## Test MCP from a second terminal

With the server running, run from the project directory (requires Bash, `curl`, `jq` and `awk`):

```sh
bash scripts/mcp-smoke.sh
```

The script sends `initialize` → `notifications/initialized` → `tools/list` → `tools/call` over Streamable HTTP.
It offers a classic protocol revision, then reads the version from the response and sends it as `MCP-Protocol-Version`
on subsequent requests. It also forwards `Mcp-Session-Id` if the server issued one. The default SDK configuration is
stateless and did not issue one in the test. The notification was HTTP 202 with an empty body.

To see the raw initialization exchange yourself:

```sh
curl -iN http://127.0.0.1:5000/mcp \
  -H 'Content-Type: application/json' \
  -H 'Accept: application/json, text/event-stream' \
  --data-binary '{
    "jsonrpc": "2.0", "id": 1, "method": "initialize",
    "params": {
      "protocolVersion": "2025-11-25",
      "capabilities": {},
      "clientInfo": {"name": "manual-curl", "version": "1"}
    }
  }'
```

The smoke test checks the four tool names and compares one successful call with a tool error. A tool error can be
HTTP 200 with `result.isError: true`; an invalid JSON-RPC request may instead return an HTTP error and a top-level `error`.

## Use OpenCode V2

In another terminal on the same machine, activate [the example](opencode.sales.example.jsonc) from the project directory.
If you already have `opencode.json(c)` or `.opencode/opencode.json(c)` for the project, merge the example's MCP server,
permission rule and agent into that configuration instead of copying the file.

```sh
cp --update=none opencode.sales.example.jsonc opencode.jsonc
opencode
```

The MCP entry is `type: "remote"` because OpenCode uses HTTP at `http://127.0.0.1:5000/mcp`.
Both processes run on the same machine.

Open `/mcps` in OpenCode and connect `mini-sales` if needed. You can also check from a terminal in the project:

```sh
opencode mcp list
```

If OpenCode 2.4.3 reports `No MCP servers configured` before the first connection, connect the configured server explicitly
and check again. Run both commands against the same OpenCode service:

```sh
opencode api POST /api/experimental/mcp/mini-sales/connect --param "location[directory]=$PWD"
opencode mcp list
```

**Use it only in selected conversations:** start a session (`/new`), open `/agents`, and choose `sales`. The example grants
the four MCP tools to that agent and denies them by default to other agents. Use your regular agent (for example `build`)
in other conversations, or switch back using `/agents`. OpenCode manages the connection at the project location; it may
still send discovery traffic even when a session's agent cannot call the sales tools. Disconnect in `/mcps` to stop the
connection for that location.

You can also start a single sales conversation from the CLI:

```sh
opencode run --agent sales 'How much did customer 1001 spend?'
```

Try these questions against the original workbook:

| Question | Expected answer |
|---|---|
| How much did customer 1001 spend? | 568.30 EUR |
| How many keyboards were sold from 2026-10-01 through 2026-11-30? | 7 |
| Which products are available? | Headphones, Keyboard, Monitor, Mouse |
| Which products did customer 1002 purchase? | Monitor, Mouse |
| How much did customer 9999 spend? | Unknown customer |
| How many keyboards sold in January 2026? | 0 |
| What was the total profit? | The data does not provide profit |

With the default protocol setting (`auto`), OpenCode 2.4.3 connected using `server/discover` and `tools/list` with
revision `2026-07-28`, without the classic handshake. To observe that handshake from OpenCode as well as `curl`, set
`"protocol": "legacy"` in the `mini-sales` server entry and reconnect.

Verification covered the build, the classic `curl` smoke test and OpenCode HTTP discovery. The configured model provider
was unreachable during testing. With a temporary mock provider, OpenCode executed six scripted sales calls and returned
their results, including the zero quantity and unknown customer error. The `sales` agent received all four tools;
`build` received none. The natural-language answers and tool selection by a real model remain to be verified.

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
jq -c 'select(.rpcMethod == "tools/call") | {exchangeId, event, rpcId, json}' logs/mcp-communication.jsonl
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

Compare each OpenCode answer with its `tools/call` entries. The model may make more than one call or answer without one.
The MCP log records only what OpenCode sends to this server and what the server returns. It does not show the full
conversation, provider traffic, or how the model chose the tool.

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
