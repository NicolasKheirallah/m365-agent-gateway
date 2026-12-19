using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Tests.TestSupport;

public sealed class TestSigningAuthority : IDisposable
{
    private readonly RSA _rsa = RSA.Create(2048);
    public const string Kid = "test-signing-key-1";

    public SecurityKey PublicKey => new RsaSecurityKey(_rsa) { KeyId = Kid };

    public string IssuerFor(string tenantId, string? authority = "https://login.microsoftonline.com") =>
        $"{(authority ?? "https://login.microsoftonline.com").TrimEnd('/')}/{tenantId}/v2.0";

    public OpenIdConnectConfiguration CreateConfiguration(string tenantId, string authority = "https://login.microsoftonline.com")
    {
        var config = new OpenIdConnectConfiguration { Issuer = IssuerFor(tenantId, authority) };
        config.SigningKeys.Add(PublicKey);
        return config;
    }

    public string CreateToken(
        string tenantId,
        string audience,
        string clientId,
        string? objectId = "user-object-id-1",
        string? scope = "access_as_user",
        string[]? roles = null,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? expires = null,
        string? issuer = null,
        string? tenantOverride = null,
        RSA? signingKey = null,
        string? keyId = null,
        string? algorithm = null,
        string? authority = "https://login.microsoftonline.com",
        IDictionary<string, object>? extraClaims = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["tid"] = tenantOverride ?? tenantId,
            ["azp"] = clientId,
            ["jti"] = Guid.NewGuid().ToString(),
            ["sub"] = "subject-1",
            ["upn"] = "adele.vance@contoso.example",
            ["name"] = "Adele Vance",
        };
        if (objectId is not null) claims["oid"] = objectId;
        if (scope is not null) claims["scp"] = scope;
        if (roles is not null) claims["roles"] = roles;
        if (extraClaims is not null) foreach (var (k, v) in extraClaims) claims[k] = v;

        var now = DateTimeOffset.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer ?? IssuerFor(tenantId, authority),
            Audience = audience,
            Claims = claims,
            NotBefore = (notBefore ?? now.AddMinutes(-5)).UtcDateTime,
            IssuedAt = (notBefore ?? now.AddMinutes(-5)).UtcDateTime,
            Expires = (expires ?? now.AddMinutes(30)).UtcDateTime,
        };
        if (algorithm == "HS256")
        {
            descriptor.SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes("a-test-symmetric-secret-that-is-long-enough-123456")),
                SecurityAlgorithms.HmacSha256);
        }
        else
        {
            descriptor.SigningCredentials = new SigningCredentials(
                new RsaSecurityKey(signingKey ?? _rsa) { KeyId = keyId ?? Kid },
                SecurityAlgorithms.RsaSha256);
        }
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    public static string CreateUnsignedToken(string tenantId, string audience, string clientId)
    {
        static string Encode(object value) =>
            Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)));
        var header = Encode(new { alg = "none", typ = "JWT" });
        var payload = Encode(new Dictionary<string, object>
        {
            ["tid"] = tenantId,
            ["oid"] = "user-1",
            ["azp"] = clientId,
            ["scp"] = "access_as_user",
            ["aud"] = audience,
            ["iss"] = $"https://login.microsoftonline.com/{tenantId}/v2.0",
            ["exp"] = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds(),
        });
        return $"{header}.{payload}.";
    }

    public void Dispose() => _rsa.Dispose();
}

public sealed class TestEntraConfigurationSource(TestSigningAuthority authority) : IEntraConfigurationSource
{
    public bool Fail { get; set; }
    public int Calls { get; private set; }

    public Task<OpenIdConnectConfiguration> GetConfigurationAsync(string tenantId, CancellationToken cancellationToken)
    {
        Calls++;
        if (Fail) throw new InvalidOperationException("Metadata endpoint unavailable in test.");
        return Task.FromResult(authority.CreateConfiguration(tenantId));
    }
}
