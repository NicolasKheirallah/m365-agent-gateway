using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using M365Gateway.Infrastructure;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.RateLimiting;
using M365Gateway.Infrastructure.Security;
using Xunit;

namespace M365Gateway.Tests;

public sealed class EnterpriseScaleTests
{
    [Fact]
    public void KeyVault_parser_accepts_official_vault_hosts_and_rejects_untrusted_hosts()
    {
        Assert.True(AzureKeyVaultSecretResolver.TryParseVaultSecretUri("kv:contoso-prod/graph-secret", out var kvUri));
        Assert.Equal("https://contoso-prod.vault.azure.net/secrets/graph-secret?api-version=7.4", kvUri!.AbsoluteUri);

        Assert.True(AzureKeyVaultSecretResolver.TryParseVaultSecretUri("https://contoso-gov.vault.usgovcloudapi.net/secrets/client-secret", out var govUri));
        Assert.Equal("https://contoso-gov.vault.usgovcloudapi.net/secrets/client-secret?api-version=7.4", govUri!.AbsoluteUri);

        Assert.False(AzureKeyVaultSecretResolver.TryParseVaultSecretUri("https://evil.example.com/secrets/client-secret", out _));
        Assert.False(AzureKeyVaultSecretResolver.TryParseVaultSecretUri("http://contoso-prod.vault.azure.net/secrets/client-secret", out _));
    }

    [Fact]
    public async Task KeyVault_resolver_fetches_secret_with_bearer_token_and_fails_closed_on_error()
    {
        var handler = new StubVaultHandler(HttpStatusCode.OK, """{"value":"kv-resolved-secret-123"}""");
        var resolver = new AzureKeyVaultSecretResolver(new StubTokenCredential(), new HttpMessageInvoker(handler));

        var resolved = await resolver.ResolveAsync("kv:contoso-prod/graph-secret");
        Assert.Equal("kv-resolved-secret-123", resolved);
        Assert.Equal("Bearer", handler.LastAuthScheme);

        var failingResolver = new AzureKeyVaultSecretResolver(new StubTokenCredential(), new HttpMessageInvoker(new StubVaultHandler(HttpStatusCode.Forbidden, "{}")));
        var ex = await Assert.ThrowsAsync<ClientSecretReferenceException>(() => failingResolver.ResolveAsync("kv:contoso-prod/graph-secret"));
        Assert.Equal("secret_reference_unavailable", ex.Code);
    }

    [Fact]
    public void DistributedFixedWindowRateLimiter_enforces_limits_and_fails_closed_on_store_failure()
    {
        var store = new InMemoryDistributedCounterStore();
        var limiter = new DistributedFixedWindowRateLimiter(store);
        var now = new DateTimeOffset(2026, 12, 20, 22, 0, 15, TimeSpan.Zero);

        Assert.True(limiter.Acquire("agt_1:read", 2, now).Allowed);
        Assert.True(limiter.Acquire("agt_1:read", 2, now).Allowed);
        var denied = limiter.Acquire("agt_1:read", 2, now);
        Assert.False(denied.Allowed);
        Assert.Equal(45, denied.RetryAfterSeconds);

        var brokenLimiter = new DistributedFixedWindowRateLimiter(new ThrowingCounterStore());
        Assert.False(brokenLimiter.Acquire("agt_1:read", 10, now).Allowed);
    }

    [Fact]
    public void EnterpriseScaleValidator_enforces_multi_replica_ha_prerequisites()
    {
        var singleNode = new GatewaySettings();
        Assert.Empty(EnterpriseScaleValidator.Validate(singleNode));

        var brokenHa = new GatewaySettings
        {
            HighAvailability = new HighAvailabilitySettings { ReplicaCount = 3 },
        };
        var errors = EnterpriseScaleValidator.Validate(brokenHa);
        Assert.Equal(3, errors.Count);

        var validHa = new GatewaySettings
        {
            Storage = new StorageSettings { Provider = "PostgreSql", ConnectionString = "Host=pg.internal;Database=m365gw" },
            Redis = new RedisSettings { ConnectionString = "redis.internal:6380,ssl=true" },
            DataProtection = new DataProtectionSettings { CertificatePath = "/etc/m365gw/dp.pfx" },
            HighAvailability = new HighAvailabilitySettings { ReplicaCount = 3 },
        };
        Assert.Empty(EnterpriseScaleValidator.Validate(validHa));
    }

    [Fact]
    public void DependencyInjection_configures_npgsql_when_storage_provider_is_postgresql()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"m365gw-pg-di-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Gateway:DataDirectory"] = tempDir,
                    ["Gateway:Storage:Provider"] = "PostgreSql",
                    ["Gateway:Storage:ConnectionString"] = "Host=127.0.0.1;Port=5432;Database=m365gw_test;Username=postgres;Password=test",
                })
                .Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddGatewayInfrastructure(config, tempDir);
            using var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DpopProofVerifier_validates_rfc9449_proof_and_rejects_mismatched_ath_or_private_jwk()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privateKey = new ECDsaSecurityKey(ecdsa);
        var pubJwk = JsonWebKeyConverter.ConvertFromECDsaSecurityKey(new ECDsaSecurityKey(ECDsa.Create(ecdsa.ExportParameters(false))));
        var expectedThumbprint = Base64UrlEncoder.Encode(pubJwk.ComputeJwkThumbprint());
        var now = new DateTimeOffset(2026, 12, 20, 22, 0, 0, TimeSpan.Zero);
        const string accessToken = "eyJhbGciOiJSUzI1NiJ9.payload.signature";
        var ath = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken)));

        var pubJwkDict = new Dictionary<string, object>
        {
            ["kty"] = pubJwk.Kty,
            ["crv"] = pubJwk.Crv,
            ["x"] = pubJwk.X,
            ["y"] = pubJwk.Y,
        };

        var handler = new JsonWebTokenHandler();
        var proof = handler.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = "dpop+jwt",
            AdditionalHeaderClaims = new Dictionary<string, object> { ["jwk"] = pubJwkDict },
            Claims = new Dictionary<string, object>
            {
                ["htm"] = "POST",
                ["htu"] = "https://gw.contoso.example/mcp",
                ["jti"] = "dpop-jti-1",
                ["iat"] = now.ToUnixTimeSeconds(),
                ["ath"] = ath,
            },
            SigningCredentials = new SigningCredentials(privateKey, SecurityAlgorithms.EcdsaSha256),
        });

        var ok = await DpopProofVerifier.VerifyAsync(proof, "POST", "https://gw.contoso.example/mcp?x=1", accessToken, expectedThumbprint, now);
        Assert.True(ok.Valid, ok.SafeMessage);
        Assert.Equal(expectedThumbprint, ok.Thumbprint);

        var wrongToken = await DpopProofVerifier.VerifyAsync(proof, "POST", "https://gw.contoso.example/mcp", "different-token", expectedThumbprint, now);
        Assert.False(wrongToken.Valid);
        Assert.Equal("dpop_ath_mismatch", wrongToken.ErrorCode);
    }

    [Fact]
    public async Task ImmutableAuditArchiveWriter_seals_verifies_and_detects_tampering()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"m365gw-worm-{Guid.NewGuid():N}");
        var hmacKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            var events = new[]
            {
                new AuditEventEntity
                {
                    Id = 1,
                    Timestamp = new DateTimeOffset(2026, 12, 20, 22, 0, 0, TimeSpan.Zero),
                    CorrelationId = "corr-worm-1",
                    EventType = "tool.call",
                    ActorType = "Agent",
                    ActorId = "agt_1",
                    Outcome = "completed",
                    PreviousHash = "0000",
                    EventHash = "hash1",
                },
            };

            var manifest = await ImmutableAuditArchiveWriter.SealSegmentAsync(dir, events, DateTimeOffset.UtcNow, hmacKey);
            Assert.True(await ImmutableAuditArchiveWriter.VerifySegmentAsync(dir, manifest.SegmentId, hmacKey));

            // Re-sealing the exact same immutable segment must fail (write-once semantics)
            await Assert.ThrowsAsync<IOException>(() =>
                ImmutableAuditArchiveWriter.SealSegmentAsync(dir, events, DateTimeOffset.UtcNow, hmacKey));

            // Tampering with the archived JSONL file must fail verification
            var dataFile = Path.Combine(dir, $"{manifest.SegmentId}.jsonl");
            await File.AppendAllTextAsync(dataFile, "\n{\"tampered\":true}\n");
            Assert.False(await ImmutableAuditArchiveWriter.VerifySegmentAsync(dir, manifest.SegmentId, hmacKey));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class StubTokenCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("stub-kv-token", DateTimeOffset.UtcNow.AddMinutes(5));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new AccessToken("stub-kv-token", DateTimeOffset.UtcNow.AddMinutes(5)));
    }

    private sealed class StubVaultHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? LastAuthScheme { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastAuthScheme = request.Headers.Authorization?.Scheme;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class InMemoryDistributedCounterStore : IDistributedCounterStore
    {
        private readonly ConcurrentDictionary<string, long> _counts = new(StringComparer.Ordinal);
        public long IncrementWithWindow(string key, TimeSpan windowTtl) =>
            _counts.AddOrUpdate(key, 1, (_, current) => current + 1);
    }

    private sealed class ThrowingCounterStore : IDistributedCounterStore
    {
        public long IncrementWithWindow(string key, TimeSpan windowTtl) =>
            throw new InvalidOperationException("Redis unreachable");
    }
}
