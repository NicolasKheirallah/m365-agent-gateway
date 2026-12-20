using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Startup configuration validation. Each rule has its own test. Every test starts from a valid
/// baseline, so the rule under test is the only thing that can produce the single expected error.
/// </summary>
[Trait("Category", "Security")]
public sealed class GatewayConfigurationValidatorTests
{
    private const string AdminTenant = "11111111-1111-4111-8111-111111111111";
    private const string PublicHost = "gateway.contoso.example";
    private const string SyntheticAdminKey = "m365adm_" + "0123456789abcdef0123456789abcdef";

    private static GatewaySettings Baseline() => new()
    {
        DeploymentMode = "SingleNode",
        PublicBaseUrl = $"https://{PublicHost}",
        Admin = new AdminSettings { AllowBootstrapKey = false, AdministratorRole = "Gateway.Administrator" },
        AgentKeys = new AgentKeyPolicySettings { MaxAgeDays = 90 },
        DataProtection = new DataProtectionSettings { CertificatePath = "/run/keyring/keyring.pfx" },
        Entra = new EntraSettings { AdminTenantIds = [AdminTenant], GatewayAudience = "api://m365-gateway" },
    };

    private static IReadOnlyList<string> Validate(
        Action<GatewaySettings>? change = null,
        string environment = "Development",
        string? allowedHosts = PublicHost)
    {
        var settings = Baseline();
        change?.Invoke(settings);
        return GatewayConfigurationValidator.Validate(settings, new TestHostEnvironment(environment), allowedHosts);
    }

    private static void AssertSingleError(IReadOnlyList<string> errors, string setting)
    {
        var error = Assert.Single(errors);
        Assert.Contains(setting, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_production_configuration_has_no_errors()
    {
        Assert.Empty(Validate(environment: "Production"));
    }

    [Fact]
    public void Development_defaults_are_accepted()
    {
        var errors = Validate(s =>
        {
            s.DeploymentMode = "LocalDeveloper";
            s.PublicBaseUrl = "http://localhost:5080";
            s.Admin.AllowBootstrapKey = true;
            s.Admin.BootstrapKey = SyntheticAdminKey;
            s.Entra.AdminTenantIds = [];
            s.DataProtection.CertificatePath = null;
            s.AgentKeys.MaxAgeDays = 0;
        }, environment: "Development", allowedHosts: null);
        Assert.Empty(errors);
    }

    [Fact]
    public void Every_configuration_error_is_reported_in_one_pass()
    {
        var errors = Validate(s =>
        {
            s.DeploymentMode = "LocalDeveloper";
            s.PublicBaseUrl = "http://gateway.contoso.example";
            s.Entra.AdminTenantIds = [];
            s.DataProtection.CertificatePath = null;
            s.AgentKeys.MaxAgeDays = 0;
        }, environment: "Production", allowedHosts: "*");

        Assert.Equal(6, errors.Count);
        Assert.Contains(errors, e => e.Contains("AllowedHosts", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Gateway:DeploymentMode", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Gateway:PublicBaseUrl", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Gateway__Entra__AdminTenantIds__0", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Gateway__DataProtection__CertificatePath", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Gateway__AgentKeys__MaxAgeDays", StringComparison.Ordinal));
    }

    [Fact]
    public void Entra_authority_must_be_an_https_url()
    {
        AssertSingleError(Validate(s => s.Entra.AuthorityHost = "http://login.microsoftonline.com"), "Gateway:Entra:AuthorityHost");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    public void On_behalf_of_partition_bound_must_be_in_range(int value)
    {
        AssertSingleError(Validate(s => s.Entra.OboMaxPartitions = value), "Gateway:Entra:OboMaxPartitions");
    }

    [Theory]
    [InlineData("")]
    [InlineData("*")]
    [InlineData("localhost;*")]
    public void Production_allowed_hosts_must_be_exact_names(string allowedHosts)
    {
        AssertSingleError(Validate(environment: "Production", allowedHosts: allowedHosts), "AllowedHosts");
    }

    [Fact]
    public void Agent_key_lifetime_must_stay_within_the_supported_range()
    {
        AssertSingleError(Validate(s => s.AgentKeys.MaxAgeDays = 3651), "Gateway:AgentKeys:MaxAgeDays");
    }

    [Fact]
    public void Production_requires_a_pinned_administrator_tenant()
    {
        AssertSingleError(Validate(s => s.Entra.AdminTenantIds = [], environment: "Production"), "Gateway__Entra__AdminTenantIds__0");
    }

    [Fact]
    public void Production_requires_an_encrypted_key_ring_certificate()
    {
        AssertSingleError(Validate(s => s.DataProtection.CertificatePath = null, environment: "Production"), "Gateway__DataProtection__CertificatePath");
    }

    [Fact]
    public void Production_requires_agent_key_expiry()
    {
        AssertSingleError(Validate(s => s.AgentKeys.MaxAgeDays = 0, environment: "Production"), "Gateway__AgentKeys__MaxAgeDays");
    }

    [Fact]
    public void Agent_source_restrictions_must_be_ip_addresses_or_prefixes()
    {
        AssertSingleError(Validate(s => s.AgentKeys.AllowedSourceCidrs = ["not-an-address"]), "Gateway:AgentKeys:AllowedSourceCidrs");
    }

    [Fact]
    public void Concurrency_limit_must_stay_within_range()
    {
        AssertSingleError(Validate(s => s.Concurrency.MaxInFlightPerAgent = 1001), "Gateway:Concurrency:MaxInFlightPerAgent");
    }

    [Fact]
    public void Pre_authentication_rate_limit_must_stay_within_range()
    {
        AssertSingleError(Validate(s => s.Http.PreAuthRequestsPerMinute = 100001), "Gateway:Http:PreAuthRequestsPerMinute");
    }

    [Fact]
    public void Pending_approval_limit_must_stay_within_range()
    {
        AssertSingleError(Validate(s => s.Approvals.MaxPendingPerUser = 0), "Gateway:Approvals:MaxPendingPerUser");
    }

    [Fact]
    public void Delegated_user_allowlist_must_contain_only_guids()
    {
        AssertSingleError(Validate(s => s.DelegatedOAuth.AllowedUserObjectIds = ["not-a-guid"]), "Gateway:DelegatedOAuth:AllowedUserObjectIds");
    }

    [Fact]
    public void Recipient_domain_allowlist_must_contain_exact_domains()
    {
        AssertSingleError(Validate(s => s.Email.AllowedRecipientDomains = ["contoso.com/path"]), "Gateway:Email:AllowedRecipientDomains");
    }

    [Fact]
    public void Administrator_role_must_not_reuse_another_gateway_role()
    {
        AssertSingleError(Validate(s => s.Admin.AdministratorRole = "Gateway.Agent"), "Gateway:Admin:AdministratorRole");
    }

    [Fact]
    public void Protected_resource_metadata_requires_a_canonical_https_origin()
    {
        AssertSingleError(Validate(s =>
        {
            s.McpOAuthMetadata.Enabled = true;
            s.PublicBaseUrl = "http://gateway.example.test";
        }), "Gateway:McpOAuthMetadata");
    }

    [Fact]
    public void Bootstrap_key_must_be_well_formed_and_is_never_echoed()
    {
        const string malformed = "m365adm_short";
        var error = Assert.Single(Validate(s =>
        {
            s.Admin.AllowBootstrapKey = true;
            s.Admin.BootstrapKey = malformed;
        }));
        Assert.Contains("Gateway:Admin:BootstrapKey", error, StringComparison.Ordinal);
        Assert.DoesNotContain(malformed, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public void Bootstrap_key_requires_the_explicit_enable_flag(string environment)
    {
        AssertSingleError(Validate(s => s.Admin.BootstrapKey = SyntheticAdminKey, environment: environment), "Gateway:Admin:AllowBootstrapKey");
    }

    [Fact]
    public void Production_accepts_an_explicitly_enabled_bootstrap_key()
    {
        Assert.Empty(Validate(s =>
        {
            s.Admin.AllowBootstrapKey = true;
            s.Admin.BootstrapKey = SyntheticAdminKey;
        }, environment: "Production"));
    }

    [Fact]
    public void Production_public_base_url_must_be_https()
    {
        AssertSingleError(Validate(s => s.PublicBaseUrl = "http://gateway.contoso.example", environment: "Production"), "Gateway:PublicBaseUrl");
    }

    [Theory]
    [InlineData("LocalDeveloper")]
    [InlineData("Demo")]
    public void Production_refuses_demo_deployment_modes(string mode)
    {
        AssertSingleError(Validate(s => s.DeploymentMode = mode, environment: "Production"), "Gateway:DeploymentMode");
    }

    [Fact]
    public void Production_delegated_callback_must_be_https_when_enabled()
    {
        AssertSingleError(Validate(s =>
        {
            s.DelegatedOAuth.Enabled = true;
            s.DelegatedOAuth.RedirectUri = "http://127.0.0.1:5080/oauth/delegated/callback";
        }, environment: "Production"), "Gateway:DelegatedOAuth:RedirectUri");
    }

    [Theory]
    [InlineData("Opaa")]
    [InlineData("")]
    public void Policy_engine_must_be_builtin_or_opa(string engine)
    {
        AssertSingleError(Validate(s => s.Policy.Engine = engine), "Gateway:Policy:Engine");
    }

    [Fact]
    public void Delegated_oauth_timing_must_be_within_bounds_when_enabled()
    {
        AssertSingleError(Validate(s =>
        {
            s.DelegatedOAuth.Enabled = true;
            s.DelegatedOAuth.RedirectUri = "http://localhost:5080/oauth/delegated/callback";
            s.DelegatedOAuth.SessionTtlMinutes = 4;
        }), "Gateway:DelegatedOAuth:SessionTtlMinutes");
    }

    [Fact]
    public void Delegated_authorization_request_ttl_must_be_within_bounds_when_enabled()
    {
        AssertSingleError(Validate(s =>
        {
            s.DelegatedOAuth.Enabled = true;
            s.DelegatedOAuth.RedirectUri = "http://localhost:5080/oauth/delegated/callback";
            s.DelegatedOAuth.AuthorizationRequestTtlMinutes = 31;
        }), "Gateway:DelegatedOAuth:AuthorizationRequestTtlMinutes");
    }

    private const string WebhookSecret = "approval-webhook-test-secret-0123456789";

    private static void EnableWebhook(GatewaySettings s, string url = "https://hooks.example.test/gateway")
    {
        s.ApprovalWebhook.Enabled = true;
        s.ApprovalWebhook.Url = url;
        s.ApprovalWebhook.Secret = WebhookSecret;
    }

    [Fact]
    [Trait("Category", "Security")]
    public void Approval_webhook_disabled_by_default_ignores_its_other_settings()
    {
        Assert.Empty(Validate(s => s.ApprovalWebhook.Url = "http://not-checked.example.test"));
    }

    [Fact]
    [Trait("Category", "Security")]
    public void Approval_webhook_enabled_with_a_complete_configuration_has_no_errors()
    {
        Assert.Empty(Validate(s => EnableWebhook(s)));
        Assert.Empty(Validate(s => { EnableWebhook(s); s.ApprovalWebhook.Format = "teamsWorkflow"; }));
        Assert.Empty(Validate(s => { EnableWebhook(s, "https://127.0.0.1:8443/hook"); s.ApprovalWebhook.AllowPrivateAddresses = true; }));
    }

    [Theory]
    [Trait("Category", "Security")]
    [InlineData("http://hooks.example.test/gateway")]
    [InlineData("https://user-marker:password-marker@hooks.example.test/gateway")]
    [InlineData("https://hooks.example.test/gateway#fragment-marker")]
    [InlineData("https://localhost/gateway")]
    [InlineData("https://127.0.0.1/gateway")]
    [InlineData("https://10.0.0.5/gateway")]
    [InlineData("https://169.254.169.254/latest")]
    [InlineData("https://[::1]/gateway")]
    [InlineData("not a url")]
    public void Approval_webhook_url_must_be_public_https_without_credentials_or_fragment(string url)
    {
        var errors = Validate(s => EnableWebhook(s, url));
        AssertSingleError(errors, "Gateway:ApprovalWebhook:Url");
        Assert.DoesNotContain(errors, e => e.Contains("marker", StringComparison.Ordinal) || e.Contains(url, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Security")]
    public void Approval_webhook_private_destinations_need_explicit_permission()
    {
        Assert.Empty(Validate(s => { EnableWebhook(s, "https://10.0.0.5/gateway"); s.ApprovalWebhook.AllowPrivateAddresses = true; }));
        Assert.Empty(Validate(s => { EnableWebhook(s, "https://localhost:8443/gateway"); s.ApprovalWebhook.AllowPrivateAddresses = true; }));
    }

    [Theory]
    [Trait("Category", "Security")]
    [InlineData(null)]
    [InlineData("short-secret")]
    public void Approval_webhook_secret_is_required_and_at_least_32_characters(string? secret)
    {
        var errors = Validate(s => { EnableWebhook(s); s.ApprovalWebhook.Secret = secret; });
        AssertSingleError(errors, "Gateway:ApprovalWebhook:Secret");
        Assert.DoesNotContain(errors, e => secret is not null && e.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Security")]
    public void Approval_webhook_format_must_be_generic_or_teams_workflow()
    {
        AssertSingleError(Validate(s => { EnableWebhook(s); s.ApprovalWebhook.Format = "messagecard"; }), "Gateway:ApprovalWebhook:Format");
    }

    [Theory]
    [Trait("Category", "Security")]
    [InlineData("TimeoutSeconds", 0)]
    [InlineData("TimeoutSeconds", 31)]
    [InlineData("MaxAttempts", 0)]
    [InlineData("MaxAttempts", 6)]
    [InlineData("QueueCapacity", 0)]
    [InlineData("QueueCapacity", 10001)]
    public void Approval_webhook_delivery_bounds_are_enforced(string property, int value)
    {
        var errors = Validate(s =>
        {
            EnableWebhook(s);
            switch (property)
            {
                case "TimeoutSeconds": s.ApprovalWebhook.TimeoutSeconds = value; break;
                case "MaxAttempts": s.ApprovalWebhook.MaxAttempts = value; break;
                case "QueueCapacity": s.ApprovalWebhook.QueueCapacity = value; break;
            }
        });
        AssertSingleError(errors, "Gateway:ApprovalWebhook:" + property);
    }

    [Fact]
    public void Escalation_requires_an_enabled_webhook_and_an_interval_within_one_week()
    {
        Assert.Contains(
            Validate(s => s.ApprovalWebhook.EscalateAfterMinutes = 10),
            error => error.Contains("EscalateAfterMinutes", StringComparison.Ordinal));
        Assert.Empty(Validate(s => { EnableWebhook(s); s.ApprovalWebhook.EscalateAfterMinutes = 10080; }));
        Assert.Contains(
            Validate(s => { EnableWebhook(s); s.ApprovalWebhook.EscalateAfterMinutes = 0; }),
            error => error.Contains("EscalateAfterMinutes", StringComparison.Ordinal));
        Assert.Contains(
            Validate(s => { EnableWebhook(s); s.ApprovalWebhook.EscalateAfterMinutes = 10081; }),
            error => error.Contains("EscalateAfterMinutes", StringComparison.Ordinal));
    }
}
