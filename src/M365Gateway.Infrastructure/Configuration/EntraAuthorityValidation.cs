namespace M365Gateway.Infrastructure.Configuration;

/// <summary>Validates explicit HTTPS-only authority configuration before token/metadata clients use it.</summary>
public static class EntraAuthorityValidation
{
    public static bool IsValidHttpsAuthority(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value != value.Trim()) return false;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && !string.IsNullOrEmpty(uri.Host)
            && (uri.AbsolutePath is "" or "/")
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment);
    }
}
