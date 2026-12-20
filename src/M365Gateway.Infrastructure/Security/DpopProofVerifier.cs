using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace M365Gateway.Infrastructure.Security;

public sealed record DpopVerificationResult(bool Valid, string? Thumbprint, string? Jti, string ErrorCode, string SafeMessage);

/// <summary>
/// Verifies RFC 9449 Demonstrating Proof-of-Possession (DPoP) proof JWTs for sender-constrained access tokens.
/// Validates <c>typ=dpop+jwt</c>, embedded public JWK signature, <c>htm</c>, <c>htu</c>, <c>iat</c> freshness,
/// <c>ath</c> (SHA-256 access-token hash), and optional <c>cnf.jkt</c> thumbprint binding.
/// </summary>
public static class DpopProofVerifier
{
    public static async Task<DpopVerificationResult> VerifyAsync(
        string? dpopHeader,
        string httpMethod,
        string httpUri,
        string accessToken,
        string? expectedThumbprint,
        DateTimeOffset nowUtc,
        TimeSpan? maxAge = null)
    {
        if (string.IsNullOrWhiteSpace(dpopHeader))
        {
            return Fail("dpop_missing", "DPoP proof header is required.");
        }

        var handler = new JsonWebTokenHandler();
        if (!handler.CanReadToken(dpopHeader))
        {
            return Fail("dpop_malformed", "DPoP header is not a valid JWT.");
        }

        var jwt = handler.ReadJsonWebToken(dpopHeader);
        if (!string.Equals(jwt.Typ, "dpop+jwt", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("dpop_invalid_typ", "DPoP proof typ header must be 'dpop+jwt'.");
        }

        if (!jwt.TryGetHeaderValue<JsonElement>("jwk", out var jwkElement) || jwkElement.ValueKind != JsonValueKind.Object)
        {
            return Fail("dpop_missing_jwk", "DPoP proof header must embed a public JWK.");
        }

        // Never accept private key material in a DPoP proof header.
        if (jwkElement.TryGetProperty("d", out _))
        {
            return Fail("dpop_private_key_forbidden", "DPoP proof header must contain only a public JWK.");
        }

        JsonWebKey jwk;
        try
        {
            jwk = new JsonWebKey(jwkElement.GetRawText());
        }
        catch (Exception)
        {
            return Fail("dpop_invalid_jwk", "DPoP proof embedded JWK could not be parsed.");
        }

        var validation = await handler.ValidateTokenAsync(dpopHeader, new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = false,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = jwk,
        });
        if (!validation.IsValid)
        {
            return Fail("dpop_invalid_signature", "DPoP proof signature verification failed.");
        }

        var htm = jwt.TryGetPayloadValue<string>("htm", out var htmVal) ? htmVal : null;
        if (!string.Equals(htm, httpMethod, StringComparison.OrdinalIgnoreCase))
        {
            return Fail("dpop_htm_mismatch", "DPoP proof htm claim does not match HTTP method.");
        }

        var htu = jwt.TryGetPayloadValue<string>("htu", out var htuVal) ? htuVal : null;
        var expectedHtu = StripQueryAndFragment(httpUri);
        if (!string.Equals(StripQueryAndFragment(htu), expectedHtu, StringComparison.OrdinalIgnoreCase))
        {
            return Fail("dpop_htu_mismatch", "DPoP proof htu claim does not match request URI.");
        }

        var jti = jwt.TryGetPayloadValue<string>("jti", out var jtiVal) ? jtiVal : null;
        if (string.IsNullOrWhiteSpace(jti))
        {
            return Fail("dpop_missing_jti", "DPoP proof requires a non-empty jti claim.");
        }

        if (!jwt.TryGetPayloadValue<long>("iat", out var iatSec))
        {
            return Fail("dpop_missing_iat", "DPoP proof requires an iat claim.");
        }
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(iatSec);
        var window = maxAge ?? TimeSpan.FromMinutes(2);
        if (issuedAt < nowUtc - window || issuedAt > nowUtc + TimeSpan.FromMinutes(1))
        {
            return Fail("dpop_expired", "DPoP proof iat is outside the allowed freshness window.");
        }

        var ath = jwt.TryGetPayloadValue<string>("ath", out var athVal) ? athVal : null;
        var expectedAth = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken)));
        if (!string.Equals(ath, expectedAth, StringComparison.Ordinal))
        {
            return Fail("dpop_ath_mismatch", "DPoP proof ath claim does not match the access token hash.");
        }

        var thumbprint = Base64UrlEncoder.Encode(jwk.ComputeJwkThumbprint());
        if (!string.IsNullOrWhiteSpace(expectedThumbprint) &&
            !string.Equals(thumbprint, expectedThumbprint, StringComparison.Ordinal))
        {
            return Fail("dpop_jkt_mismatch", "DPoP proof JWK thumbprint does not match token cnf.jkt binding.");
        }

        return new DpopVerificationResult(true, thumbprint, jti, "ok", "DPoP proof verified.");
    }

    private static string StripQueryAndFragment(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            return string.Empty;
        }
        return parsed.GetLeftPart(UriPartial.Path);
    }

    private static DpopVerificationResult Fail(string code, string message) =>
        new(false, null, null, code, message);
}
