using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace M365Gateway.Infrastructure.Security;

/// <summary>One public key registered for an agent. Only the public half is ever stored; the key is pinned to one algorithm.</summary>
public sealed record AgentAssertionKey(string Kid, string Alg, string PublicKeyPem);

/// <summary>The policy an assertion must meet. The audience is exact, and the lifetime and skew are the configured limits.</summary>
public sealed record AgentAssertionOptions(string Audience, TimeSpan MaxLifetime, TimeSpan ClockSkew);

/// <summary>Unverified header and issuer fields, read only to choose which agent and key to check against. Never trusted.</summary>
public sealed record AgentAssertionRouting(string? Issuer, string? KeyId, string? Algorithm, string? TokenType);

/// <summary>The result of verification. A refusal carries a reason code for the audit log only; the caller returns a generic 401.</summary>
public sealed record AgentAssertionVerification(bool Success, string? ReasonCode, string? KeyId = null, string? JwtId = null, DateTimeOffset ExpiresAt = default)
{
    public static AgentAssertionVerification Refused(string reason) => new(false, reason);
}

/// <summary>
/// Verifies a private_key_jwt assertion (AGW-AUTH-006). Algorithms are pinned to RS256, PS256 and ES256, and the key
/// is the one registered under the token's kid, with the same algorithm. The audience must match exactly. The issuer
/// and subject must both be the agent. The token type must be the gateway's. Lifetime is capped and skew is bounded.
/// The replay check is separate, in <see cref="AgentAssertionReplayStore"/>, and runs only after this passes.
/// </summary>
public static class AgentAssertionVerifier
{
    /// <summary>The JOSE typ the gateway requires. Entra access tokens carry typ JWT, so they never take this path.</summary>
    public const string TokenType = "m365agt+jwt";

    public static IReadOnlyList<string> AllowedAlgorithms { get; } = ["RS256", "PS256", "ES256"];

    private const int MaxTokenLength = 8192;
    private const int MaxJwtIdLength = 128;

    /// <summary>
    /// Reads the routing fields without validating anything. Used only to choose the agent and key to check against.
    /// Returns false for input that is not a compact JWS.
    /// </summary>
    public static bool TryReadRouting(string token, out AgentAssertionRouting routing)
    {
        routing = new AgentAssertionRouting(null, null, null, null);
        if (string.IsNullOrWhiteSpace(token) || token.Length > MaxTokenLength)
        {
            return false;
        }
        try
        {
            var jwt = new JsonWebTokenHandler().ReadJsonWebToken(token);
            routing = new AgentAssertionRouting(jwt.Issuer, jwt.Kid, jwt.Alg, jwt.Typ);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or SecurityTokenException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>True only when the header's typ is the gateway's assertion type. A malformed token is not an assertion.</summary>
    public static bool IsAgentAssertion(string token) =>
        TryReadRouting(token, out var routing) && string.Equals(routing.TokenType, TokenType, StringComparison.Ordinal);

    public static async Task<AgentAssertionVerification> VerifyAsync(
        string token,
        string agentId,
        IReadOnlyList<AgentAssertionKey> keys,
        AgentAssertionOptions options,
        DateTimeOffset now)
    {
        if (!TryReadRouting(token, out var routing))
        {
            return AgentAssertionVerification.Refused("assertion_malformed");
        }
        if (!string.Equals(routing.TokenType, TokenType, StringComparison.Ordinal))
        {
            return AgentAssertionVerification.Refused("assertion_type_not_allowed");
        }
        if (routing.Algorithm is null || !AllowedAlgorithms.Contains(routing.Algorithm, StringComparer.Ordinal))
        {
            return AgentAssertionVerification.Refused("assertion_algorithm_not_allowed");
        }
        if (!string.Equals(routing.Issuer, agentId, StringComparison.Ordinal))
        {
            return AgentAssertionVerification.Refused("invalid_agent_assertion");
        }
        var registered = routing.KeyId is null ? null : keys.FirstOrDefault(k => string.Equals(k.Kid, routing.KeyId, StringComparison.Ordinal));
        if (registered is null || !string.Equals(registered.Alg, routing.Algorithm, StringComparison.Ordinal))
        {
            return AgentAssertionVerification.Refused("invalid_agent_assertion");
        }
        var signingKey = LoadPublicKey(registered);
        if (signingKey is null)
        {
            return AgentAssertionVerification.Refused("invalid_agent_assertion");
        }

        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        var parameters = new TokenValidationParameters
        {
            // Pinned to the one algorithm this key is registered for, so no other algorithm can be selected.
            ValidAlgorithms = [routing.Algorithm],
            ValidTypes = [TokenType],
            IssuerSigningKey = signingKey,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            ValidateIssuer = true,
            ValidIssuer = agentId,
            ValidateAudience = true,
            ValidAudience = options.Audience,
            // Expiry and not-before are checked below against the injected clock, so the tests are deterministic.
            ValidateLifetime = false,
        };

        TokenValidationResult result;
        try
        {
            result = await handler.ValidateTokenAsync(token, parameters);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return AgentAssertionVerification.Refused("invalid_agent_assertion");
        }
        if (!result.IsValid)
        {
            return AgentAssertionVerification.Refused(MapFailure(result.Exception));
        }

        var jwt = handler.ReadJsonWebToken(token);
        var skew = options.ClockSkew;
        if (!jwt.TryGetPayloadValue("exp", out long expSeconds) || !jwt.TryGetPayloadValue("iat", out long iatSeconds))
        {
            return AgentAssertionVerification.Refused("assertion_lifetime_missing");
        }
        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(expSeconds);
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(iatSeconds);
        if (jwt.TryGetPayloadValue("nbf", out long nbfSeconds) && DateTimeOffset.FromUnixTimeSeconds(nbfSeconds) > now + skew)
        {
            return AgentAssertionVerification.Refused("assertion_not_yet_valid");
        }
        if (issuedAt > now + skew)
        {
            return AgentAssertionVerification.Refused("assertion_not_yet_valid");
        }
        if (now > expiresAt + skew)
        {
            return AgentAssertionVerification.Refused("assertion_expired");
        }
        var lifetime = expiresAt - issuedAt;
        if (lifetime <= TimeSpan.Zero)
        {
            return AgentAssertionVerification.Refused("assertion_lifetime_invalid");
        }
        if (lifetime > options.MaxLifetime)
        {
            return AgentAssertionVerification.Refused("assertion_lifetime_too_long");
        }
        if (!string.Equals(jwt.Subject, agentId, StringComparison.Ordinal))
        {
            return AgentAssertionVerification.Refused("invalid_agent_assertion");
        }
        var jwtId = jwt.Id;
        if (string.IsNullOrEmpty(jwtId))
        {
            return AgentAssertionVerification.Refused("assertion_jwt_id_missing");
        }
        if (jwtId.Length > MaxJwtIdLength)
        {
            return AgentAssertionVerification.Refused("assertion_jwt_id_invalid");
        }
        return new AgentAssertionVerification(true, null, registered.Kid, jwtId, expiresAt);
    }

    private static string MapFailure(Exception? failure) => failure switch
    {
        SecurityTokenInvalidAudienceException => "assertion_audience_mismatch",
        SecurityTokenInvalidTypeException => "assertion_type_not_allowed",
        SecurityTokenInvalidAlgorithmException => "assertion_algorithm_not_allowed",
        _ => "invalid_agent_assertion",
    };

    private static SecurityKey? LoadPublicKey(AgentAssertionKey key)
    {
        try
        {
            if (key.Alg is "RS256" or "PS256")
            {
                var rsa = RSA.Create();
                rsa.ImportFromPem(key.PublicKeyPem);
                return new RsaSecurityKey(rsa) { KeyId = key.Kid };
            }
            if (key.Alg == "ES256")
            {
                var ecdsa = ECDsa.Create();
                ecdsa.ImportFromPem(key.PublicKeyPem);
                return new ECDsaSecurityKey(ecdsa) { KeyId = key.Kid };
            }
        }
        catch (CryptographicException)
        {
            // A stored key that no longer imports refuses the assertion. It never falls back to another key.
        }
        return null;
    }
}

/// <summary>
/// Validates a candidate key registration before it is stored (AGW-AUTH-006). Only public keys are accepted: a PEM that
/// is a private key is refused even when it would import. RSA keys must be at least 2048 bits, and ES256 keys must use
/// the P-256 curve. An agent holds at most four keys, each with a unique kid.
/// </summary>
public static class AgentAssertionKeyRegistration
{
    public const int MaxKeysPerAgent = 4;
    private const int MaxPemLength = 4096;
    private const string P256Oid = "1.2.840.10045.3.1.7";
    private static readonly Regex KidPattern = new("^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant);

    public static AgentAssertionKeyRegistrationResult Validate(IReadOnlyList<AgentAssertionKey> keys)
    {
        var errors = new List<string>();
        if (keys.Count is < 1 or > MaxKeysPerAgent)
        {
            errors.Add($"Register between 1 and {MaxKeysPerAgent} public keys.");
        }
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (key.Kid is null || !KidPattern.IsMatch(key.Kid))
            {
                errors.Add("Each key id must be 1 to 64 letters, digits, dots, underscores or hyphens.");
            }
            else if (!seenIds.Add(key.Kid))
            {
                errors.Add("Key ids must be unique for an agent.");
            }
            if (key.Alg is null || !AgentAssertionVerifier.AllowedAlgorithms.Contains(key.Alg, StringComparer.Ordinal))
            {
                errors.Add("Each key's algorithm must be RS256, PS256 or ES256.");
                continue;
            }
            errors.AddRange(CheckPublicKey(key));
        }
        return new AgentAssertionKeyRegistrationResult(errors);
    }

    private static List<string> CheckPublicKey(AgentAssertionKey key)
    {
        var pem = key.PublicKeyPem ?? string.Empty;
        if (pem.Length > MaxPemLength || !pem.Contains("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
            pem.Contains("PRIVATE", StringComparison.Ordinal))
        {
            return ["Register a public key in PEM form (BEGIN PUBLIC KEY). A private key is never accepted."];
        }
        return key.Alg is "RS256" or "PS256" ? CheckRsa(key.Alg, pem) : CheckEc(pem);
    }

    private static List<string> CheckRsa(string alg, string pem)
    {
        using var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(pem);
        }
        catch (CryptographicException)
        {
            return [$"The {alg} key is not a readable RSA public key."];
        }
        return rsa.KeySize < 2048 ? ["RSA keys must be at least 2048 bits."] : [];
    }

    private static List<string> CheckEc(string pem)
    {
        using var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(pem);
        }
        catch (CryptographicException)
        {
            return ["The ES256 key is not a readable EC public key."];
        }
        return ecdsa.ExportParameters(false).Curve.Oid?.Value == P256Oid ? [] : ["ES256 keys must use the P-256 curve."];
    }
}

public sealed record AgentAssertionKeyRegistrationResult(IReadOnlyList<string> Errors);
