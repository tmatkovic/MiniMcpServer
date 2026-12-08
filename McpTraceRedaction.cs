using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed record McpTraceBody(string? Text, JsonElement? Json, bool Redacted = false, string? OmittedReason = null);

sealed class McpTraceRedaction
{
    private static readonly byte[] SessionKey = RandomNumberGenerator.GetBytes(32);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex UnicodeEscape = new(@"\\u([0-9a-f]{4})", RegexOptions.IgnoreCase);
    private static readonly Regex CredentialText = new(
        """
        (?ix) \b(bearer|basic)\s+\S+ | -----BEGIN[^-\r\n]*PRIVATE\ KEY |
        \b(authorization|proxy[-_ ]?authorization|(?:set[-_ ]?)?cookie|(?:[\w.-]+[-_])?api[-_ ]?key|
        (?:[\w.-]+[-_])?token|(?:[\w.-]+[-_])?(?:password|passwd|secret|credentials?)|
        (?:[\w.-]+[/._-])?session[-_ ]?id)
        ["']?\s*[:=]
        """, RegexOptions.CultureInvariant);

    private static readonly string[] ProtocolHeaders =
    [
        "Accept", "Content-Type", "Content-Length", "MCP-Protocol-Version", "Mcp-Method", "Mcp-Name",
        "Last-Event-ID", "Allow", "Cache-Control", "Content-Encoding"
    ];

    private readonly HashSet<string> secrets = new(StringComparer.Ordinal);

    public string? CaptureSession(IHeaderDictionary headers)
    {
        var session = headers["Mcp-Session-Id"].ToString();
        if (session.Length == 0)
        {
            return null;
        }

        secrets.Add(session);
        var digest = HMACSHA256.HashData(SessionKey, Encoding.UTF8.GetBytes(session));
        return "session-" + Convert.ToHexString(digest.AsSpan(0, 12));
    }

    public void ObserveSensitiveHeaders(IHeaderDictionary headers)
    {
        foreach (var (name, values) in headers)
        {
            if (!IsCredentialName(name))
            {
                continue;
            }

            foreach (var value in values)
            {
                if (string.IsNullOrEmpty(value))
                {
                    continue;
                }

                secrets.Add(value);
                if (name.EndsWith("authorization", StringComparison.OrdinalIgnoreCase))
                {
                    var separator = value.IndexOf(' ');
                    if (separator >= 0 && separator < value.Length - 1)
                    {
                        secrets.Add(value[(separator + 1)..].Trim());
                    }
                }
                else if (name.EndsWith("cookie", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var cookie in value.Split(';'))
                    {
                        var separator = cookie.IndexOf('=');
                        if (separator >= 0 && separator < cookie.Length - 1)
                        {
                            secrets.Add(cookie[(separator + 1)..].Trim().Trim('"'));
                        }
                    }
                }
            }
        }

        secrets.Remove("");
    }

    public Dictionary<string, string> Headers(IHeaderDictionary headers)
    {
        var captured = new Dictionary<string, string>();
        foreach (var name in ProtocolHeaders)
        {
            if (headers.TryGetValue(name, out var value))
            {
                captured.Add(name, SafeText(value.ToString()));
            }
        }

        return captured;
    }

    public string SafeText(string text) => ContainsCredential(text) ? "[REDACTED]" : text;

    public McpTraceBody Capture(ReadOnlySpan<byte> bytes, bool sse = false)
    {
        string text;
        try
        {
            text = Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return new(null, null, OmittedReason: "invalid_utf8");
        }

        if (!sse)
        {
            return CaptureText(text);
        }

        var data = new List<string>();
        var sensitiveFraming = false;
        foreach (var line in text.Split('\r', '\n'))
        {
            if (line == "data")
            {
                data.Add("");
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                data.Add(line.StartsWith("data: ", StringComparison.Ordinal) ? line[6..] : line[5..]);
            }
            else
            {
                sensitiveFraming |= ContainsCredential(line);
            }
        }

        var payload = CaptureText(string.Join('\n', data));
        if (payload.Redacted || sensitiveFraming)
        {
            return new(null, payload.Json, Redacted: true, OmittedReason: "sse_framing_redacted");
        }

        return new(text, payload.Json);
    }

    private McpTraceBody CaptureText(string text)
    {
        if (text.Length == 0)
        {
            return new("", null);
        }

        try
        {
            using var parsed = JsonDocument.Parse(text);
            LearnJsonSecrets(parsed.RootElement);
            var buffer = new ArrayBufferWriter<byte>();
            using var writer = new Utf8JsonWriter(buffer);
            var changed = WriteSafeJson(writer, parsed.RootElement);
            if (!changed)
            {
                return new(text, parsed.RootElement.Clone());
            }

            writer.Flush();
            using var safe = JsonDocument.Parse(buffer.WrittenMemory);
            return new(null, safe.RootElement.Clone(), Redacted: true, OmittedReason: "json_body_redacted");
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // Escaped or malformed credentials cannot reliably be isolated without a parsed tree.
            return ContainsCredential(text) || text.Contains("\\u", StringComparison.OrdinalIgnoreCase)
                ? new(null, null, Redacted: true, OmittedReason: "unparseable_body_redacted")
                : new(text, null);
        }
    }

    private void LearnJsonSecrets(JsonElement json)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in json.EnumerateObject())
                {
                    if (IsCredentialName(property.Name))
                    {
                        RememberSecret(property.Value);
                    }
                    else
                    {
                        LearnJsonSecrets(property.Value);
                    }
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in json.EnumerateArray())
                {
                    LearnJsonSecrets(item);
                }
                break;
        }
    }

    private void RememberSecret(JsonElement json)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.String when json.GetString() is { Length: > 0 } value:
                secrets.Add(value);
                if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
                {
                    secrets.Add(value[(value.IndexOf(' ') + 1)..]);
                }
                break;
            case JsonValueKind.Object:
                foreach (var property in json.EnumerateObject())
                {
                    RememberSecret(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in json.EnumerateArray())
                {
                    RememberSecret(item);
                }
                break;
            case JsonValueKind.Number:
                secrets.Add(json.GetRawText());
                break;
        }
        secrets.Remove("");
    }

    private bool WriteSafeJson(Utf8JsonWriter writer, JsonElement json)
    {
        var changed = false;
        switch (json.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in json.EnumerateObject())
                {
                    var safeName = SafeText(property.Name);
                    changed |= safeName != property.Name;
                    writer.WritePropertyName(safeName);
                    if (IsCredentialName(property.Name))
                    {
                        writer.WriteStringValue("[REDACTED]");
                        changed = true;
                    }
                    else
                    {
                        changed |= WriteSafeJson(writer, property.Value);
                    }
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in json.EnumerateArray())
                {
                    changed |= WriteSafeJson(writer, item);
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.String when ContainsCredential(json.GetString()!):
            case JsonValueKind.Number when secrets.Contains(json.GetRawText()):
                writer.WriteStringValue("[REDACTED]");
                changed = true;
                break;
            default:
                json.WriteTo(writer);
                break;
        }

        return changed;
    }

    private bool ContainsCredential(string text)
    {
        if (HasCredential(text))
        {
            return true;
        }

        if (!text.Contains("\\u", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // TextContent may itself hold JSON, including escaped property names or credential values.
        var decoded = UnicodeEscape.Replace(text, match =>
        {
            var codePoint = int.Parse(match.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return ((char)codePoint).ToString();
        });
        return HasCredential(decoded);
    }

    private bool HasCredential(string text) =>
        text.Length > 0 && (CredentialText.IsMatch(text)
            || secrets.Any(secret => text.Contains(secret, StringComparison.Ordinal)));

    private static bool IsCredentialName(string name)
    {
        var normalized = string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        if (normalized == "progresstoken")
        {
            // MCP uses this token for progress correlation; OpenCode can reuse the RPC ID as its value.
            return false;
        }

        return normalized is "authorization" or "proxyauthorization" or "cookie" or "setcookie" or "credential"
            or "credentials" or "passwd"
            || normalized.EndsWith("apikey", StringComparison.Ordinal)
            || normalized.EndsWith("password", StringComparison.Ordinal)
            || normalized.EndsWith("secret", StringComparison.Ordinal)
            || normalized.EndsWith("token", StringComparison.Ordinal)
            || normalized.EndsWith("sessionid", StringComparison.Ordinal);
    }
}
