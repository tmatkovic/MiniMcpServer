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
