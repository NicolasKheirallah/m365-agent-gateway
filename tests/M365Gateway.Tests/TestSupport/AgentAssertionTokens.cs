using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace M365Gateway.Tests.TestSupport;

/// <summary>
/// A throwaway agent key pair for AGW-AUTH-006 tests. It exists only in test memory and is never written to a fixture.
/// </summary>
internal sealed record AgentTestKey(string Kid, string Alg, AsymmetricAlgorithm Private, string PublicPem)
{
    public static AgentTestKey CreateRsa(string kid, string alg, int bits = 2048)
    {
        var rsa = RSA.Create(bits);
        return new AgentTestKey(kid, alg, rsa, rsa.ExportSubjectPublicKeyInfoPem());
    }

    public static AgentTestKey CreateEc(string kid, ECCurve curve)
    {
        var ecdsa = ECDsa.Create(curve);
        return new AgentTestKey(kid, "ES256", ecdsa, ecdsa.ExportSubjectPublicKeyInfoPem());
    }
}

/// <summary>Builds compact JWS assertions by hand, so tests can produce the malformed and forged cases a library would refuse to make.</summary>
internal static class AgentAssertionTokens
{
    public const string Audience = "urn:m365-gateway:agent-assertion-tests";
    public const string TokenType = "m365agt+jwt";

    public static Dictionary<string, object?> Claims(string issuer, string subject, string audience, DateTimeOffset issuedAt,
        DateTimeOffset expiresAt, string jwtId) => new()
    {
        ["iss"] = issuer,
        ["sub"] = subject,
        ["aud"] = audience,
        ["iat"] = issuedAt.ToUnixTimeSeconds(),
        ["exp"] = expiresAt.ToUnixTimeSeconds(),
        ["jti"] = jwtId,
    };

    /// <summary>Signs the claims with the key's algorithm. The header carries the key's kid and the gateway token type.</summary>
    public static string Sign(AgentTestKey key, IDictionary<string, object?> claims, string? typeOverride = TokenType, string? kidOverride = null)
    {
        var header = new Dictionary<string, object?> { ["alg"] = key.Alg, ["typ"] = typeOverride, ["kid"] = kidOverride ?? key.Kid };
        var signingInput = Encode(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + Encode(JsonSerializer.SerializeToUtf8Bytes(claims));
        var data = Encoding.ASCII.GetBytes(signingInput);
        var signature = key.Alg switch
        {
            "RS256" => ((RSA)key.Private).SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            "PS256" => ((RSA)key.Private).SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss),
            "ES256" => ((ECDsa)key.Private).SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation),
            _ => throw new InvalidOperationException("Test key algorithm is not one the gateway accepts."),
        };
        return signingInput + "." + Encode(signature);
    }

    /// <summary>An unsigned token with the given header. Used for alg none.</summary>
    public static string Unsigned(IDictionary<string, object?> header, IDictionary<string, object?> claims) =>
        Encode(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + Encode(JsonSerializer.SerializeToUtf8Bytes(claims)) + ".";

    /// <summary>An HMAC-SHA256 token keyed with the public PEM bytes, the classic algorithm-confusion forgery.</summary>
    public static string HmacWithPublicKey(AgentTestKey key, IDictionary<string, object?> claims)
    {
        var header = new Dictionary<string, object?> { ["alg"] = "HS256", ["typ"] = TokenType, ["kid"] = key.Kid };
        var signingInput = Encode(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + Encode(JsonSerializer.SerializeToUtf8Bytes(claims));
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key.PublicPem), Encoding.ASCII.GetBytes(signingInput));
        return signingInput + "." + Encode(signature);
    }

    private static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
