using System.Text.Json.Serialization;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Security;

public sealed record OAuthProtectedResourceMetadataDocument(
    [property: JsonPropertyName("resource")] string Resource,
    [property: JsonPropertyName("authorization_servers")] IReadOnlyList<string> AuthorizationServers,
    [property: JsonPropertyName("scopes_supported")] IReadOnlyList<string> ScopesSupported,
    [property: JsonPropertyName("bearer_methods_supported")] IReadOnlyList<string> BearerMethodsSupported,
    [property: JsonPropertyName("resource_name")] string ResourceName);

/// <summary>
/// Builds metadata only from explicit canonical operator configuration. It never derives the
/// public origin from request Host or forwarded headers.
/// </summary>
public static class OAuthProtectedResourceMetadata
{
    public const string EndpointPath = "/.well-known/oauth-protected-resource/mcp";
    public const string McpResourcePath = "/mcp";
    public const string DefaultResourceName = "M365 Agent Gateway";

    public static OAuthProtectedResourceMetadataDocument? TryCreate(
        GatewaySettings settings,
        bool allowLoopbackHttp,
        out Uri? metadataUrl)
    {
        metadataUrl = null;
        if (!settings.McpOAuthMetadata.Enabled) return null;
        var entra = settings.Entra;
        if (string.IsNullOrWhiteSpace(entra.GatewayAudience) || string.IsNullOrWhiteSpace(entra.ApiScope)) return null;
        if (!Uri.TryCreate(settings.PublicBaseUrl, UriKind.Absolute, out var publicBase) ||
            !string.IsNullOrEmpty(publicBase.UserInfo) ||
            !string.IsNullOrEmpty(publicBase.Query) ||
            !string.IsNullOrEmpty(publicBase.Fragment) ||
            !(publicBase.AbsolutePath == "/" || publicBase.AbsolutePath.Length == 0) ||
            publicBase.Host.Contains('*')) return null;
        bool loopback = publicBase.IsLoopback;
        if (publicBase.Scheme != Uri.UriSchemeHttps &&
            !(allowLoopbackHttp && publicBase.Scheme == Uri.UriSchemeHttp && loopback)) return null;
        if (!EntraAuthorityValidation.IsValidHttpsAuthority(entra.AuthorityHost)) return null;

        var origin = publicBase.GetLeftPart(UriPartial.Authority);
        var mcpResource = $"{origin}{McpResourcePath}";
        var audience = entra.GatewayAudience.Trim().TrimEnd('/');
        var scope = audience.Contains("://", StringComparison.Ordinal)
            ? $"{audience}/{entra.ApiScope.Trim()}"
            : $"api://{audience}/{entra.ApiScope.Trim()}";
        // OAuth scope-token characters exclude whitespace, quotes and backslash; a malformed
        // configured value must not be published in discovery metadata.
        if (scope.Any(ch => !(ch == 0x21 || (ch >= 0x23 && ch <= 0x5B) || (ch >= 0x5D && ch <= 0x7E))))
            return null;
        var metadata = $"{origin}{EndpointPath}";
        metadataUrl = new Uri(metadata, UriKind.Absolute);
        return new OAuthProtectedResourceMetadataDocument(
            mcpResource,
            [$"{entra.AuthorityHost.TrimEnd('/')}/organizations/v2.0"],
            [scope],
            ["header"],
            string.IsNullOrWhiteSpace(settings.McpOAuthMetadata.ResourceName)
                ? DefaultResourceName
                : settings.McpOAuthMetadata.ResourceName.Trim());
    }
}
