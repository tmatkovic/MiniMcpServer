using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

sealed class SalesTools(SalesData sales)
{
    [McpServerTool(Name = "get_customer_total_spending", ReadOnly = true)]
    [Description("Get a customer's total spending in EUR across all purchases.")]
    public CallToolResult GetCustomerTotalSpending([Range(1, int.MaxValue)] int customerId) =>
        ToToolResult(sales.GetCustomerTotalSpending(customerId));

    [McpServerTool(Name = "get_product_sales_quantity", ReadOnly = true)]
    [Description("Get the units sold for a product across all customers within an inclusive date range.")]
    public CallToolResult GetProductSalesQuantity(
        [MinLength(1)] string product,
        [Description("First date, in YYYY-MM-DD format.")] string startDate,
        [Description("Last date, in YYYY-MM-DD format.")] string endDate) =>
        ToToolResult(sales.GetProductSalesQuantity(product, startDate, endDate));

    [McpServerTool(Name = "get_products", ReadOnly = true)]
    [Description("List the distinct products in the sales dataset.")]
    public CallToolResult GetProducts() => ToToolResult(sales.GetProducts());

    [McpServerTool(Name = "get_customer_purchased_products", ReadOnly = true)]
    [Description("List the distinct products purchased by a specific customer.")]
    public CallToolResult GetCustomerPurchasedProducts([Range(1, int.MaxValue)] int customerId) =>
        ToToolResult(sales.GetCustomerPurchasedProducts(customerId));

    private static CallToolResult ToToolResult(object result)
    {
        // Isti JSON vraćamo kao objekt i kao tekst za klijente koji čitaju samo content.
        var json = JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);
        return new CallToolResult
        {
            IsError = result is SalesError,
            StructuredContent = json,
            Content = [new TextContentBlock { Text = json.GetRawText() }]
        };
    }
}
