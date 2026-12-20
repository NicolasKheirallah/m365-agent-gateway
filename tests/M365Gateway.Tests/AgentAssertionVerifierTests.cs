using System.Security.Cryptography;
using M365Gateway.Infrastructure.Data;
using Xunit;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-AUTH-006 verifier, key registration and replay store. The verifier is pure, so these tests use generated keys and
/// explicit clocks. The replay restart test uses a file-backed SQLite database with the real migrations.
/// </summary>
[Trait("Category", "Security")]
public sealed class AgentAssertionVerifierTests
{
    private const string AgentId = "agent-assertion-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly AgentAssertionOptions Options = new(AgentAssertionTokens.Audience, TimeSpan.FromSeconds(300), TimeSpan.FromSeconds(60));

    private static AgentTestKey KeyFor(string alg) => alg switch
    {
        "RS256" or "PS256" => AgentTestKey.CreateRsa("kid-" + alg, alg),
        _ => AgentTestKey.CreateEc("kid-" + alg, ECCurve.NamedCurves.nistP256),
    };

    private static AgentAssertionKey Registered(AgentTestKey key, string? alg = null) =>
        new(key.Kid, alg ?? key.Alg, key.PublicPem);

    private static IDictionary<string, object?> ValidClaims(string jwtId = "jti-1") =>
        AgentAssertionTokens.Claims(AgentId, AgentId, AgentAssertionTokens.Audience, Now.AddSeconds(-5), Now.AddMinutes(2), jwtId);

    private static Task<AgentAssertionVerification> VerifyAsync(string token, AgentTestKey key, string? registeredAlg = null) =>
        AgentAssertionVerifier.VerifyAsync(token, AgentId, [Registered(key, registeredAlg)], Options, Now);

    [Theory]
    [InlineData("RS256")]
    [InlineData("PS256")]
    [InlineData("ES256")]
    public async Task A_correctly_signed_assertion_is_accepted_for_each_pinned_algorithm(string alg)
    {
        var key = KeyFor(alg);
        var result = await VerifyAsync(AgentAssertionTokens.Sign(key, ValidClaims()), key);

        Assert.True(result.Success, result.ReasonCode);
        Assert.Equal(key.Kid, result.KeyId);
        Assert.Equal("jti-1", result.JwtId);
        Assert.Equal(Now.AddMinutes(2).ToUnixTimeSeconds(), result.ExpiresAt.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task An_unsigned_alg_none_token_is_refused()
    {
        var key = KeyFor("RS256");
        var header = new Dictionary<string, object?> { ["alg"] = "none", ["typ"] = AgentAssertionTokens.TokenType, ["kid"] = key.Kid };
        var result = await VerifyAsync(AgentAssertionTokens.Unsigned(header, ValidClaims()), key);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task An_HMAC_token_keyed_with_the_public_key_is_refused()
    {
        var key = KeyFor("RS256");
        var result = await VerifyAsync(AgentAssertionTokens.HmacWithPublicKey(key, ValidClaims()), key);

        Assert.False(result.Success);
        Assert.Equal("assertion_algorithm_not_allowed", result.ReasonCode);
    }

    [Fact]
    public async Task A_header_algorithm_that_differs_from_the_registered_algorithm_is_refused()
    {
        // Same RSA key material; the registration pins PS256, so an RS256-signed token is not the registered algorithm.
        var key = KeyFor("RS256");
        var result = await VerifyAsync(AgentAssertionTokens.Sign(key, ValidClaims()), key, registeredAlg: "PS256");

        Assert.False(result.Success);
    }

    [Fact]
    public async Task A_token_for_a_different_audience_is_refused()
    {
        var key = KeyFor("RS256");
        var claims = AgentAssertionTokens.Claims(AgentId, AgentId, "urn:someone-else", Now.AddSeconds(-5), Now.AddMinutes(2), "jti-aud");
        var result = await VerifyAsync(AgentAssertionTokens.Sign(key, claims), key);

        Assert.False(result.Success);
        Assert.Equal("assertion_audience_mismatch", result.ReasonCode);
    }

    [Fact]
    public async Task A_token_expired_beyond_the_clock_skew_is_refused_and_one_within_it_is_accepted()
    {
        var key = KeyFor("RS256");
        var expiredLongAgo = AgentAssertionTokens.Claims(AgentId, AgentId, AgentAssertionTokens.Audience, Now.AddMinutes(-10), Now.AddMinutes(-5), "jti-old");
        var expiredWithinSkew = AgentAssertionTokens.Claims(AgentId, AgentId, AgentAssertionTokens.Audience, Now.AddMinutes(-3), Now.AddSeconds(-30), "jti-skew");

        var old = await VerifyAsync(AgentAssertionTokens.Sign(key, expiredLongAgo), key);
        var skew = await VerifyAsync(AgentAssertionTokens.Sign(key, expiredWithinSkew), key);

        Assert.False(old.Success);
        Assert.Equal("assertion_expired", old.ReasonCode);
        Assert.True(skew.Success, skew.ReasonCode);
    }

    [Fact]
    public async Task A_lifetime_longer_than_the_configured_maximum_is_refused()
    {
        var key = KeyFor("RS256");
        var claims = AgentAssertionTokens.Claims(AgentId, AgentId, AgentAssertionTokens.Audience, Now, Now.AddSeconds(301), "jti-long");
        var result = await VerifyAsync(AgentAssertionTokens.Sign(key, claims), key);

        Assert.False(result.Success);
        Assert.Equal("assertion_lifetime_too_long", result.ReasonCode);
    }

    [Fact]
    public async Task A_token_without_a_jwt_id_is_refused()
    {
        var key = KeyFor("RS256");
        var claims = ValidClaims();
        claims.Remove("jti");
        var result = await VerifyAsync(AgentAssertionTokens.Sign(key, claims), key);

        Assert.False(result.Success);
        Assert.Equal("assertion_jwt_id_missing", result.ReasonCode);
    }

    [Fact]
    public async Task An_issuer_or_subject_that_is_not_the_agent_is_refused()
    {
        var key = KeyFor("RS256");
        var wrongIssuer = AgentAssertionTokens.Claims("someone-else", AgentId, AgentAssertionTokens.Audience, Now, Now.AddMinutes(1), "jti-iss");
        var wrongSubject = AgentAssertionTokens.Claims(AgentId, "someone-else", AgentAssertionTokens.Audience, Now, Now.AddMinutes(1), "jti-sub");

        Assert.False((await VerifyAsync(AgentAssertionTokens.Sign(key, wrongIssuer), key)).Success);
        Assert.False((await VerifyAsync(AgentAssertionTokens.Sign(key, wrongSubject), key)).Success);
    }

    [Fact]
    public async Task A_kid_that_is_not_registered_for_the_agent_is_refused()
    {
        var key = KeyFor("RS256");
        var token = AgentAssertionTokens.Sign(key, ValidClaims(), kidOverride: "rotated-away");
        var result = await VerifyAsync(token, key);

        Assert.False(result.Success);
        Assert.Equal("invalid_agent_assertion", result.ReasonCode);
    }

    [Fact]
    public async Task A_token_with_the_wrong_token_type_is_refused()
    {
        var key = KeyFor("RS256");
        var result = await VerifyAsync(AgentAssertionTokens.Sign(key, ValidClaims(), typeOverride: "JWT"), key);

        Assert.False(result.Success);
        Assert.Equal("assertion_type_not_allowed", result.ReasonCode);
    }

    [Fact]
    public async Task A_payload_changed_after_signing_is_refused()
    {
        var key = KeyFor("RS256");
        var token = AgentAssertionTokens.Sign(key, ValidClaims());
        var parts = token.Split('.');
        var forgedClaims = AgentAssertionTokens.Claims(AgentId, AgentId, AgentAssertionTokens.Audience, Now, Now.AddHours(1), "jti-forged");
        var forgedPayload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(forgedClaims);
        var forged = parts[0] + "." + Convert.ToBase64String(forgedPayload).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + parts[2];

        var result = await VerifyAsync(forged, key);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task A_token_not_valid_until_beyond_the_clock_skew_is_refused()
    {
        var key = KeyFor("RS256");
        var claims = AgentAssertionTokens.Claims(AgentId, AgentId, AgentAssertionTokens.Audience, Now, Now.AddMinutes(2), "jti-nbf");
        claims["nbf"] = Now.AddMinutes(10).ToUnixTimeSeconds();
        var result = await VerifyAsync(AgentAssertionTokens.Sign(key, claims), key);

        Assert.False(result.Success);
        Assert.Equal("assertion_not_yet_valid", result.ReasonCode);
    }

    [Fact]
    public void Every_accepted_algorithm_is_pinned_and_none_and_HMAC_are_never_accepted()
    {
        Assert.Equal(new[] { "RS256", "PS256", "ES256" }, AgentAssertionVerifier.AllowedAlgorithms);
        Assert.DoesNotContain("none", AgentAssertionVerifier.AllowedAlgorithms, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(AgentAssertionVerifier.AllowedAlgorithms, a => a.StartsWith("HS", StringComparison.Ordinal));
    }

    [Fact]
    public void Routing_reads_the_issuer_and_type_without_trusting_the_signature()
    {
        var key = KeyFor("RS256");
        var token = AgentAssertionTokens.Sign(key, ValidClaims());

        Assert.True(AgentAssertionVerifier.TryReadRouting(token, out var routing));
        Assert.Equal(AgentId, routing.Issuer);
        Assert.Equal(key.Kid, routing.KeyId);
        Assert.Equal(AgentAssertionTokens.TokenType, routing.TokenType);
    }

    [Fact]
    public void A_bearer_that_is_not_an_assertion_is_not_routed_to_it()
    {
        // An Entra access token carries typ JWT and must stay on the existing Entra path.
        var key = KeyFor("RS256");
        var entraLike = AgentAssertionTokens.Sign(key, ValidClaims(), typeOverride: "JWT");

        Assert.False(AgentAssertionVerifier.IsAgentAssertion(entraLike));
        Assert.False(AgentAssertionVerifier.IsAgentAssertion("m365agt_not-a-jwt"));
    }

    [Theory]
    [InlineData("RS256", 2048, true)]
    [InlineData("PS256", 3072, true)]
    [InlineData("RS256", 1024, false)]
    [InlineData("ES256", 256, true)]
    public void Registration_accepts_public_keys_of_the_pinned_strength_only(string alg, int bits, bool accepted)
    {
        var key = alg == "ES256" ? AgentTestKey.CreateEc("k", ECCurve.NamedCurves.nistP256) : AgentTestKey.CreateRsa("k", alg, bits);
        var result = AgentAssertionKeyRegistration.Validate([new AgentAssertionKey("k", alg, key.PublicPem)]);

        Assert.Equal(accepted, result.Errors.Count == 0);
    }

    [Fact]
    public void Registration_refuses_a_private_key_even_when_it_imports()
    {
        var key = AgentTestKey.CreateRsa("k", "RS256");
        var privatePem = ((RSA)key.Private).ExportPkcs8PrivateKeyPem();
        var result = AgentAssertionKeyRegistration.Validate([new AgentAssertionKey("k", "RS256", privatePem)]);

        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Registration_refuses_an_ES256_key_that_is_not_P256()
    {
        var key = AgentTestKey.CreateEc("k", ECCurve.NamedCurves.nistP384);
        var result = AgentAssertionKeyRegistration.Validate([new AgentAssertionKey("k", "ES256", key.PublicPem)]);

        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Registration_refuses_an_algorithm_outside_the_pinned_set_and_a_mismatched_key_type()
    {
        var rsa = AgentTestKey.CreateRsa("k", "RS256");
        var ec = AgentTestKey.CreateEc("k", ECCurve.NamedCurves.nistP256);

        Assert.NotEmpty(AgentAssertionKeyRegistration.Validate([new AgentAssertionKey("k", "none", rsa.PublicPem)]).Errors);
        Assert.NotEmpty(AgentAssertionKeyRegistration.Validate([new AgentAssertionKey("k", "HS256", rsa.PublicPem)]).Errors);
        Assert.NotEmpty(AgentAssertionKeyRegistration.Validate([new AgentAssertionKey("k", "RS256", ec.PublicPem)]).Errors);
    }

    [Fact]
    public void Registration_refuses_more_than_four_keys_duplicate_ids_and_unsafe_ids()
    {
        var keys = Enumerable.Range(0, 5).Select(i => new AgentAssertionKey("k" + i, "RS256", AgentTestKey.CreateRsa("k", "RS256").PublicPem)).ToArray();
        var duplicate = new[]
        {
            new AgentAssertionKey("same", "RS256", AgentTestKey.CreateRsa("a", "RS256").PublicPem),
            new AgentAssertionKey("same", "RS256", AgentTestKey.CreateRsa("b", "RS256").PublicPem),
        };
        var unsafeId = new[] { new AgentAssertionKey("bad id/../x", "RS256", AgentTestKey.CreateRsa("c", "RS256").PublicPem) };

        Assert.NotEmpty(AgentAssertionKeyRegistration.Validate(keys).Errors);
        Assert.NotEmpty(AgentAssertionKeyRegistration.Validate(duplicate).Errors);
        Assert.NotEmpty(AgentAssertionKeyRegistration.Validate(unsafeId).Errors);
        Assert.NotEmpty(AgentAssertionKeyRegistration.Validate([]).Errors);
    }

    [Fact]
    public async Task A_replayed_assertion_is_refused_for_the_same_agent()
    {
        await using var fixture = await ReplayFixture.CreateAsync();
        await using var db = fixture.Open();

        Assert.True(await AgentAssertionReplayStore.TryRecordAsync(db, AgentId, "jti-once", Now.AddMinutes(2), Now, TimeSpan.FromSeconds(60), CancellationToken.None));
        Assert.False(await AgentAssertionReplayStore.TryRecordAsync(db, AgentId, "jti-once", Now.AddMinutes(2), Now, TimeSpan.FromSeconds(60), CancellationToken.None));
    }

    [Fact]
    public async Task The_same_jwt_id_for_a_different_agent_is_not_a_replay()
    {
        await using var fixture = await ReplayFixture.CreateAsync();
        await using var db = fixture.Open();

        Assert.True(await AgentAssertionReplayStore.TryRecordAsync(db, AgentId, "shared", Now.AddMinutes(2), Now, TimeSpan.FromSeconds(60), CancellationToken.None));
        Assert.True(await AgentAssertionReplayStore.TryRecordAsync(db, "agent-other", "shared", Now.AddMinutes(2), Now, TimeSpan.FromSeconds(60), CancellationToken.None));
    }

    [Fact]
    public async Task Replay_protection_survives_a_restart_of_the_gateway()
    {
        await using var fixture = await ReplayFixture.CreateAsync();
        await using (var before = fixture.Open())
        {
            Assert.True(await AgentAssertionReplayStore.TryRecordAsync(before, AgentId, "jti-restart", Now.AddMinutes(2), Now, TimeSpan.FromSeconds(60), CancellationToken.None));
        }

        // A new context over the same file is the gateway after a restart.
        await using var after = fixture.Open();
        Assert.False(await AgentAssertionReplayStore.TryRecordAsync(after, AgentId, "jti-restart", Now.AddMinutes(2), Now, TimeSpan.FromSeconds(60), CancellationToken.None));
    }

    [Fact]
    public async Task Replay_rows_are_pruned_only_after_the_clock_skew_window_has_passed()
    {
        await using var fixture = await ReplayFixture.CreateAsync();
        await using var db = fixture.Open();
        Assert.True(await AgentAssertionReplayStore.TryRecordAsync(db, AgentId, "jti-old", Now.AddMinutes(-10), Now.AddMinutes(-11), TimeSpan.FromSeconds(60), CancellationToken.None));
        Assert.True(await AgentAssertionReplayStore.TryRecordAsync(db, AgentId, "jti-recent", Now.AddSeconds(-30), Now.AddSeconds(-40), TimeSpan.FromSeconds(60), CancellationToken.None));

        Assert.True(await AgentAssertionReplayStore.TryRecordAsync(db, AgentId, "jti-now", Now.AddMinutes(2), Now, TimeSpan.FromSeconds(60), CancellationToken.None));

        var remaining = await db.AgentAssertionReplays.Select(r => r.ExpiresAt).ToArrayAsync();
        Assert.DoesNotContain(Now.AddMinutes(-10), remaining);
        Assert.Contains(Now.AddSeconds(-30), remaining);
    }

    [Fact]
    public async Task The_registry_update_trigger_watches_the_assertion_columns()
    {
        // A change to how an agent authenticates must bump the registry version, or cached decisions go stale (AGW-PERF-003).
        await using var fixture = await ReplayFixture.CreateAsync();
        await using var db = fixture.Open();
        var definition = await db.Database.SqlQueryRaw<string>(
            "SELECT sql AS Value FROM sqlite_master WHERE type = 'trigger' AND name = 'TR_Agents_RegistryVersion_Update'").SingleAsync();

        Assert.Contains("AuthMethod", definition, StringComparison.Ordinal);
        Assert.Contains("AssertionKeysJson", definition, StringComparison.Ordinal);
    }

    /// <summary>A file-backed SQLite database migrated with the real schema, so triggers and tables match production.</summary>
    private sealed class ReplayFixture : IAsyncDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"m365-assertion-{Guid.NewGuid():N}.db");
        private readonly DbContextOptions<GatewayDbContext> _options;

        private ReplayFixture()
        {
            _options = new DbContextOptionsBuilder<GatewayDbContext>()
                .UseSqlite($"Data Source={_path};Pooling=False;Foreign Keys=True;Default Timeout=30")
                .Options;
        }

        public static async Task<ReplayFixture> CreateAsync()
        {
            var fixture = new ReplayFixture();
            await using var db = fixture.Open();
            await db.Database.MigrateAsync();
            return fixture;
        }

        public GatewayDbContext Open() => new(_options);

        public ValueTask DisposeAsync()
        {
            foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            {
                if (File.Exists(file)) File.Delete(file);
            }
            return ValueTask.CompletedTask;
        }
    }
}
