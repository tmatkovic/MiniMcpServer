using DocumentFormat.OpenXml.Packaging;

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
{
    builder.WebHost.UseUrls("http://127.0.0.1:5000");
}

var configuredPath = Environment.GetEnvironmentVariable("SALES_FILE");
var salesPath = string.IsNullOrWhiteSpace(configuredPath) ? "sales.xlsx" : configuredPath;
SalesData sales;
try
{
    salesPath = Path.GetFullPath(salesPath, builder.Environment.ContentRootPath);
    sales = SalesData.Load(salesPath);
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
    or OpenXmlPackageException or ArgumentException or FormatException or System.Xml.XmlException)
{
    Console.Error.WriteLine($"Could not load sales workbook '{salesPath}': {error.Message}");
    return 1;
}

builder.Services.AddSingleton(sales);
builder.Services.AddMcpServer().WithHttpTransport().WithTools(SalesTools.Create());
builder.Services.AddSingleton<McpTraceLog>();
builder.Services.AddHostedService(services => services.GetRequiredService<McpTraceLog>());

var app = builder.Build();
app.UseMiddleware<McpTraceMiddleware>();
app.MapMcp("/mcp");
app.Logger.LogInformation("Loaded {SalesCount} sales rows from {SalesPath}.", sales.Count, salesPath);
app.Run();
return 0;
