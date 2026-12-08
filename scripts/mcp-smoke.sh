#!/usr/bin/env bash
set -euo pipefail

for command in curl jq awk; do
    command -v "$command" >/dev/null || { printf 'Missing command: %s\n' "$command" >&2; exit 1; }
done

url=${1:-http://127.0.0.1:5000/mcp}
scratch=$(mktemp -d)
trap 'rm -f -- "$scratch/headers" "$scratch/body"; rmdir -- "$scratch"' EXIT

headers=(-H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream')

read_header() {
    awk -v name="$1" '
        { sub(/\r$/, "") }
        tolower($0) ~ "^" tolower(name) ":" {
            sub(/^[^:]*:[ \t]*/, "")
            print
            exit
        }
    ' "$scratch/headers"
}

post() {
    local method=$1 payload=$2 expected_status=$3 status
    status=$(curl --silent --show-error --no-buffer --max-time 10 "${headers[@]}" \
        --dump-header "$scratch/headers" --output "$scratch/body" --write-out '%{http_code}' \
        --data-binary "$payload" "$url")
    printf '%s: HTTP %s %s\n' "$method" "$status" "$(read_header Content-Type)" >&2
    if [[ $status != "$expected_status" ]]; then
        cat "$scratch/body" >&2
        printf '\nExpected HTTP %s.\n' "$expected_status" >&2
        return 1
    fi
}

read_reply() {
    local id=$1
    if [[ $(read_header Content-Type) == text/event-stream* ]]; then
        awk '
            { sub(/\r$/, "") }
            /^data(:|$)/ {
                sub(/^data:? ?/, "")
                data = data (lines++ ? "\n" : "") $0
            }
            /^$/ {
                if (lines) print data
                data = ""; lines = 0
            }
        ' "$scratch/body"
    else
        cat "$scratch/body"
    fi | jq -se --argjson id "$id" 'map(select(.id == $id)) | first'
}

# Offer a classic revision for this test; the server chooses the version actually used.
post initialize \
    '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"mini-sales-smoke","version":"1"}}}' \
    200
initialize=$(read_reply 1)
version=$(jq -er '.result.protocolVersion | select(type == "string" and length > 0)' <<<"$initialize")
session=$(read_header Mcp-Session-Id)
printf '%s\n' "$initialize" | jq '{protocolVersion: .result.protocolVersion, capabilities: .result.capabilities}'
headers+=(-H "MCP-Protocol-Version: $version")
if [[ -n $session ]]; then
    headers+=(-H "Mcp-Session-Id: $session")
fi

post notifications/initialized '{"jsonrpc":"2.0","method":"notifications/initialized"}' 202
[[ ! -s $scratch/body ]]

post tools/list '{"jsonrpc":"2.0","id":2,"method":"tools/list"}' 200
catalog=$(read_reply 2)
jq -e '([.result.tools[].name] | sort) == [
    "get_customer_purchase_dates", "get_customer_purchased_products", "get_customer_total_spending",
    "get_customers", "get_product_sales_quantity", "get_products"
]' <<<"$catalog" >/dev/null
jq '.result.tools[] | {name, inputSchema}' <<<"$catalog"

post tools/call \
    '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_customer_total_spending","arguments":{"customerId":1001}}}' \
    200
purchase=$(read_reply 3)
jq -e '.result | (.isError != true) and
    (.structuredContent == {customerId: 1001, totalSpending: 568.30, currency: "EUR"}) and
    ((.content[0].text | fromjson) == .structuredContent)' <<<"$purchase" >/dev/null
jq '.result' <<<"$purchase"

post tools/call \
    '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"get_customer_total_spending","arguments":{"customerId":9999}}}' \
    200
unknown=$(read_reply 4)
jq -e '.result | (.isError == true) and (.structuredContent.error.code == "unknown_customer")' \
    <<<"$unknown" >/dev/null
jq '.result' <<<"$unknown"

post tools/call \
    '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get_customers","arguments":{}}}' \
    200
customers=$(read_reply 5)
jq -e '.result | (.isError != true) and
    (.structuredContent == {customerIds: [1001, 1002, 1003, 1004]}) and
    ((.content[0].text | fromjson) == .structuredContent)' <<<"$customers" >/dev/null
jq '.result' <<<"$customers"

post tools/call \
    '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"get_customer_purchase_dates","arguments":{"customerId":1001}}}' \
    200
dates=$(read_reply 6)
jq -e '.result | (.isError != true) and
    (.structuredContent == {
        customerId: 1001, purchaseDates: ["2026-10-03", "2026-10-08", "2026-11-05", "2026-11-15"]
    }) and
    ((.content[0].text | fromjson) == .structuredContent)' <<<"$dates" >/dev/null
jq '.result' <<<"$dates"

post tools/call \
    '{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"get_customer_purchase_dates","arguments":{"customerId":9999}}}' \
    200
unknown_dates=$(read_reply 7)
jq -e '.result | (.isError == true) and (.structuredContent.error.code == "unknown_customer")' \
    <<<"$unknown_dates" >/dev/null
jq '.result' <<<"$unknown_dates"

printf 'MCP smoke test passed.\n'
