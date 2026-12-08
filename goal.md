# Cilj: Mini MCP Sales Server

Mali edukativni server u C#-u na .NET-u 10. Projekt pokazuje kako MCP klijent otkriva i poziva obične C# metode označene atributom `[McpServerTool]` te kako prima rezultate i greške.

- `Program.cs` pokreće Streamable HTTP endpoint `/mcp`, zadano na `127.0.0.1:5000`. Službeni MCP SDK vodi protokol, generira ulazne sheme i poziva metode.
- `SalesTools.cs` izlaže točno šest alata: `get_customer_total_spending`, `get_product_sales_quantity`, `get_products`, `get_customer_purchased_products`, `get_customers` i `get_customer_purchase_dates`.
- `SalesData.cs` učitava i provjerava originalni `sales.xlsx` jednom pri pokretanju. Alati samo čitaju podatke iz memorije. Ako radna knjiga nedostaje ili je neispravna, server ne počinje slušati.

Server ne piše logove i ne snima MCP promet. Nema vlastiti middleware. Za učenje pregledaj odgovor izravno u HTTP klijentu ili pozovi alate kroz OpenCode.

Projekt je gotov kad se može izgraditi i pokrenuti, MCP klijent otkrije točno šest alata, a rezultati i poslovne greške odgovaraju izvornim podacima. Naredbe i ugovor alata su u [README-u](README.md).
