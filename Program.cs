using System.Text.Json;
using System.Text.Json.Serialization;
using DocumentFormat.OpenXml.Packaging;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();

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
    // Radnu knjigu učitavamo jednom; svi alati čitaju iste podatke iz memorije.
    sales = SalesData.Load(salesPath);
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
    or OpenXmlPackageException or ArgumentException or FormatException or System.Xml.XmlException)
{
    Console.Error.WriteLine($"Could not load sales workbook '{salesPath}': {error.Message}");
    return 1;
}

var toolJson = new JsonSerializerOptions(JsonSerializerOptions.Web) { NumberHandling = JsonNumberHandling.Strict };
builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithTools(new SalesTools(sales), toolJson);

var app = builder.Build();
app.MapMcp("/mcp");
app.Run();
return 0;
