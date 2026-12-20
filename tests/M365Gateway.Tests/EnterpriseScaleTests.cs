using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Azure.Core;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.RateLimiting;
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
