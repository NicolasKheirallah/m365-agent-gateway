using System.Security.Cryptography;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class EntraTokenValidationTests : IDisposable
{
    private const string TenantA = "11111111-1111-1111-1111-111111111111";
    private const string TenantB = "22222222-2222-2222-2222-222222222222";
    private const string Client = "aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa";
    private const string Audience = "api://m365-gateway";

    private readonly TestSigningAuthority _authority = new();
    private readonly TestEntraConfigurationSource _configSource;
    private readonly EntraTokenValidator _validator;
    private static readonly string[] Tenants = [TenantA];
    private static readonly string[] Clients = [Client];

    public EntraTokenValidationTests()
    {
        _configSource = new TestEntraConfigurationSource(_authority);
        var settings = new GatewaySettings
        {
            Entra = new EntraSettings
            {
                AuthorityHost = "https://login.microsoftonline.com",
                GatewayAudience = Audience,
                ApiScope = "access_as_user",
                AllowedClientIds = [Client],
                ClockSkewSeconds = 60,
            },
        };
        _validator = new EntraTokenValidator(_configSource, Options.Create(settings), TimeProvider.System, NullLogger<EntraTokenValidator>.Instance);
    }

    private Task<EntraValidationResult> Validate(string token, bool requireAdmin = false) =>
        _validator.ValidateAsync(token, Tenants, Clients, requireAdmin, CancellationToken.None);

    [Fact]
    public async Task Valid_signed_user_token_is_accepted_and_identity_is_extracted_without_exposing_assertion()
    {
        var token = _authority.CreateToken(TenantA, Audience, Client);
        var result = await Validate(token);

        Assert.True(result.Success, result.ErrorCode);
        var validated = Assert.IsType<ValidatedEntraToken>(result.Token);
        Assert.Equal(TenantA, validated.TenantId);
        Assert.Equal("user-object-id-1", validated.ObjectId);
        Assert.Equal(Client, validated.ClientAppId);
        Assert.Contains("access_as_user", validated.Scopes);
        Assert.Equal(token, validated.RawToken);
        Assert.DoesNotContain(token, validated.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("user-object-id-1", validated.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Group_object_ids_are_read_from_the_validated_token_normalised_and_without_non_guid_values()
    {
        var token = _authority.CreateToken(TenantA, Audience, Client, extraClaims: new Dictionary<string, object>
        {
            ["groups"] = new[] { "AAAAAAAA-1111-4111-8111-AAAAAAAAAAAA", "11111111-2222-4333-8444-555555555555", "eng-team" },
        });

        var result = await Validate(token);

        Assert.True(result.Success, result.ErrorCode);
        Assert.Equal(
            new[] { "11111111-2222-4333-8444-555555555555", "aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa" },
            result.Token!.Groups!.OrderBy(g => g, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Token_without_a_groups_claim_leaves_groups_unknown()
    {
        var result = await Validate(_authority.CreateToken(TenantA, Audience, Client));

        Assert.True(result.Success, result.ErrorCode);
        Assert.Null(result.Token!.Groups);
    }

    [Fact]
    public async Task Groups_overage_leaves_groups_unknown_even_when_a_partial_groups_claim_is_present()
    {
        var token = _authority.CreateToken(TenantA, Audience, Client, extraClaims: new Dictionary<string, object>
        {
            ["groups"] = new[] { "11111111-2222-4333-8444-555555555555" },
            ["_claim_names"] = new Dictionary<string, string> { ["groups"] = "src1" },
            ["_claim_sources"] = new Dictionary<string, object>
            {
                ["src1"] = new Dictionary<string, string> { ["endpoint"] = "https://graph.microsoft.com/v1.0/users/user-object-id-1/getMemberObjects" },
            },
        });

        var result = await Validate(token);

        Assert.True(result.Success, result.ErrorCode);
        Assert.Null(result.Token!.Groups);
    }

    [Fact]
    public async Task Forged_token_signed_by_an_unknown_key_is_rejected()
    {
        using var attackerKey = RSA.Create(2048);
        var forged = _authority.CreateToken(TenantA, Audience, Client, signingKey: attackerKey);
        var result = await Validate(forged);
        Assert.False(result.Success);
        Assert.Equal("invalid_token", result.ErrorCode);
    }

    [Fact]
    public async Task V1_access_token_is_rejected_with_explicit_version_guidance_before_metadata_or_signature_checks()
    {
        var v1 = _authority.CreateToken(
            TenantA, Audience, Client, extraClaims: new Dictionary<string, object> { ["ver"] = "1.0" });
        var callsBefore = _configSource.Calls;
        var result = await Validate(v1);
        Assert.False(result.Success);
        Assert.Equal("token_version_unsupported", result.ErrorCode);
        Assert.Contains("v2.0", result.SafeMessage, StringComparison.Ordinal);
        Assert.Equal(callsBefore, _configSource.Calls);
    }

    [Fact]
    public async Task Configured_audience_alias_is_accepted_without_widening_to_unlisted_audiences()
    {
        const string primary = "aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa";
        const string alias = "api://m365-gateway-tests";
        var settings = new GatewaySettings
        {
            Entra = new EntraSettings
            {
                AuthorityHost = "https://login.microsoftonline.com",
                GatewayAudience = primary,
                GatewayAudienceAliases = [$" {alias} ", primary, "", "   "],
                ApiScope = "access_as_user",
                AllowedClientIds = [Client],
            },
        };
        var validator = new EntraTokenValidator(_configSource, Options.Create(settings), TimeProvider.System, NullLogger<EntraTokenValidator>.Instance);
        var primaryResult = await validator.ValidateAsync(
            _authority.CreateToken(TenantA, primary, Client), Tenants, Clients, false, CancellationToken.None);
        var aliasResult = await validator.ValidateAsync(
            _authority.CreateToken(TenantA, alias, Client), Tenants, Clients, false, CancellationToken.None);
        var unrelatedResult = await validator.ValidateAsync(
            _authority.CreateToken(TenantA, "api://different-api", Client), Tenants, Clients, false, CancellationToken.None);

        Assert.True(primaryResult.Success, primaryResult.ErrorCode);
        Assert.True(aliasResult.Success, aliasResult.ErrorCode);
        Assert.Equal("invalid_token", unrelatedResult.ErrorCode);
    }

    [Fact]
    public async Task Unknown_signing_key_triggers_one_metadata_refresh_but_known_key_bad_signature_does_not()
    {
        using var rolloverAuthority = new TestSigningAuthority();
        using var newSigner = RSA.Create(2048);
        var initial = rolloverAuthority.CreateConfiguration(TenantA);
        var refreshed = rolloverAuthority.CreateConfiguration(TenantA);
        refreshed.SigningKeys.Add(new RsaSecurityKey(newSigner) { KeyId = "test-signing-key-2" });
        var source = new RolloverConfigurationSource(initial, refreshed);
        var settings = new GatewaySettings
        {
            Entra = new EntraSettings
            {
                AuthorityHost = "https://login.microsoftonline.com",
                GatewayAudience = Audience,
                ApiScope = "access_as_user",
                AllowedClientIds = [Client],
            },
        };
        var validator = new EntraTokenValidator(source, Options.Create(settings), TimeProvider.System, NullLogger<EntraTokenValidator>.Instance);
        using var attackerKey = RSA.Create(2048);
        var badSignature = rolloverAuthority.CreateToken(TenantA, Audience, Client, signingKey: attackerKey);

        var rejected = await validator.ValidateAsync(badSignature, Tenants, Clients, false, CancellationToken.None);
        Assert.Equal("invalid_token", rejected.ErrorCode);
        Assert.Equal(0, source.Refreshes);

        var rolled = rolloverAuthority.CreateToken(
            TenantA, Audience, Client, signingKey: newSigner, keyId: "test-signing-key-2");
        var accepted = await validator.ValidateAsync(rolled, Tenants, Clients, false, CancellationToken.None);
        Assert.True(accepted.Success, accepted.ErrorCode);
        Assert.Equal(1, source.Refreshes);
        Assert.Equal(rolled, accepted.Token!.RawToken);

        source.FailRefreshAtCount = 2;
        using var unavailableKey = RSA.Create(2048);
        var duringOutage = rolloverAuthority.CreateToken(
            TenantA, Audience, Client, signingKey: unavailableKey, keyId: "test-signing-key-during-outage");
        var outage = await validator.ValidateAsync(duringOutage, Tenants, Clients, false, CancellationToken.None);
        Assert.Equal("configuration_unavailable", outage.ErrorCode);
        Assert.Equal(2, source.Refreshes);
    }

    [Fact]
    public async Task Real_configuration_manager_fetches_rotated_jwks_on_unknown_key_and_not_for_known_key_bad_signature()
    {
        using var keyA = RSA.Create(2048);
        using var keyB = RSA.Create(2048);
        using var attacker = RSA.Create(2048);
        using var signing = new TestSigningAuthority();
        var clock = new AdjustableTimeProvider();
        const string kidA = "rollover-key-a";
        const string kidB = "rollover-key-b";
        await using var server = new TestJwksServer(TenantA, Jwks((kidA, keyA)));
        var settings = new GatewaySettings
        {
            Entra = new EntraSettings
            {
                AuthorityHost = server.BaseUrl,
                GatewayAudience = Audience,
                ApiScope = "access_as_user",
                AllowedClientIds = [Client],
            },
        };
        var validator = new EntraTokenValidator(
            new EntraConfigurationSource(Options.Create(settings), clock),
            Options.Create(settings),
            TimeProvider.System,
            NullLogger<EntraTokenValidator>.Instance);
        var oldToken = signing.CreateToken(TenantA, Audience, Client, signingKey: keyA, keyId: kidA, authority: server.BaseUrl);
        var initial = await validator.ValidateAsync(oldToken, Tenants, Clients, false, CancellationToken.None);
        Assert.True(initial.Success, initial.ErrorCode);
        Assert.True(server.JwksFetches >= 1);

        server.ReplaceJwks(Jwks((kidA, keyA), (kidB, keyB)));
        var newToken = signing.CreateToken(TenantA, Audience, Client, signingKey: keyB, keyId: kidB, authority: server.BaseUrl);
        var rolled = await validator.ValidateAsync(newToken, Tenants, Clients, false, CancellationToken.None);
        Assert.True(rolled.Success, rolled.ErrorCode);
        var afterRollover = server.JwksFetches;
        Assert.True(afterRollover > 1, "Unknown key did not force a metadata/JWKS refresh.");

        var forged = signing.CreateToken(TenantA, Audience, Client, signingKey: attacker, keyId: kidA, authority: server.BaseUrl);
        var rejected = await validator.ValidateAsync(forged, Tenants, Clients, false, CancellationToken.None);
        Assert.Equal("invalid_token", rejected.ErrorCode);
        Assert.Equal(afterRollover, server.JwksFetches);

        var unknownKidSpray = signing.CreateToken(
            TenantA, Audience, Client, signingKey: attacker, keyId: "unknown-kid-spray", authority: server.BaseUrl);
        var sprayed = await validator.ValidateAsync(unknownKidSpray, Tenants, Clients, false, CancellationToken.None);
        Assert.Equal("invalid_token", sprayed.ErrorCode);
        Assert.Equal(afterRollover, server.JwksFetches);

        clock.Advance(TimeSpan.FromSeconds(31));
        var afterCooldownToken = signing.CreateToken(
            TenantA, Audience, Client, signingKey: attacker, keyId: "unknown-kid-after-cooldown", authority: server.BaseUrl);
        var afterCooldown = await validator.ValidateAsync(
            afterCooldownToken, Tenants, Clients, false, CancellationToken.None);
        Assert.Equal("invalid_token", afterCooldown.ErrorCode);
        Assert.Equal(afterRollover + 1, server.JwksFetches);
    }

    [Fact]
    public async Task Concurrent_unknown_keys_allow_one_rollover_fetch_and_only_real_new_key_succeeds()
    {
        using var keyA = RSA.Create(2048);
        using var keyB = RSA.Create(2048);
        using var attacker = RSA.Create(2048);
        using var signing = new TestSigningAuthority();
        const string kidA = "concurrent-key-a";
        const string kidB = "concurrent-key-b";
        await using var server = new TestJwksServer(TenantA, Jwks((kidA, keyA)));
        var settings = new GatewaySettings
        {
            Entra = new EntraSettings
            {
                AuthorityHost = server.BaseUrl,
                GatewayAudience = Audience,
                ApiScope = "access_as_user",
                AllowedClientIds = [Client],
            },
        };
        var validator = new EntraTokenValidator(
            new EntraConfigurationSource(Options.Create(settings)),
            Options.Create(settings),
            TimeProvider.System,
            NullLogger<EntraTokenValidator>.Instance);
        var initial = await validator.ValidateAsync(
            signing.CreateToken(TenantA, Audience, Client, signingKey: keyA, keyId: kidA, authority: server.BaseUrl),
            Tenants, Clients, false, CancellationToken.None);
        Assert.True(initial.Success, initial.ErrorCode);
        var beforeRotation = server.JwksFetches;
        server.ReplaceJwks(Jwks((kidA, keyA), (kidB, keyB)));

        var valid = signing.CreateToken(TenantA, Audience, Client, signingKey: keyB, keyId: kidB, authority: server.BaseUrl);
        var tasks = Enumerable.Range(0, 15)
            .Select(index =>
            {
                var unknown = signing.CreateToken(
                    TenantA, Audience, Client, signingKey: attacker, keyId: $"concurrent-unknown-{index}", authority: server.BaseUrl);
                return validator.ValidateAsync(unknown, Tenants, Clients, false, CancellationToken.None);
            })
            .Append(validator.ValidateAsync(valid, Tenants, Clients, false, CancellationToken.None))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.Single(results, result => result.Success);
        Assert.All(results[..^1], result => Assert.Equal("invalid_token", result.ErrorCode));
        Assert.Equal(beforeRotation + 1, server.JwksFetches);
    }

    [Fact]
    public async Task Caller_cancellation_propagates_while_rollover_metadata_refresh_is_in_flight()
    {
        using var attacker = RSA.Create(2048);
        var source = new BlockingRefreshConfigurationSource(_authority.CreateConfiguration(TenantA));
        var settings = new GatewaySettings
        {
            Entra = new EntraSettings
            {
                AuthorityHost = "https://login.microsoftonline.com",
                GatewayAudience = Audience,
                ApiScope = "access_as_user",
                AllowedClientIds = [Client],
            },
        };
        var validator = new EntraTokenValidator(source, Options.Create(settings), TimeProvider.System, NullLogger<EntraTokenValidator>.Instance);
        var unknown = _authority.CreateToken(
            TenantA, Audience, Client, signingKey: attacker, keyId: "key-during-blocked-refresh");
        using var cancellation = new CancellationTokenSource();
        var pending = validator.ValidateAsync(unknown, Tenants, Clients, false, cancellation.Token);
        await source.RefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, source.Refreshes);
    }

    private static string Jwks(params (string Kid, RSA Key)[] keys) => JsonSerializer.Serialize(new
    {
        keys = keys.Select(pair =>
        {
            var parameters = pair.Key.ExportParameters(false);
            return new
            {
                kty = "RSA",
                use = "sig",
                kid = pair.Kid,
                alg = "RS256",
                n = Base64UrlEncoder.Encode(parameters.Modulus),
                e = Base64UrlEncoder.Encode(parameters.Exponent),
            };
        }),
    });

    private sealed class AdjustableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }

    private sealed class TestJwksServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cancel = new();
        private readonly Task _loop;
        private readonly string _tenantId;
        private volatile string _jwks;
        private int _jwksFetches;

        public TestJwksServer(string tenantId, string jwks)
        {
            _tenantId = tenantId;
            _jwks = jwks;
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            BaseUrl = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _loop = ServeAsync();
        }

        public string BaseUrl { get; }
        public int JwksFetches => Volatile.Read(ref _jwksFetches);
        public void ReplaceJwks(string jwks) => _jwks = jwks;

        private async Task ServeAsync()
        {
            while (!_cancel.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().WaitAsync(_cancel.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
                string path = context.Request.Url!.AbsolutePath;
                string body;
                if (path.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
                {
                    body = JsonSerializer.Serialize(new
                    {
                        issuer = $"{BaseUrl}/{_tenantId}/v2.0",
                        jwks_uri = $"{BaseUrl}/keys",
                        authorization_endpoint = $"{BaseUrl}/authorize",
                        token_endpoint = $"{BaseUrl}/token",
                    });
                }
                else if (path == "/keys")
                {
                    Interlocked.Increment(ref _jwksFetches);
                    body = _jwks;
                }
                else
                {
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                    continue;
                }
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes, _cancel.Token);
                context.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cancel.Cancel();
            _listener.Close();
            try
            {
                await _loop;
            }
            catch (OperationCanceledException)
            {
            }
            _cancel.Dispose();
        }
    }

    [Fact]
    public async Task Tampered_token_payload_is_rejected()
    {
        var token = _authority.CreateToken(TenantA, Audience, Client);
        var parts = token.Split('.');
        var last = parts[1][^1] == 'A' ? 'B' : 'A';
        var tampered = $"{parts[0]}.{parts[1][..^1]}{last}.{parts[2]}";
        var result = await Validate(tampered);
        Assert.False(result.Success);
        Assert.Equal("invalid_token", result.ErrorCode);
    }

    [Fact]
    public async Task Unsigned_and_symmetric_algorithm_tokens_are_rejected()
    {
        var unsigned = TestSigningAuthority.CreateUnsignedToken(TenantA, Audience, Client);
        var unsignedResult = await Validate(unsigned);
        Assert.False(unsignedResult.Success);
        Assert.Equal("invalid_token", unsignedResult.ErrorCode);

        var hmac = _authority.CreateToken(TenantA, Audience, Client, algorithm: "HS256");
        var hmacResult = await Validate(hmac);
        Assert.False(hmacResult.Success);
        Assert.Equal("invalid_token", hmacResult.ErrorCode);
    }

    [Fact]
    public async Task Invalid_audience_and_issuer_are_rejected()
    {
        var wrongAudience = await Validate(_authority.CreateToken(TenantA, "api://some-other-api", Client));
        Assert.False(wrongAudience.Success);
        Assert.Equal("invalid_token", wrongAudience.ErrorCode);

        var wrongIssuer = await Validate(_authority.CreateToken(TenantA, Audience, Client, issuer: $"https://login.microsoftonline.com/{TenantA}/v2.0/"));
        Assert.False(wrongIssuer.Success);
        Assert.Equal("invalid_token", wrongIssuer.ErrorCode);

        var evilAuthority = await Validate(_authority.CreateToken(TenantA, Audience, Client, issuer: $"https://evil.example/{TenantA}/v2.0"));
        Assert.False(evilAuthority.Success);
        Assert.Equal("invalid_token", evilAuthority.ErrorCode);
    }

    [Fact]
    public async Task Expired_and_not_yet_valid_tokens_are_rejected_even_with_small_clock_skew()
    {
        var expired = await Validate(_authority.CreateToken(TenantA, Audience, Client, notBefore: DateTimeOffset.UtcNow.AddHours(-3), expires: DateTimeOffset.UtcNow.AddMinutes(-5)));
        Assert.False(expired.Success);
        Assert.Equal("invalid_token", expired.ErrorCode);

        var future = await Validate(_authority.CreateToken(TenantA, Audience, Client, notBefore: DateTimeOffset.UtcNow.AddMinutes(10), expires: DateTimeOffset.UtcNow.AddHours(2)));
        Assert.False(future.Success);
        Assert.Equal("invalid_token", future.ErrorCode);

        var twoMinutesExpired = await Validate(_authority.CreateToken(TenantA, Audience, Client, notBefore: DateTimeOffset.UtcNow.AddHours(-1), expires: DateTimeOffset.UtcNow.AddMinutes(-2)));
        Assert.False(twoMinutesExpired.Success);
    }

    [Fact]
    public async Task Tenant_not_registered_with_gateway_is_rejected_before_metadata_is_fetched()
    {
        var token = _authority.CreateToken(TenantB, Audience, Client);
        var result = await Validate(token);
        Assert.False(result.Success);
        Assert.Equal("tenant_not_allowed", result.ErrorCode);
        Assert.Equal(0, _configSource.Calls);
    }

    [Fact]
    public async Task Non_guid_tenant_claim_is_rejected()
    {
        var token = _authority.CreateToken(TenantA, Audience, Client, tenantOverride: "common");
        var result = await Validate(token);
        Assert.False(result.Success);
        Assert.Equal("tenant_not_allowed", result.ErrorCode);
    }

    [Fact]
    public async Task Wrong_client_wrong_scope_missing_subject_and_algorithm_none_are_rejected()
    {
        var wrongClient = await Validate(_authority.CreateToken(TenantA, Audience, "bbbbbbbb-2222-4222-8222-bbbbbbbbbbbb"));
        Assert.False(wrongClient.Success);
        Assert.Equal("client_not_allowed", wrongClient.ErrorCode);

        var wrongScope = await Validate(_authority.CreateToken(TenantA, Audience, Client, scope: "SomeOtherScope"));
        Assert.False(wrongScope.Success);
        Assert.Equal("scope_not_granted", wrongScope.ErrorCode);

        var noSubject = await Validate(_authority.CreateToken(TenantA, Audience, Client, objectId: null, extraClaims: new Dictionary<string, object> { ["sub"] = "" }));
        Assert.False(noSubject.Success);
        Assert.Equal("invalid_token", noSubject.ErrorCode);

        var garbage = await Validate("not-a-jwt-at-all");
        Assert.False(garbage.Success);
        Assert.Equal("invalid_token", garbage.ErrorCode);
    }

    [Fact]
    public async Task Administrator_role_is_required_when_requested()
    {
        var plain = _authority.CreateToken(TenantA, Audience, Client);
        var denied = await Validate(plain, requireAdmin: true);
        Assert.False(denied.Success);
        Assert.Equal("administrator_role_required", denied.ErrorCode);

        var admin = _authority.CreateToken(TenantA, Audience, Client, roles: ["Gateway.Administrator"]);
        var allowed = await Validate(admin, requireAdmin: true);
        Assert.True(allowed.Success, allowed.ErrorCode);
        Assert.Contains("Gateway.Administrator", allowed.Token!.Roles);
    }

    [Fact]
    public async Task Configuration_failure_and_missing_validation_configuration_fail_closed()
    {
        _configSource.Fail = true;
        var metadataFailure = await Validate(_authority.CreateToken(TenantA, Audience, Client));
        Assert.False(metadataFailure.Success);
        Assert.Equal("configuration_unavailable", metadataFailure.ErrorCode);

        var missingConfigValidator = new EntraTokenValidator(
            _configSource,
            Options.Create(new GatewaySettings()),
            TimeProvider.System,
            NullLogger<EntraTokenValidator>.Instance);
        var missing = await missingConfigValidator.ValidateAsync(_authority.CreateToken(TenantA, Audience, Client), Tenants, Clients, false, CancellationToken.None);
        Assert.False(missing.Success);
        Assert.Equal("token_validation_not_configured", missing.ErrorCode);
    }

    public void Dispose() => _authority.Dispose();

    private sealed class RolloverConfigurationSource(
        OpenIdConnectConfiguration initial,
        OpenIdConnectConfiguration refreshed) : IEntraConfigurationSource
    {
        public int Refreshes { get; private set; }
        public int? FailRefreshAtCount { get; set; }

        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(string tenantId, CancellationToken cancellationToken)
        {
            if (FailRefreshAtCount.HasValue && Refreshes >= FailRefreshAtCount.Value)
                throw new InvalidOperationException("Metadata unavailable during rollover.");
            return Task.FromResult(Refreshes > 0 ? refreshed : initial);
        }

        public void RequestRefresh(string tenantId) => Refreshes++;
    }

    private sealed class BlockingRefreshConfigurationSource(OpenIdConnectConfiguration initial) : IEntraConfigurationSource
    {
        private bool _refreshRequested;
        public TaskCompletionSource RefreshStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Refreshes { get; private set; }

        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(string tenantId, CancellationToken cancellationToken)
        {
            if (!_refreshRequested) return initial;
            RefreshStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return initial;
        }

        public void RequestRefresh(string tenantId)
        {
            Refreshes++;
            _refreshRequested = true;
        }
    }
}
