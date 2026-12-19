using System.Security.Cryptography;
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
    public async Task Forged_token_signed_by_an_unknown_key_is_rejected()
    {
        using var attackerKey = RSA.Create(2048);
        var forged = _authority.CreateToken(TenantA, Audience, Client, signingKey: attackerKey);
        var result = await Validate(forged);
        Assert.False(result.Success);
        Assert.Equal("invalid_token", result.ErrorCode);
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

        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(Refreshes > 0 ? refreshed : initial);

        public void RequestRefresh(string tenantId) => Refreshes++;
    }
}
