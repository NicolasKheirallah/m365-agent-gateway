using System.Text.Json;
using System.Text.RegularExpressions;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Tools;

/// <summary>
/// Defense-in-depth output filter applied to every provider response. Explicit provider DTOs
/// are the primary control; this filter strips credential and content-like keys, bounds size,
/// and redacts bearer/JWT-shaped material if a provider bug ever introduces it.
/// </summary>
public static partial class ResponseSanitizer
{
    public const int MaxSerializedBytes = 512 * 1024;
    private const int MaxDepth = 16;
    private const int MaxStringLength = 8192;
    private const int MaxPropertyNameLength = 512;
    private const int MaxArrayLength = 200;
    private const int MaxObjectProperties = 2000;

    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.Ordinal)
    {
        "accesstoken", "refreshtoken", "idtoken", "clientsecret", "clientassertion",
        "authorization", "password", "setcookie", "cookie", "apikey", "secret", "bearertoken",
        "connectionstring", "privatekey", "privatekeypem", "clientcertificate", "certificatepassword",
        "sharedsecret", "encryptionkey", "signingkey",
    };

    private static readonly HashSet<string> ContentKeys = new(StringComparer.Ordinal)
    {
        "body", "bodypreview", "bodytext", "bodycontent", "htmlbody", "textbody", "rawbody",
        "rawcontent", "uniquebody", "contentbytes", "content", "contentbody", "mimecontent",
        "encryptedcontent", "attachments", "attachment", "downloadurl",
    };

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex JwtPattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();

    public static JsonElement Sanitize(JsonElement input)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteSanitized(writer, input, 0);
        }

        if (stream.Length > MaxSerializedBytes)
        {
            throw new ProviderException("response_too_large", "The provider response exceeded the gateway size limit.");
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static void WriteSanitized(Utf8JsonWriter writer, JsonElement element, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new ProviderException("response_too_large", "The provider response exceeded the nesting limit.");
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var propertyCount = 0;
                foreach (var property in element.EnumerateObject())
                {
                    if (++propertyCount > MaxObjectProperties)
                    {
                        throw new ProviderException("response_too_large", "The provider response exceeded the object property limit.");
                    }
                    if (property.Name.Length > MaxPropertyNameLength)
                    {
                        throw new ProviderException("response_too_large", "The provider response exceeded the property-name length limit.");
                    }
                    var normalized = NormalizeKey(property.Name);
                    if (SensitiveKeys.Contains(normalized) || ContentKeys.Contains(normalized) ||
                        normalized.EndsWith("token", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    writer.WritePropertyName(property.Name);
                    WriteSanitized(writer, property.Value, depth + 1);
                    if (writer.BytesCommitted + writer.BytesPending > MaxSerializedBytes)
                    {
                        throw new ProviderException("response_too_large", "The provider response exceeded the gateway size limit.");
                    }
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                var count = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (count++ >= MaxArrayLength)
                    {
                        throw new ProviderException("response_too_large", "The provider response exceeded the array limit.");
                    }
                    WriteSanitized(writer, item, depth + 1);
                    if (writer.BytesCommitted + writer.BytesPending > MaxSerializedBytes)
                    {
                        throw new ProviderException("response_too_large", "The provider response exceeded the gateway size limit.");
                    }
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(SanitizeString(element.GetString() ?? string.Empty));
                break;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var integer)) writer.WriteNumberValue(integer);
                else if (element.TryGetDecimal(out var number)) writer.WriteNumberValue(number);
                else writer.WriteNullValue();
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                writer.WriteNullValue();
                break;
            default:
                throw new ProviderException("invalid_provider_response", "The provider returned an unsupported JSON value.");
        }
    }

    private static string SanitizeString(string value)
    {
        var cleaned = value.Replace("\0", string.Empty, StringComparison.Ordinal);
        cleaned = BearerPattern().Replace(cleaned, "[REDACTED]");
        cleaned = JwtPattern().Replace(cleaned, "[REDACTED]");
        if (cleaned.Length > MaxStringLength)
        {
            cleaned = cleaned[..MaxStringLength] + "…";
        }
        return cleaned;
    }

    private static string NormalizeKey(string key) =>
        WhitespacePattern().Replace(key, string.Empty).Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
}
