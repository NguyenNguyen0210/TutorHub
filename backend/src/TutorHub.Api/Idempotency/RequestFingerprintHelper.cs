using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TutorHub.Api.Idempotency;

public static class RequestFingerprintHelper
{
    /// <summary>
    /// Computes a deterministic SHA-256 fingerprint from:
    /// HTTP Method + Normalized Path + Canonical Query + UserId + Canonical Body.
    /// </summary>
    public static async Task<string> ComputeHashAsync(
        HttpRequest request,
        Guid? userId,
        CancellationToken cancellationToken = default)
    {
        request.EnableBuffering();

        string bodyText = string.Empty;
        if (request.Body.CanSeek)
        {
            request.Body.Position = 0;
            using var reader = new StreamReader(
                request.Body,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false,
                leaveOpen: true);

            bodyText = await reader.ReadToEndAsync(cancellationToken);
            request.Body.Position = 0;
        }

        var canonicalBody = CanonicalizeBody(bodyText);
        var canonicalQuery = CanonicalizeQuery(request.Query);

        var method = request.Method.ToUpperInvariant();
        var normalizedPath = request.Path.Value?.TrimEnd('/')?.ToLowerInvariant() ?? string.Empty;
        var userScope = userId?.ToString("N") ?? "anonymous";

        var rawFingerprint = $"{method}|{normalizedPath}|{canonicalQuery}|{userScope}|{canonicalBody}";
        var fingerprintBytes = Encoding.UTF8.GetBytes(rawFingerprint);

        return Convert.ToHexString(SHA256.HashData(fingerprintBytes)).ToLowerInvariant();
    }

    private static string CanonicalizeQuery(IQueryCollection query)
    {
        if (query.Count == 0)
        {
            return string.Empty;
        }

        var pairs = new List<(string Key, string Value)>();
        foreach (var kvp in query)
        {
            if (kvp.Value.Count == 0)
            {
                pairs.Add((kvp.Key, string.Empty));
                continue;
            }

            foreach (var val in kvp.Value)
            {
                pairs.Add((kvp.Key, val ?? string.Empty));
            }
        }

        pairs.Sort((a, b) =>
        {
            var keyCmp = StringComparer.Ordinal.Compare(a.Key, b.Key);
            return keyCmp != 0 ? keyCmp : StringComparer.Ordinal.Compare(a.Value, b.Value);
        });

        return string.Join("&", pairs.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
    }

    private static string CanonicalizeBody(string bodyText)
    {
        var trimmed = bodyText.Trim();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return trimmed;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
            {
                WriteCanonicalJson(writer, doc.RootElement);
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return trimmed;
        }
    }

    private static void WriteCanonicalJson(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(prop.Name);
                    WriteCanonicalJson(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalJson(writer, item);
                }
                writer.WriteEndArray();
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }
}
