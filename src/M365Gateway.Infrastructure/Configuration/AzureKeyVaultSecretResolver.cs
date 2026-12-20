using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;

namespace M365Gateway.Infrastructure.Configuration;

/// <summary>
/// Resolves Azure Key Vault secret references (<c>kv:&lt;vault-name&gt;/&lt;secret-name&gt;[/&lt;version&gt;]</c>
/// or full <c>https://&lt;vault&gt;.vault.azure.net/secrets/&lt;name&gt;</c> URIs) via Azure Key Vault REST API 7.4
/// authenticated with <see cref="TokenCredential"/> (defaulting to <see cref="DefaultAzureCredential"/>) (AGW-AUTH-010).
/// Restricts outbound calls strictly to official Azure Key Vault suffixes with redirects disabled.
/// </summary>
public sealed class AzureKeyVaultSecretResolver(
    TokenCredential? credential = null,
    HttpMessageInvoker? httpInvoker = null)
{
    private static readonly string[] AllowedVaultSuffixes =
    [
        ".vault.azure.net",
        ".vault.usgovcloudapi.net",
        ".vault.azure.cn",
    ];

    private static readonly HttpMessageInvoker DefaultInvoker = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    });

    private readonly TokenCredential _credential = credential ?? new DefaultAzureCredential();
    private readonly HttpMessageInvoker _http = httpInvoker ?? DefaultInvoker;

    public static bool TryParseVaultSecretUri(string reference, out Uri? secretUri)
    {
        secretUri = null;
        if (string.IsNullOrWhiteSpace(reference)) return false;
        var trimmed = reference.Trim();

        if (trimmed.StartsWith("kv:", StringComparison.OrdinalIgnoreCase))
        {
            var rest = trimmed[3..].Trim('/');
            var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is < 2 or > 3) return false;
            var vault = parts[0];
            var secret = parts[1];
            var version = parts.Length == 3 ? "/" + Uri.EscapeDataString(parts[2]) : string.Empty;
            if (!vault.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return false;
            var built = $"https://{vault}.vault.azure.net/secrets/{Uri.EscapeDataString(secret)}{version}?api-version=7.4";
            return Uri.TryCreate(built, UriKind.Absolute, out secretUri);
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) &&
            parsed.Scheme == Uri.UriSchemeHttps &&
            AllowedVaultSuffixes.Any(s => parsed.Host.EndsWith(s, StringComparison.OrdinalIgnoreCase)) &&
            parsed.AbsolutePath.StartsWith("/secrets/", StringComparison.OrdinalIgnoreCase))
        {
            var withVersion = parsed.Query.Contains("api-version=", StringComparison.OrdinalIgnoreCase)
                ? parsed
                : new Uri($"{parsed.GetLeftPart(UriPartial.Path)}?api-version=7.4");
            secretUri = withVersion;
            return true;
        }

        return false;
    }

    public async Task<string> ResolveAsync(string reference, CancellationToken cancellationToken = default)
    {
        if (!TryParseVaultSecretUri(reference, out var uri) || uri is null)
        {
            throw new ClientSecretReferenceException("secret_reference_invalid", "The Key Vault secret reference is invalid or points to a disallowed host.");
        }

        var scope = uri.Host.EndsWith(".vault.usgovcloudapi.net", StringComparison.OrdinalIgnoreCase)
            ? "https://vault.usgovcloudapi.net/.default"
            : uri.Host.EndsWith(".vault.azure.cn", StringComparison.OrdinalIgnoreCase)
                ? "https://vault.azure.cn/.default"
                : "https://vault.azure.net/.default";

        var token = await _credential.GetTokenAsync(new TokenRequestContext([scope]), cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new ClientSecretReferenceException("secret_reference_unavailable", $"Azure Key Vault returned HTTP {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!doc.RootElement.TryGetProperty("value", out var valueEl) || valueEl.ValueKind != JsonValueKind.String)
        {
            throw new ClientSecretReferenceException("secret_reference_unavailable", "Azure Key Vault response did not contain a secret value.");
        }
        var secret = valueEl.GetString()?.Trim();
        if (string.IsNullOrEmpty(secret))
        {
            throw new ClientSecretReferenceException("secret_reference_unavailable", "Azure Key Vault secret value was empty.");
        }
        return secret;
    }
}
