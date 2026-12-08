# Goal: Mini MCP Sales Server

## 1. Purpose

Build a small educational MCP (Model Context Protocol) server in C# on .NET 10. The primary goal is to understand the communication between an MCP client and an MCP server, including initialization, tool discovery, tool invocation, results, errors and HTTP transport behavior. This is a learning project, not a production system.

The previous project demonstrated LLM function/tool calling through an OpenAI-compatible Chat Completions API. The new project should expose the same sales dataset and the same four business operations through MCP. I want to ask natural-language sales questions in OpenCode and observe the resulting MCP exchanges in a readable log.

Keep the implementation small, explicit and easy to study. Prefer understanding the protocol over introducing architectural abstractions.

## 2. Existing environment and reference files

- Ubuntu 24.04 mini PC, accessed via SSH and Tailscale from an Android tablet.
- .NET SDK 10.0.115; target framework `net10.0`.
- Existing project: `MiniMcpServer`, created with `dotnet new web -n MiniMcpServer -f net10.0`.
- Already installed: `ModelContextProtocol.AspNetCore` version 2.4.1 (official C# MCP SDK).
- OpenCode runs on the same mini PC and will eventually act as the MCP host/client.
- `Program.cs.old`: reference implementation of the previous console-based LLM tool-calling application. Read its tool definitions, argument validation, dispatch logic and communication logging.
- `SalesData.cs.old`: reference implementation of the sales model, XLSX loading, validation, fixture creation and business operations.
- `sales.xlsx`: original dataset, to be copied into this repository from the previous project. Use that workbook rather than inventing new data.

Inspect the actual repository and installed package APIs before implementation. The two `*.cs.old` files are reference material only: exclude them from compilation (for example via explicit `Compile Remove` entries in the project file), or move them to an explicitly excluded reference directory while keeping their names. SDK-style projects compile C# files recursively by default; the old top-level program and duplicate types must not be compiled. Do not delete the reference files without my approval.

## 3. Architecture and scope

Use ASP.NET Core minimal hosting and the official MCP SDK. Use Streamable HTTP, with an endpoint such as `http://127.0.0.1:5000/mcp`. Initially bind to loopback because OpenCode runs on the same machine. Allow the listen address/port to be configured; if remote tablet testing is needed, explicitly bind to the Tailscale address rather than exposing the unauthenticated service on all interfaces.

Conceptually:

```text
User <-> OpenCode <-> LLM provider
           |
           | MCP / JSON-RPC 2.0 over Streamable HTTP
           v
       MiniMcpServer
           |
       Sales tools -> SalesData -> sales.xlsx (loaded at startup)
           |
       MCP protocol log
```

OpenCode handles model interaction, model-facing tool definitions, conversation history and orchestration. The MCP server does not call an LLM, need an LLM API key, implement Chat Completions, or decide which tool to invoke. The MCP client discovers tools and invokes them; the host/model determines which are useful for a question.

Do not port the old chat loop, system prompt, HTTP client, Chat Completions DTOs, model configuration or model-specific `tool_calls` processing into the server. Do not reimplement JSON-RPC or MCP transport manually. Use the SDK for registration, discovery, dispatch, serialization and protocol lifecycle. Explain relevant SDK defaults, particularly session handling and JSON versus SSE responses; avoid changing defaults solely to make logging easier.

No database, Docker, authentication system, custom LLM client, UI, MCP resources or prompts are required initially. Do not add unrelated tools.

## 4. Dataset and business logic

Reuse `Sale` and `SalesData` from `SalesData.cs.old` as directly as practical. Install the necessary `ClosedXML` dependency and retain the existing workbook validation and calculation semantics. Keep the existing six columns in the `Sales` worksheet: `SaleId`, `CustomerId`, `Product`, `Quantity`, `UnitPrice`, `PurchaseDate`.

Load the workbook once at startup and use the read-only in-memory data for tool calls. Resolve the file path predictably, retaining the `SALES_FILE` override if practical; document the default and how it behaves when running from a different working directory. Report missing/invalid files clearly and fail startup instead of silently substituting data. Preserve decimal arithmetic for spending and the original date and product matching rules.

The original workbook is authoritative. If it is unavailable, the existing `CreateWorkbook` method may be retained as an explicit optional initialization command to reproduce the original ten-row fixture; never overwrite an existing workbook or silently regenerate it. Fixture creation is not an MCP tool.

## 5. MCP tools

Expose exactly these four tools, preserving the original external names and parameter names. Use SDK attributes or registration APIs as appropriate. Reuse the descriptions and constraints in `Program.cs.old`; ensure that `tools/list` exposes meaningful descriptions and input schemas, rather than relying solely on C# method names or SDK naming conventions.

| MCP tool | Parameters | Business method | Successful result fields |
|---|---|---|---|
| `get_customer_total_spending` | `customerId` (positive 32-bit integer) | `GetCustomerTotalSpending` | `customerId`, `totalSpending`, `currency` (`EUR`) |
| `get_product_sales_quantity` | `product` (non-empty string), `startDate`, `endDate` (YYYY-MM-DD) | `GetProductSalesQuantity` | `product`, `startDate`, `endDate`, `quantity` |
| `get_products` | No arguments | `GetProducts` | `products` |
| `get_customer_purchased_products` | `customerId` (positive 32-bit integer) | `GetCustomerPurchasedProducts` | `customerId`, `products` |

Preserve inclusive date ranges, case-insensitive product matching, trimming where originally performed, distinct sorted product lists and original error semantics. A known product with no sales in a valid date range returns zero; an unknown product or customer returns an error, not zero. Invalid dates, reversed ranges, non-positive IDs, missing/wrongly typed arguments and unexpected properties must be handled deliberately. Preserve the original strict argument contract where supported; if the SDK handles validation differently, explain and document the difference rather than silently relaxing it. Advertise the relevant constraints in the schema where supported and enforce them at runtime.

Keep business errors distinguishable from successful results. Preserve useful original error codes/messages (`invalid_argument`, `unknown_customer`, `unknown_product`, `total_out_of_range`, etc.). Adapt business failures to MCP tool errors (`isError: true` where appropriate), and leave protocol-level errors (e.g. invalid JSON-RPC messages) to the SDK. Explain any differences from the old `ExecuteTool` validation/error behavior.

Return results in a form the client/model can consume reliably, preferably structured JSON where supported, with compatible text content if needed. Avoid accidental double JSON encoding; inspect the actual `tools/call` response. Keep business logic separate from MCP adaptation.

## 6. Protocol logging — a core requirement

Logging is as important as the tools themselves. Capture the actual application-layer communication entering and leaving the MCP HTTP endpoint, not merely method names, deserialized arguments or reconstructed representations of what the SDK might have sent.

Record all MCP exchanges, including:

- HTTP requests and responses, including method, path, status, relevant headers and bodies.
- JSON-RPC initialization (`initialize`), negotiated version/capabilities, initialized notification (`notifications/initialized`), `tools/list`, `tools/call`, and any other messages actually observed.
- JSON-RPC IDs, methods, params, results, errors and notifications, including messages without IDs.
- Streamable HTTP responses using `application/json` or `text/event-stream` (SSE), including actual SSE framing/events and their JSON-RPC payloads when present. Include GET/DELETE requests and empty responses if used by the client/SDK.
- Malformed/non-JSON bodies, failed requests, exceptions, cancellations and disconnected streams as applicable; distinguish complete captures from partial ones.

### Log format

Use a dedicated local log such as `logs/mcp-communication.jsonl` (JSON Lines, append-only). Each entry should be independently readable/parseable. JSONL is a proposed design choice to support incremental writes, concurrent sessions and long-lived streams without rewriting the entire file. A simple optional pretty-print/viewing command is welcome. Keep normal ASP.NET diagnostic logs separate from the protocol trace.

Include where applicable:

- Sequence number or another stable ordering mechanism, UTC timestamp, server-run identifier.
- Direction (`client -> server` / `server -> client`) and event type (request, response start/body/end, SSE event, error, etc.).
- HTTP exchange correlation ID, MCP session ID (if present; protect it as sensitive, using a consistent pseudonym if necessary), JSON-RPC request ID and method when available.
- HTTP method/path, response status, content type, relevant protocol headers and elapsed time where meaningful.
- Actual captured body text and optionally a parsed JSON representation for readability; for SSE retain the actual event framing as well as parsed payload where feasible. Make partial captures and redactions explicit.

Do not invent conversation turn numbers: unlike the old console app, the server does not necessarily know which user question caused an MCP request. Correlate at HTTP/session/JSON-RPC level instead. Concurrent streams may interleave; preserve ordering within each stream.

### Implementation requirements

Implement logging at the ASP.NET Core HTTP boundary, using middleware or another suitable mechanism verified against the installed SDK. Request capture must leave the body available for the SDK. Response capture must forward writes and flushes promptly to the actual response stream; do not buffer an entire SSE response until completion or replace streaming with non-streaming behavior. Account for the response APIs used by the SDK (including body writer/stream behavior where relevant). Log incrementally so a long-lived stream can be inspected before it closes. Avoid assuming that individual write chunks correspond to complete JSON messages or SSE events; handle split UTF-8 characters and event boundaries correctly. Verify this with real client traffic.

Use concurrency-safe log writes. Preserve logs across server restarts unless an explicit cleanup action is requested. Make logging failures visible and avoid silently presenting incomplete traces as complete; do not corrupt or interrupt protocol traffic unnecessarily. Keep the implementation proportionate to a small local learning project, but document limitations if any transport paths cannot be captured.

Do not log authorization headers, cookies, API keys or other credentials; redact sensitive values consistently, including session identifiers where appropriate. Keep logs local, exclude them from Git, and avoid logging arbitrary unrelated endpoints. The goal is complete MCP application payloads for this synthetic dataset, subject to explicit secret redaction, not raw TCP/TLS packet capture.

Important: the server cannot see the full OpenCode conversation, system prompts, provider API requests/responses, model reasoning or tool-selection process unless the client explicitly sends such information. Server logs must not claim to contain those exchanges. OpenCode-side logging, if desired later, is a separate task.

## 7. Testing and learning workflow

Implement and verify in small stages:

1. Review the existing files, SDK package APIs and project configuration; identify necessary changes before coding.
2. Start a minimal MCP endpoint and verify initialization and tool discovery with a real MCP client or reproducible HTTP requests.
3. Load the original workbook and expose the four tools; verify their schemas and results.
4. Implement and verify the protocol trace, including streaming behavior, errors and request/response correlation.
5. Document manual terminal testing using `curl` (or an appropriate MCP client). Include correct Accept/Content-Type headers, initialization, negotiated protocol version, session header when applicable, initialized notification, listing and invocation. Use the actual SDK behavior; do not hardcode an assumed protocol version or session ID. Provide commands suitable for copying into an SSH terminal.
6. Configure OpenCode as a remote/HTTP MCP client pointing at the local endpoint. Verify the configuration syntax against the installed OpenCode version or its official documentation. Explain that remote here refers to HTTP transport, even on the same machine. Do not modify global OpenCode configuration without approval. Prefer a project-local example if supported.
7. Ask natural-language questions in OpenCode and compare the answers with the protocol log. If OpenCode/provider access is unavailable, provide the steps for manual verification and distinguish these from tests actually executed.

Suggested questions and expected results, assuming the original ten-row fixture has not been modified:

| Question / test | Expected result |
|---|---|
| How much did customer 1001 spend? | 568.30 EUR |
| How many keyboards were sold from 2026-10-01 through 2026-11-30? | 7 |
| What products are available in the dataset? | Headphones, Keyboard, Monitor, Mouse |
| What products did customer 1002 purchase? | Monitor, Mouse |
| How much did customer 9999 spend? | Unknown customer error, not zero |
| How many keyboards sold in January 2026? | 0 |
| Query an unknown product or supply a reversed date range | Meaningful error |
| Ask for total profit | Not available from these tools/data; no invented profit |

Also test missing/extra arguments, invalid types, malformed protocol requests, and two concurrent requests or sessions where practical. Verify that errors and notifications appear in the trace and that the logged payload matches what the test client received. Include a streaming test if SSE is used/supported; a completed JSON response alone does not demonstrate correct SSE capture.

The model may make multiple tool calls for a question or answer without invoking a tool. Do not force a particular model behavior in the server or claim that a successful direct tool test proves OpenCode selected the right tool.

## 8. Deliverables and acceptance criteria

- A small, buildable .NET 10 MCP server using the installed official SDK and ClosedXML.
- The original workbook and reused business logic with the four exact tool names and documented input/output/error contracts.
- Readable, persistent protocol logs capturing actual incoming and outgoing MCP HTTP communication, including SSE when used, without breaking the transport.
- A `.gitignore` that excludes generated logs, build outputs and secrets, but retains the synthetic dataset and intended source/reference files.
- A concise README with dependencies, build/run commands, dataset path configuration, manual protocol tests, OpenCode setup, log inspection commands and an explanation of the observed communication sequence.
- Actual build/test results and a clear statement of anything not verified. Do not claim successful integration without running it.

Keep code straightforward: minimal `Program.cs` for hosting and registration, a sales data file, a small MCP tool adapter, and a dedicated logging component as needed. Avoid unnecessary interfaces, layers and frameworks. Use English identifiers/comments and keep C# statements on a single line when they fit within 120 characters.

Work incrementally and explain important decisions so I can follow the implementation. Preserve existing unrelated files and changes. Do not commit, push, install unrelated software or change machine-wide configuration unless requested. The objective is a transparent educational server and observable MCP protocol, not a production-ready solution.
