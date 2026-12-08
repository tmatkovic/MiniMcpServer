# Mini MCP Sales Server

Mali .NET 10 server koji čita `sales.xlsx` i izlaže šest prodajnih alata preko MCP Streamable HTTP-a. Ulazne sheme i pozivanje metoda obavlja službeni MCP SDK. Server radi bez logiranja i snimanja prometa.

## Pokretanje

Iz korijena projekta, uz .NET 10 SDK:

```sh
dotnet run
```

Server sluša na `http://127.0.0.1:5000/mcp`. Za drugi port koristi `dotnet run -- --urls http://127.0.0.1:5050` ili postavi `ASPNETCORE_URLS`.

Excel se učitava jednom, prije nego što server počne slušati. Zadani `sales.xlsx` i relativni `SALES_FILE` traže se u korijenu sadržaja aplikacije. Kad pokrećeš izgrađeni DLL iz drugog direktorija, zadaj `--contentRoot /putanja/do/projekta` ili postavi `SALES_FILE` na apsolutnu putanju. Ako Excel nedostaje ili je neispravan, pokretanje završava greškom.

## Alati

| Alat | Argumenti | Polja rezultata |
|---|---|---|
| `get_customer_total_spending` | `customerId` | `customerId`, `totalSpending`, `currency` (`EUR`) |
| `get_product_sales_quantity` | `product`, `startDate`, `endDate` | `product`, `startDate`, `endDate`, `quantity` |
| `get_products` | Bez argumenata | `products` |
| `get_customer_purchased_products` | `customerId` | `customerId`, `products` |
| `get_customers` | Bez argumenata | `customerIds` (jedinstveni ID-jevi, uzlazno) |
| `get_customer_purchase_dates` | `customerId` | `customerId`, `purchaseDates` (jedinstveni datumi, od najstarijeg do najnovijeg) |

`customerId` mora biti pozitivan 32-bitni cijeli broj. Nepoznat kupac vraća `unknown_customer`. Datumi su u formatu `YYYY-MM-DD`. Raspon za `get_product_sales_quantity` uključuje oba granična datuma. Razmaci oko naziva proizvoda se uklanjaju, a veličina slova ne utječe na pretragu. Poznat proizvod bez prodaje u rasponu vraća `0`.

Rezultat je JSON objekt u `structuredContent`, dostupan i kao JSON tekst u `content`. Poslovne greške imaju `isError: true` i `structuredContent.error` s poljima `code` i `message`. SDK odbija nedostajuće obavezne ili pogrešno tipizirane argumente vlastitom greškom alata, a dodatne ključeve u `arguments` ignorira.

## Provjera preko HTTP-a

Dok server radi, u drugom terminalu pokreni smoke test (potrebni su Bash, `curl`, `jq` i `awk`):

```sh
bash scripts/mcp-smoke.sh
```

Skripta šalje `initialize` → `notifications/initialized` → `tools/list` → `tools/call` i provjerava popis od šest alata, listu kupaca, iznos `568,30 EUR` i datume kupnje za kupca `1001` te grešku `unknown_customer` za `9999`. Za drugi port proslijedi URL kao argument skripte.

Za pregled stvarnih zaglavlja i SSE odgovora na inicijalizaciju:

```sh
curl -iN --max-time 10 http://127.0.0.1:5000/mcp \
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

Za kasnije pozive smoke skripta iz odgovora preuzima dogovorenu verziju i šalje je kao `MCP-Protocol-Version`. Ako server izda `Mcp-Session-Id`, prosljeđuje i to zaglavlje.

## OpenCode V2

Ako projekt još nema `opencode.json(c)` ili `.opencode/opencode.json(c)`, kopiraj [primjer](opencode.sales.example.jsonc) u `opencode.jsonc`. Ako konfiguracija postoji, u nju dodaj MCP server `mini-sales`, pripadajuće pravilo i agenta `sales` iz primjera.

U `/mcps` provjeri vezu sa serverom `mini-sales`. `remote` označava HTTP transport i kad oba procesa rade na istom računalu. Za razgovor o prodaji u `/agents` odaberi `sales`; primjer dopušta svih šest alata tom agentu.

```sh
opencode run --agent sales 'Koliko je ukupno potrošio kupac 1001?'
opencode run --agent sales 'Izlistaj sve kupce i reci na koje je datume kupovao kupac 1001.'
```

Za originalni Excel očekuj `568,30 EUR`. Za tipkovnice od `2026-10-01` do `2026-11-30` očekuj `7`, a za kupljene proizvode kupca `1002` očekuj `Monitor` i `Mouse`.
