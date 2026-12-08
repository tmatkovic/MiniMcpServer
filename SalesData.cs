using System.Globalization;
using ClosedXML.Excel;

sealed record Sale(int SaleId, int CustomerId, string Product, int Quantity, decimal UnitPrice, DateOnly PurchaseDate);

sealed record SalesErrorDetail(string Code, string Message);
sealed record SalesError(SalesErrorDetail Error);

sealed class SalesData
{
    private static readonly string[] Headers =
        ["SaleId", "CustomerId", "Product", "Quantity", "UnitPrice", "PurchaseDate"];

    private readonly Sale[] sales;

    private SalesData(Sale[] sales)
    {
        this.sales = sales;
    }

    public static SalesData Load(string path)
    {
        using var stream = File.OpenRead(path);
        using var workbook = new XLWorkbook(stream);
        if (!workbook.TryGetWorksheet("Sales", out var sheet))
        {
            throw new InvalidDataException("The workbook must contain a 'Sales' worksheet.");
        }

        for (var column = 0; column < Headers.Length; column++)
        {
            if (sheet.Cell(1, column + 1).GetString() != Headers[column])
            {
                throw new InvalidDataException($"Row 1, column {column + 1}: expected header '{Headers[column]}'.");
            }
        }

        var sales = new List<Sale>();
        var saleIds = new HashSet<int>();
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 1;
        if (sheet.LastColumnUsed()?.ColumnNumber() > Headers.Length)
        {
            throw new InvalidDataException("The Sales worksheet must contain only the six sales columns.");
        }

        for (var row = 2; row <= lastRow; row++)
        {
            var saleId = ReadPositiveInteger(sheet.Cell(row, 1), "SaleId");
            if (!saleIds.Add(saleId))
            {
                throw new InvalidDataException($"Row {row}: duplicate SaleId {saleId}.");
            }

            var customerId = ReadPositiveInteger(sheet.Cell(row, 2), "CustomerId");
            var productCell = sheet.Cell(row, 3);
            var product = productCell.GetString().Trim();
            if (productCell.DataType != XLDataType.Text || product.Length == 0)
            {
                throw new InvalidDataException($"Row {row}: Product must be non-empty text.");
            }

            var quantity = ReadPositiveInteger(sheet.Cell(row, 4), "Quantity");
            var priceCell = sheet.Cell(row, 5);
            if (priceCell.DataType != XLDataType.Number
                || !priceCell.TryGetValue<decimal>(out var unitPrice) || unitPrice < 0)
            {
                throw new InvalidDataException(
                    $"Row {row}: UnitPrice must be a non-negative number within the decimal range.");
            }

            var dateCell = sheet.Cell(row, 6);
            if (dateCell.DataType != XLDataType.DateTime || dateCell.GetDateTime().TimeOfDay != TimeSpan.Zero)
            {
                throw new InvalidDataException($"Row {row}: PurchaseDate must be an Excel date without a time.");
            }

            var purchaseDate = DateOnly.FromDateTime(dateCell.GetDateTime());
            sales.Add(new Sale(saleId, customerId, product, quantity, unitPrice, purchaseDate));
        }

        return new SalesData(sales.ToArray());
    }

    public object GetCustomerTotalSpending(int customerId)
    {
        if (customerId <= 0)
        {
            return Error("invalid_argument", "customerId must be a positive integer.");
        }

        var purchases = sales.Where(sale => sale.CustomerId == customerId).ToArray();
        if (purchases.Length == 0)
        {
            return Error("unknown_customer", $"Customer {customerId} was not found.");
        }

        try
        {
            var totalSpending = purchases.Sum(sale => sale.Quantity * sale.UnitPrice);
            return new { customerId, totalSpending, currency = "EUR" };
        }
        catch (OverflowException)
        {
            return Error("total_out_of_range", $"Total spending for customer {customerId} exceeds the decimal range.");
        }
    }

    public object GetProductSalesQuantity(string? product, string? startDate, string? endDate)
    {
        var validationError = ValidateProductSalesArguments(product, startDate, endDate, out var start, out var end);
        if (validationError is not null)
        {
            return Error("invalid_argument", validationError);
        }

        var productName = product!.Trim();
        var productSales = sales
            .Where(sale => string.Equals(sale.Product, productName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (productSales.Length == 0)
        {
            return Error("unknown_product", $"Product '{productName}' was not found.");
        }

        var quantity = productSales.Where(sale => sale.PurchaseDate >= start && sale.PurchaseDate <= end)
            .Sum(sale => (long)sale.Quantity);
        return new { product = productSales[0].Product, startDate, endDate, quantity };
    }

    private static string? ValidateProductSalesArguments(string? product, string? startDate, string? endDate,
        out DateOnly start, out DateOnly end)
    {
        start = end = default;
        if (string.IsNullOrWhiteSpace(product))
        {
            return "product must be non-empty text.";
        }

        const string dateFormat = "yyyy-MM-dd";
        if (!DateOnly.TryParseExact(startDate, dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out start)
            || !DateOnly.TryParseExact(endDate, dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out end))
        {
            return "startDate and endDate must be valid dates in YYYY-MM-DD format.";
        }

        return start > end ? "startDate must be on or before endDate." : null;
    }

    public object GetProducts()
    {
        return new { products = ListProducts(sales) };
    }

    public object GetCustomerPurchasedProducts(int customerId)
    {
        if (customerId <= 0)
        {
            return Error("invalid_argument", "customerId must be a positive integer.");
        }

        var products = ListProducts(sales.Where(sale => sale.CustomerId == customerId));
        if (products.Length == 0)
        {
            return Error("unknown_customer", $"Customer {customerId} was not found.");
        }

        return new { customerId, products };
    }

    public object GetCustomers()
    {
        var customerIds = sales.Select(sale => sale.CustomerId).Distinct().Order().ToArray();
        return new { customerIds };
    }

    public object GetCustomerPurchaseDates(int customerId)
    {
        if (customerId <= 0)
        {
            return Error("invalid_argument", "customerId must be a positive integer.");
        }

        var purchaseDates = sales.Where(sale => sale.CustomerId == customerId)
            .Select(sale => sale.PurchaseDate)
            .Distinct()
            .Order()
            .ToArray();
        if (purchaseDates.Length == 0)
        {
            return Error("unknown_customer", $"Customer {customerId} was not found.");
        }

        return new { customerId, purchaseDates };
    }

    private static string[] ListProducts(IEnumerable<Sale> purchases)
    {
        return purchases.Select(sale => sale.Product)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static int ReadPositiveInteger(IXLCell cell, string field)
    {
        if (cell.DataType == XLDataType.Number)
        {
            var number = cell.GetDouble();
            if (number >= 1 && number <= int.MaxValue && number == Math.Truncate(number))
            {
                return (int)number;
            }
        }

        throw new InvalidDataException($"Row {cell.Address.RowNumber}: {field} must be a positive integer.");
    }

    private static SalesError Error(string code, string message) => new(new SalesErrorDetail(code, message));
}
