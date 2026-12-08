# Mini MCP Sales Server: pokretanje i testiranje

Server i OpenCode pokreću se na istom računalu. MCP endpoint je **`http://127.0.0.1:5000/mcp`** i koristi Streamable HTTP. Sve naredbe pokreni na računalu na kojem je projekt, iz njegova korijena.

## 1. Pokreni server

Otvori prvi SSH terminal:

```bash
cd ~/repos/MiniMcpServer
dotnet --version
dotnet restore
dotnet build
dotnet run -- --urls http://127.0.0.1:5000
```

Potreban je .NET 10 SDK. Za terminalske testove i pregled loga koristi Bash, `curl`, `jq` i `awk`; za razgovor koristi OpenCode V2 (`opencode --version`).

Na originalnom `sales.xlsx` server će ispisati da je učitao **10 redaka** i da sluša na `http://127.0.0.1:5000`. Ostavi ga pokrenutog u prvom terminalu. Zaustavljaš ga s **Ctrl+C**.

- Zadani `sales.xlsx` učitava se iz korijena aplikacije. Učitava se jednom pri pokretanju, pa nakon promjene radne knjige ponovno pokreni server.
- Za drugu radnu knjigu pokreni `SALES_FILE=/apsolutna/putanja/sales.xlsx dotnet run -- --urls http://127.0.0.1:5000`. Ako radna knjiga nedostaje ili nije valjana, server ispisuje razlog i ne počinje slušati.
- Ako je port `5000` zauzet, odaberi npr. `5050`. Promijeni ga u naredbi za pokretanje, u naredbama za testiranje i u OpenCodeovoj konfiguraciji. Adresa ostaje `127.0.0.1`.

## 2. Brza provjera bez OpenCodea

Otvori drugi SSH terminal:

```bash
cd ~/repos/MiniMcpServer
bash scripts/mcp-smoke.sh
```

Za drugi port proslijedi URL, npr. `bash scripts/mcp-smoke.sh http://127.0.0.1:5050/mcp`.

Skripta šalje `initialize`, `notifications/initialized`, `tools/list` i dva `tools/call` poziva. Očekuj SSE odgovor na inicijalizaciju, prazan **HTTP 202** na notifikaciju, popis četiri alata, **568,30 EUR** za kupca `1001` i `unknown_customer` za `9999`. Na kraju treba pisati `MCP smoke test passed.`.

## 3. Ručni HTTP test, korak po korak

Ako želiš vidjeti zaglavlja i SSE događaje kako ih klijent prima, pokreni u drugom terminalu:

```bash
mcp_url=http://127.0.0.1:5000/mcp
curl -siN --max-time 10 "$mcp_url" \
  -H 'Content-Type: application/json' \
  -H 'Accept: application/json, text/event-stream' \
  --data-binary '{
    "jsonrpc": "2.0",
    "id": 1,
    "method": "initialize",
    "params": {
      "protocolVersion": "2025-11-25",
      "capabilities": {},
      "clientInfo": {"name": "manual-curl", "version": "1"}
    }
  }'
```

Ovdje klijent **nudi** verziju `2025-11-25`. U odgovoru pronađi `result.protocolVersion` u SSE retku `data:`: to je **dogovorena** verzija koju šalješ u svakom sljedećem pozivu. Ako odgovor ima zaglavlje `Mcp-Session-Id`, prepiši ga; u zadanoj konfiguraciji server ga ne izdaje.

U istom Bash terminalu pokreni sljedeći blok. Na prvi upit upiši dogovorenu verziju, a na drugom samo pritisni Enter ako zaglavlja nema:

```bash
read -r -p 'Dogovorena MCP verzija: ' mcp_version
read -r -p 'Mcp-Session-Id (Enter ako ga nema): ' mcp_session
mcp_headers=(-H 'Content-Type: application/json'
             -H 'Accept: application/json, text/event-stream'
             -H "MCP-Protocol-Version: $mcp_version")
if [[ -n $mcp_session ]]; then
  mcp_headers+=(-H "Mcp-Session-Id: $mcp_session")
fi

mcp_post() {
  curl -siN --max-time 10 "$mcp_url" "${mcp_headers[@]}" --data-binary "$1"
}

mcp_post '{"jsonrpc":"2.0","method":"notifications/initialized"}'
mcp_post '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
mcp_post '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_customer_total_spending","arguments":{"customerId":1001}}}'
```

U `tools/list` provjeri nazive i `inputSchema`. U odgovoru na poziv s ID-em `3` provjeri `result.structuredContent`: `customerId` je `1001`, `totalSpending` je broj `568.3` ili `568.30`, a `currency` je `EUR`.

**Provjeri razliku između greške alata i greške protokola:**

```bash
# Greška alata: nepoznat kupac. HTTP 200, result.isError: true, unknown_customer.
mcp_post '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"get_customer_total_spending","arguments":{"customerId":9999}}}'

# Greška validacije: ID je string, a traži se cijeli broj. result.isError: true, invalid_arguments.
mcp_post '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get_customer_total_spending","arguments":{"customerId":"1001"}}}'

# Neispravna JSON-RPC poruka: HTTP 400 i error na vrhu JSON-RPC odgovora.
mcp_post '{"jsonrpc":'
```

## 4. Poveži OpenCode i uključi alate samo u odabranom razgovoru

U drugom terminalu, iz korijena projekta, provjeri imaš li već projektni `opencode.json(c)` ili `.opencode/opencode.json(c)`. Ako ga imaš, u njega spoji postavke `mcp.servers.mini-sales`, pravilo iz `permissions` i `agents.sales` iz primjera. Zadrži postojeće postavke. Ako još nemaš projektnu konfiguraciju:

```bash
cp --update=none opencode.sales.example.jsonc opencode.jsonc
opencode
```

Primjer koristi `type: "remote"` jer je transport HTTP, iako je server na istom računalu. Globalna konfiguracija OpenCodea nije potrebna za dodavanje ovog MCP servera.

1. U OpenCodeu upiši `/mcps`. Potraži `mini-sales` i poveži ga ako nije već spojen. Ako je konfiguracija upravo izmijenjena, možeš upotrijebiti `/reload`.
2. Za novi prodajni razgovor upiši `/new`, zatim `/agents` i odaberi `sales`. Za običan razgovor odaberi `build` ili svoj uobičajeni agent. Primjer dopušta prodajne alate agentu `sales`, a ostalima ih po zadanom uskraćuje.
3. Promjena agenta vrijedi za razgovor. OpenCode zasebno upravlja vezom na razini projekta pa se u logu mogu pojaviti `server/discover` i `tools/list` i kad taj razgovor nema pristup prodajnim alatima. Za odspajanje koristi `/mcps`.

Iz terminala također možeš provjeriti vezu i pokrenuti jedan razgovor:

```bash
opencode mcp list
opencode run --agent sales 'Koliko je ukupno potrošio kupac 1001?'
```

Ako OpenCode 2.4.3 prije prve veze kaže `No MCP servers configured`, provjeri jesi li u korijenu projekta i je li primjer aktiviran kao `opencode.jsonc`. Ako `/mcps` još ne nudi vezu, iz istog direktorija pokušaj eksplicitno povezivanje pa provjeri status:

```bash
opencode api POST /api/experimental/mcp/mini-sales/connect --param "location[directory]=$PWD"
opencode mcp list
```

S OpenCode 2.4.3 i zadanom postavkom `auto` u logu očekuj `server/discover` i `tools/list` za reviziju `2026-07-28`. Ako želiš vidjeti klasični `initialize` i iz OpenCodea, u stavku `mcp.servers.mini-sales` dodaj `"protocol": "legacy"`, učitaj konfiguraciju i ponovno poveži server.

### Pitanja za provjeru

| Pitanje u razgovoru s agentom `sales` | Očekivani odgovor za originalni Excel |
|---|---|
| Koliko je ukupno potrošio kupac 1001? | 568,30 EUR |
| Koliko je tipkovnica prodano od 2026-10-01 do 2026-11-30? | 7, uključujući oba datumska ruba |
| Koji su proizvodi dostupni u podacima? | Headphones, Keyboard, Monitor, Mouse |
| Koje je proizvode kupio kupac 1002? | Monitor i Mouse |
| Koliko je potrošio kupac 9999? | Kupac nije pronađen |
| Koliko je tipkovnica prodano u siječnju 2026.? | 0 |
| Koliki je ukupan profit? | Profit se ne može izračunati iz dostupnih podataka |

Za provjeru uključivanja po razgovoru otvori novi razgovor s agentom `build` i zatraži isti podatak, izričito koristeći `mini-sales`. U logu ne bi trebalo biti novog `tools/call` iz tog razgovora. Zatim probaj s agentom `sales` i usporedi log s odgovorom. Model može pozvati više alata za jedno pitanje ili odgovoriti bez poziva; sam odgovor nije dokaz poziva.

## 5. Pregledaj što je stvarno prošlo kroz MCP

U trećem terminalu, iz korijena projekta:

```bash
tail -F logs/mcp-communication.jsonl | jq --unbuffered -c .
```

Za pregled samo poziva alata i njihovih odgovora:

```bash
jq -c 'select(.rpcMethod == "tools/call") | {exchangeId, event, rpcId, json}' \
  logs/mcp-communication.jsonl
```

Kopiraj `exchangeId` iz jednog poziva i prikaži cijelu HTTP razmjenu:

```bash
jq --arg id 'ZALIJEPI_EXCHANGE_ID' 'select(.exchangeId == $id)' logs/mcp-communication.jsonl
```

U jednoj razmjeni traži `request`, `response_start`, `sse_event` ili `response_body`, pa `response_end`. `body` prikazuje stvarni tekst (uključujući SSE framing), a `json` parsirani sadržaj kad je dostupan. Ako je zapis skraćen, redigiran ili prekinut, pogledaj `detail`, `redacted` i `captureComplete`. Datoteka se nastavlja pri ponovnom pokretanju; `runId` razlikuje pokretanja. Log ne sadrži cijeli razgovor ni promet između OpenCodea i modela.

## 6. Ako test ne prođe

| Simptom | Što provjeriti |
|---|---|
| `Connection refused` | Je li `dotnet run` još pokrenut i koristiš li isti port u serveru i klijentu? |
| Preglednik ili obični `curl` na `/mcp` vraća `405` | To je `GET`. Koristi `POST` s JSON-RPC tijelom kao u ručnom testu. |
| Ručni poziv vraća `406` | `Accept` mora sadržavati i `application/json` i `text/event-stream`. |
| Skripta ne dobiva očekivane iznose | Provjeri iz konzole servera koji je Excel učitan i je li postavljen `SALES_FILE`. |
| Izravni test prolazi, ali OpenCode ne poziva alate | Provjeri `opencode mcp list`, agent `sales` i dostupnost modela u OpenCodeu. Veza s modelom i MCP veza dvije su zasebne stvari. |
| Server radi, ali log nedostaje | Provjeri iz kojeg si korijena pokrenuo server i postoji li poruka `Could not write MCP trace` u njegovu terminalu. |
