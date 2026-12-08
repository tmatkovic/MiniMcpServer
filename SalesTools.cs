using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

static class SalesTools
{
    private const string CustomerSchema = """
        {
          "type": "object",
          "properties": {
            "customerId": { "type": "integer", "minimum": 1, "maximum": 2147483647, "description": "The customer ID." }
          },
          "required": ["customerId"],
          "additionalProperties": false
        }
        """;

    private const string ProductQuantitySchema = """
        {
          "type": "object",
          "properties": {
            "product": { "type": "string", "minLength": 1, "description": "The product name." },
            "startDate": { "type": "string", "format": "date", "description": "The first date, in YYYY-MM-DD format." },
            "endDate": { "type": "string", "format": "date", "description": "The last date, in YYYY-MM-DD format." }
          },
          "required": ["product", "startDate", "endDate"],
          "additionalProperties": false
        }
        """;

    private const string EmptySchema = """{"type":"object","properties":{},"additionalProperties":false}""";

    public static IEnumerable<McpServerTool> Create() =>
    [
        new SalesTool("get_customer_total_spending",
            "Get a customer's total spending in EUR across all purchases in the sales dataset.",
            CustomerSchema, (sales, arguments) => ForCustomer(arguments, sales.GetCustomerTotalSpending)),
        new SalesTool("get_product_sales_quantity",
            "Get the total units of a product sold across all customers within an inclusive date range.",
            ProductQuantitySchema, GetProductSalesQuantity),
        new SalesTool("get_products", "List the distinct products in the sales dataset.",
            EmptySchema, (sales, arguments) => arguments is null or { Count: 0 }
                ? sales.GetProducts()
                : InvalidArguments("Expected an empty arguments object.")),
        new SalesTool("get_customer_purchased_products", "List the distinct products purchased by a specific customer.",
            CustomerSchema, (sales, arguments) => ForCustomer(arguments, sales.GetCustomerPurchasedProducts))
    ];

    private static object ForCustomer(IDictionary<string, JsonElement>? arguments, Func<int, object> getResult)
    {
        if (!HasExactProperties(arguments, "customerId")
            || arguments["customerId"] is not { ValueKind: JsonValueKind.Number } customer
            || !customer.TryGetInt32(out var customerId) || customerId <= 0)
        {
            return InvalidArguments("Expected only customerId, a positive 32-bit integer.");
        }

        return getResult(customerId);
    }

    private static object GetProductSalesQuantity(SalesData sales, IDictionary<string, JsonElement>? arguments)
    {
        if (!HasExactProperties(arguments, "product", "startDate", "endDate"))
        {
            return InvalidArguments("Expected only product, startDate and endDate.");
        }

        var result = sales.GetProductSalesQuantity(
            ReadString(arguments["product"]), ReadString(arguments["startDate"]), ReadString(arguments["endDate"]));
        return result is SalesError { Error.Code: "invalid_argument" } error
            ? InvalidArguments(error.Error.Message)
            : result;
    }

    private static bool HasExactProperties(
        [NotNullWhen(true)] IDictionary<string, JsonElement>? arguments,
        params string[] names) =>
        arguments?.Count == names.Length && names.All(name => arguments.Keys.Contains(name, StringComparer.Ordinal));

    private static string? ReadString(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static SalesError InvalidArguments(string message) =>
        new(new SalesErrorDetail("invalid_arguments", message));

    private sealed class SalesTool(string name, string description, string schema,
        Func<SalesData, IDictionary<string, JsonElement>?, object> invoke) : McpServerTool
    {
        public override Tool ProtocolTool { get; } = new()
        {
            Name = name,
            Description = description,
            InputSchema = JsonSerializer.Deserialize<JsonElement>(schema)
        };

        public override IReadOnlyList<object> Metadata => [];

        public override ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var services = request.Services
                ?? throw new InvalidOperationException("MCP request services are unavailable.");
            var sales = services.GetRequiredService<SalesData>();
            var result = invoke(sales, request.Params?.Arguments);
            var json = JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);

            return ValueTask.FromResult(new CallToolResult
            {
                IsError = result is SalesError,
                StructuredContent = json,
                Content = [new TextContentBlock { Text = json.GetRawText() }]
            });
        }
    }
}
