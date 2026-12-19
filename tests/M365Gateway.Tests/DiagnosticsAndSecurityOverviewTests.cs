using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Server.Endpoints;
using M365Gateway.Server.Middleware;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class DiagnosticsAndSecurityOverviewTests
{
    [Fact]
    public async Task Diagnostics_reports_reference_validation_not_this_deployments_live_validation()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/diagnostics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var authentication = root.GetProperty("authentication");
        foreach (var section in new[] { "entraTokenValidation", "delegatedInteractiveSessions" })
        {
            var value = authentication.GetProperty(section);
            Assert.False(value.GetProperty("liveValidationPerformed").GetBoolean());
            Assert.True(value.GetProperty("referenceLiveValidationRecorded").GetBoolean());
        }
        var statuses = root.GetProperty("validationMatrix").EnumerateArray()
            .Select(row => row.GetProperty("status").GetString() ?? string.Empty).ToArray();
        Assert.Contains("reference-live-validated", statuses);
        Assert.Contains("reference-partially-live-validated", statuses);
        Assert.DoesNotContain("live-verified", statuses);
        Assert.DoesNotContain("partially-live-verified", statuses);
    }

    [Fact]
    public async Task Production_security_overview_flags_enabled_bootstrap_administrator_as_high()
    {
        using var factory = new TestGatewayFactory(
            extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:Admin:AllowBootstrapKey"] = "true",
            },
            environmentName: "Production");
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/security");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var finding = document.RootElement.GetProperty("findings").EnumerateArray()
            .SingleOrDefault(item => item.GetProperty("code").GetString() == "bootstrap_admin_production");
        Assert.Equal(JsonValueKind.Object, finding.ValueKind);
        Assert.Equal("high", finding.GetProperty("severity").GetString());
        Assert.Contains("Production", finding.GetProperty("title").GetString());
        var keyRingFinding = document.RootElement.GetProperty("findings").EnumerateArray()
            .SingleOrDefault(item => item.GetProperty("code").GetString() == "data_protection_unprotected_key_ring");
        Assert.Equal("high", keyRingFinding.GetProperty("severity").GetString());
        Assert.Contains("certificate", keyRingFinding.GetProperty("remediation").GetString(), StringComparison.OrdinalIgnoreCase);
        var keyLifetimeFinding = document.RootElement.GetProperty("findings").EnumerateArray()
            .SingleOrDefault(item => item.GetProperty("code").GetString() == "agent_key_lifetime_unbounded");
        Assert.Equal("medium", keyLifetimeFinding.GetProperty("severity").GetString());
        Assert.Contains("MaxAgeDays", keyLifetimeFinding.GetProperty("remediation").GetString(), StringComparison.Ordinal);
        var keySourceFinding = document.RootElement.GetProperty("findings").EnumerateArray()
            .SingleOrDefault(item => item.GetProperty("code").GetString() == "agent_key_source_restriction_disabled");
        Assert.Equal("low", keySourceFinding.GetProperty("severity").GetString());
        Assert.Contains("AllowedSourceCidrs", keySourceFinding.GetProperty("remediation").GetString(), StringComparison.Ordinal);
        var concurrencyFinding = document.RootElement.GetProperty("findings").EnumerateArray()
            .SingleOrDefault(item => item.GetProperty("code").GetString() == "agent_concurrency_limit_disabled");
        Assert.Equal("low", concurrencyFinding.GetProperty("severity").GetString());
        Assert.Contains("MaxInFlightPerAgent", concurrencyFinding.GetProperty("remediation").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_security_overview_flags_enabled_mode_a_without_user_allowlist_and_clears_when_configured()
    {
        var baseConfig = new Dictionary<string, string?>
        {
            ["Gateway:Admin:AllowBootstrapKey"] = "true",
            ["Gateway:DelegatedOAuth:Enabled"] = "true",
            ["Gateway:DelegatedOAuth:RedirectUri"] = "https://gateway.example.test/oauth/delegated/callback",
        };
        await using (var open = new TestGatewayFactory(extraConfig: baseConfig, environmentName: "Production"))
        {
            using var admin = open.CreateAdminClient();
            using var response = await admin.GetAsync("/api/admin/security");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var finding = json.RootElement.GetProperty("findings").EnumerateArray()
                .Single(item => item.GetProperty("code").GetString() == "delegated_user_allowlist_disabled");
            Assert.Equal("medium", finding.GetProperty("severity").GetString());
            Assert.Contains("AllowedUserObjectIds", finding.GetProperty("remediation").GetString(), StringComparison.Ordinal);
        }
        var restrictedConfig = new Dictionary<string, string?>(baseConfig)
        {
            ["Gateway:DelegatedOAuth:AllowedUserObjectIds:0"] = "dddddddd-dddd-4ddd-8ddd-dddddddddddd",
        };
        await using var restricted = new TestGatewayFactory(extraConfig: restrictedConfig, environmentName: "Production");
        using var restrictedAdmin = restricted.CreateAdminClient();
        using var restrictedResponse = await restrictedAdmin.GetAsync("/api/admin/security");
        Assert.Equal(HttpStatusCode.OK, restrictedResponse.StatusCode);
        using var restrictedJson = JsonDocument.Parse(await restrictedResponse.Content.ReadAsStringAsync());
        Assert.DoesNotContain(restrictedJson.RootElement.GetProperty("findings").EnumerateArray(),
            item => item.GetProperty("code").GetString() == "delegated_user_allowlist_disabled");
    }

    [Fact]
    public async Task Audit_export_is_an_attachment_with_bounded_metadata_and_filters()
    {
        using var factory = new TestGatewayFactory();
        using (var anonymous = factory.CreateClient())
        using (var anonymousResponse = await anonymous.GetAsync("/api/admin/audit/export"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
        }
        using (var agent = factory.CreateAgentClient())
        using (var agentResponse = await agent.GetAsync("/api/admin/audit/export"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, agentResponse.StatusCode);
        }
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/audit/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("m365-audit-export-", response.Content.Headers.ContentDisposition?.FileName);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        Assert.Equal(5000, root.GetProperty("maxRows").GetInt32());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        var total = root.GetProperty("totalMatching").GetInt32();
        var exported = root.GetProperty("exported").GetInt32();
        Assert.True(total >= 1);
        Assert.Equal(total, exported);
        Assert.Equal(exported, root.GetProperty("items").GetArrayLength());
        Assert.Contains(root.GetProperty("items").EnumerateArray(), item => item.GetProperty("eventType").GetString() == "system.demo_seeded");

        using var filtered = await admin.GetAsync("/api/admin/audit/export?tool=m365_get_site&outcome=not-a-real-outcome");
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        using var filteredDocument = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
        Assert.Equal(0, filteredDocument.RootElement.GetProperty("totalMatching").GetInt32());
        Assert.Equal(0, filteredDocument.RootElement.GetProperty("exported").GetInt32());
        Assert.Empty(filteredDocument.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public void Credential_file_health_flags_missing_expired_expiring_and_valid_material()
    {
        var directory = Path.Combine(Path.GetTempPath(), "m365-cred-health-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var now = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
            var missing = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", new ConnectionCredentialSettings
            {
                Kind = ConnectionCredentialKind.ClientCertificate,
                CertificatePath = Path.Combine(directory, "missing.pem"),
            }, now);
            Assert.NotNull(missing);
            Assert.Equal("high", missing!.Severity);
            Assert.Equal("credential_file_unavailable", missing.Code);

            var missingAssertion = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", new ConnectionCredentialSettings
            {
                Kind = ConnectionCredentialKind.ClientAssertionFile,
                ClientAssertionFile = Path.Combine(directory, "missing.jwt"),
            }, now);
            Assert.NotNull(missingAssertion);
            Assert.Equal("credential_file_unavailable", missingAssertion!.Code);

            var assertionPath = Path.Combine(directory, "assertion.jwt");
            static string Segment(object value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string WriteAssertion(string name, long exp)
            {
                var path = Path.Combine(directory, name + ".jwt");
                File.WriteAllText(path, $"{Segment(new { alg = "RS256", typ = "JWT" })}.{Segment(new { exp })}.fixture-signature");
                return path;
            }
            ConnectionCredentialSettings Assertion(string path) => new()
            {
                Kind = ConnectionCredentialKind.ClientAssertionFile,
                ClientAssertionFile = path,
            };
            Assert.Null(AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Assertion(WriteAssertion("assertion-current", now.AddMinutes(5).ToUnixTimeSeconds())), now));
            var expiredAssertion = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Assertion(WriteAssertion("assertion-expired", now.AddSeconds(-1).ToUnixTimeSeconds())), now);
            Assert.NotNull(expiredAssertion);
            Assert.Equal("high", expiredAssertion!.Severity);
            Assert.Equal("credential_assertion_expired", expiredAssertion.Code);
            var expiringAssertion = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Assertion(WriteAssertion("assertion-expiring", now.AddSeconds(60).ToUnixTimeSeconds())), now);
            Assert.NotNull(expiringAssertion);
            Assert.Equal("medium", expiringAssertion!.Severity);
            Assert.Equal("credential_assertion_expiring", expiringAssertion.Code);
            File.WriteAllText(assertionPath, "fixture-only-not-a-real-assertion");
            var unreadableAssertion = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Assertion(assertionPath), now);
            Assert.NotNull(unreadableAssertion);
            Assert.Equal("high", unreadableAssertion!.Severity);
            Assert.Equal("credential_assertion_unreadable", unreadableAssertion.Code);
            var assertionHeader = Segment(new { alg = "RS256", typ = "JWT" });
            foreach (var nonObjectPayload in new[] { Segment(new[] { 1, 2 }), Segment("x"), Segment(42), "bnVsbA" })
            {
                File.WriteAllText(assertionPath, $"{assertionHeader}.{nonObjectPayload}.fixture-signature");
                var badPayload = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Assertion(assertionPath), now);
                Assert.NotNull(badPayload);
                Assert.Equal("high", badPayload!.Severity);
                Assert.Equal("credential_assertion_unreadable", badPayload.Code);
            }

            using var rsa = RSA.Create(2048);
            string MakePem(string name, DateTimeOffset notBefore, DateTimeOffset notAfter)
            {
                var request = new CertificateRequest($"CN={name}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var certificate = request.CreateSelfSigned(notBefore, notAfter);
                var path = Path.Combine(directory, name + ".pem");
                File.WriteAllText(path, certificate.ExportCertificatePem() + Environment.NewLine + rsa.ExportPkcs8PrivateKeyPem());
                return path;
            }
            ConnectionCredentialSettings Credentials(string path) => new()
            {
                Kind = ConnectionCredentialKind.ClientCertificate,
                CertificatePath = path,
            };

            var expired = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Credentials(MakePem("expired", now.AddDays(-10), now.AddDays(-1))), now);
            Assert.NotNull(expired);
            Assert.Equal("high", expired!.Severity);
            Assert.Equal("credential_certificate_expired", expired.Code);

            var expiring = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Credentials(MakePem("expiring", now.AddDays(-1), now.AddDays(10))), now);
            Assert.NotNull(expiring);
            Assert.Equal("medium", expiring!.Severity);
            Assert.Equal("credential_certificate_expiring", expiring.Code);

            var valid = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Credentials(MakePem("valid", now.AddDays(-1), now.AddDays(90))), now);
            Assert.Null(valid);
            string MakeEncryptedPem(string name, DateTimeOffset notBefore, DateTimeOffset notAfter)
            {
                var request = new CertificateRequest($"CN={name}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var certificate = request.CreateSelfSigned(notBefore, notAfter);
                var path = Path.Combine(directory, name + ".pem");
                var encryptedKey = rsa.ExportEncryptedPkcs8PrivateKeyPem("fixture-pass",
                    new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10000));
                File.WriteAllText(path, certificate.ExportCertificatePem() + Environment.NewLine + encryptedKey);
                return path;
            }
            var encryptedPath = MakeEncryptedPem("encrypted-valid", now.AddDays(-1), now.AddDays(90));
            ConnectionCredentialSettings EncryptedCredentials(string path, string? password = "fixture-pass") => new()
            {
                Kind = ConnectionCredentialKind.ClientCertificate,
                CertificatePath = path,
                CertificatePassword = password,
            };
            Assert.Null(AdminEndpoints.BuildCredentialFileFinding("Connection fixture", EncryptedCredentials(encryptedPath), now));
            var wrongPassword = AdminEndpoints.BuildCredentialFileFinding("Connection fixture", EncryptedCredentials(encryptedPath, "wrong-pass"), now);
            Assert.NotNull(wrongPassword);
            Assert.Equal("high", wrongPassword!.Severity);
            Assert.Equal("credential_file_unavailable", wrongPassword.Code);
            var opaquePfxPath = Path.Combine(directory, "opaque.pfx");
            File.WriteAllBytes(opaquePfxPath, [0x00, 0x01, 0x02, 0x03]);
            Assert.Null(AdminEndpoints.BuildCredentialFileFinding("Connection fixture", Credentials(opaquePfxPath), now));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Connection_test_fails_fast_for_missing_certificate_file_with_specific_safe_code()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        using var create = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = "Missing certificate fixture",
            description = "Connection test preflight fixture",
            provider = "graph",
            tenantId = Guid.NewGuid().ToString(),
            tenantName = "fixture",
            clientId = Guid.NewGuid().ToString(),
            authenticationMode = "Application",
        });
        var createBody = await create.Content.ReadAsStringAsync();
        Assert.True(create.StatusCode == HttpStatusCode.Created, createBody);
        using var created = JsonDocument.Parse(createBody);
        var connectionId = created.RootElement.GetProperty("id").GetString()!;
        var configuration = (IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>();
        configuration[$"Gateway:ConnectionCredentials:{connectionId}:Kind"] = "ClientCertificate";
        configuration[$"Gateway:ConnectionCredentials:{connectionId}:CertificatePath"] = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.pem");

        using var overview = await admin.GetAsync("/api/admin/security");
        var overviewBody = await overview.Content.ReadAsStringAsync();
        Assert.True(overview.StatusCode == HttpStatusCode.OK, overviewBody);
        using var overviewDocument = JsonDocument.Parse(overviewBody);
        var finding = overviewDocument.RootElement.GetProperty("findings").EnumerateArray()
            .SingleOrDefault(item => item.GetProperty("code").GetString() == "credential_file_unavailable" &&
                                     item.GetProperty("title").GetString()!.Contains("Missing certificate fixture", StringComparison.Ordinal));
        Assert.Equal(JsonValueKind.Object, finding.ValueKind);
        Assert.Equal("high", finding.GetProperty("severity").GetString());
        Assert.DoesNotContain("missing-", overviewBody);

        using var test = await admin.PostAsync($"/api/admin/connections/{connectionId}/test", null);
        var testBody = await test.Content.ReadAsStringAsync();
        Assert.True(test.StatusCode == HttpStatusCode.OK, testBody);
        using var result = JsonDocument.Parse(testBody);
        Assert.Equal("failed", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("credential_file_unavailable", result.RootElement.GetProperty("errorCode").GetString());
        Assert.False(result.RootElement.GetProperty("liveVerified").GetBoolean());
        Assert.DoesNotContain("missing-", testBody);
    }

    [Fact]
    public async Task Security_headers_add_cross_origin_isolation_and_hsts_only_for_https()
    {
        var middleware = new SecurityHeadersMiddleware(_ => Task.CompletedTask, Options.Create(new GatewaySettings()));
        var http = new DefaultHttpContext();
        http.Request.Scheme = "http";
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        http.Request.Headers["X-Forwarded-Proto"] = "https";
        await middleware.InvokeAsync(http);
        Assert.Equal("same-origin", http.Response.Headers["Cross-Origin-Opener-Policy"].ToString());
        Assert.Equal("same-origin", http.Response.Headers["Cross-Origin-Resource-Policy"].ToString());
        Assert.False(http.Response.Headers.ContainsKey("Strict-Transport-Security"));
        Assert.Contains("default-src 'self'", http.Response.Headers.ContentSecurityPolicy.ToString());
        Assert.Equal("noindex, nofollow", http.Response.Headers["X-Robots-Tag"].ToString());
        Assert.Equal("none", http.Response.Headers["X-Permitted-Cross-Domain-Policies"].ToString());

        var https = new DefaultHttpContext();
        https.Request.Scheme = "https";
        await middleware.InvokeAsync(https);
        Assert.Equal("max-age=31536000; includeSubDomains", https.Response.Headers["Strict-Transport-Security"].ToString());

        var oauth = new DefaultHttpContext();
        oauth.Request.Path = "/oauth/delegated/callback";
        await middleware.InvokeAsync(oauth);
        Assert.Equal("no-store", oauth.Response.Headers.CacheControl.ToString());

        var adminShell = new DefaultHttpContext();
        adminShell.Request.Path = "/admin/";
        await middleware.InvokeAsync(adminShell);
        Assert.Equal("no-store", adminShell.Response.Headers.CacheControl.ToString());

        var adminRoot = new DefaultHttpContext();
        adminRoot.Request.Path = "/admin";
        await middleware.InvokeAsync(adminRoot);
        Assert.Equal("no-store", adminRoot.Response.Headers.CacheControl.ToString());

        var proxied = new SecurityHeadersMiddleware(_ => Task.CompletedTask, Options.Create(new GatewaySettings
        {
            Http = new HttpSettings { TrustedProxies = ["10.0.0.0/8"] },
        }));
        var trustedForwarded = new DefaultHttpContext();
        trustedForwarded.Connection.RemoteIpAddress = IPAddress.Parse("10.1.2.3");
        trustedForwarded.Request.Headers["X-Forwarded-Proto"] = "http, https";
        await proxied.InvokeAsync(trustedForwarded);
        Assert.Equal("max-age=31536000; includeSubDomains", trustedForwarded.Response.Headers["Strict-Transport-Security"].ToString());

        var untrustedForwarded = new DefaultHttpContext();
        untrustedForwarded.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.5");
        untrustedForwarded.Request.Headers["X-Forwarded-Proto"] = "https";
        await proxied.InvokeAsync(untrustedForwarded);
        Assert.False(untrustedForwarded.Response.Headers.ContainsKey("Strict-Transport-Security"));

        var downgraded = new DefaultHttpContext();
        downgraded.Connection.RemoteIpAddress = IPAddress.Parse("10.1.2.3");
        downgraded.Request.Headers["X-Forwarded-Proto"] = "https, http";
        await proxied.InvokeAsync(downgraded);
        Assert.False(downgraded.Response.Headers.ContainsKey("Strict-Transport-Security"));
    }

    [Fact]
    public async Task Audit_export_truncates_at_5000_rows_and_reports_exact_pre_truncation_total()
    {
        using var factory = new TestGatewayFactory();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var start = factory.Clock.GetUtcNow().AddSeconds(1);
            var events = Enumerable.Range(0, 5001).Select(index => new AuditEventEntity
            {
                Timestamp = start.AddMilliseconds(index),
                CorrelationId = $"export-fixture-{index}",
                EventType = "fixture.export",
                ActorType = "system",
                ActorId = "fixture",
                Outcome = "recorded",
                MetadataJson = "{}",
                PreviousHash = $"prev-export-fixture-{index}",
                EventHash = $"hash-export-fixture-{index}",
            }).ToArray();
            db.AuditEvents.AddRange(events);
            await db.SaveChangesAsync();
        }

        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/audit/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal(5000, root.GetProperty("maxRows").GetInt32());
        Assert.Equal(5000, root.GetProperty("exported").GetInt32());
        Assert.True(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(5002, root.GetProperty("totalMatching").GetInt32());
        var oldestExported = root.GetProperty("items").EnumerateArray().Last();
        Assert.Equal("fixture.export", oldestExported.GetProperty("eventType").GetString());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            await db.AuditEvents.Where(e => e.EventType == "fixture.export" &&
                                            (e.CorrelationId == "export-fixture-0" || e.CorrelationId == "export-fixture-1"))
                .ExecuteDeleteAsync();
        }
        using var exactResponse = await admin.GetAsync("/api/admin/audit/export");
        Assert.Equal(HttpStatusCode.OK, exactResponse.StatusCode);
        using var exactDocument = JsonDocument.Parse(await exactResponse.Content.ReadAsStringAsync());
        var exact = exactDocument.RootElement;
        Assert.Equal(5000, exact.GetProperty("maxRows").GetInt32());
        Assert.Equal(5000, exact.GetProperty("exported").GetInt32());
        Assert.False(exact.GetProperty("truncated").GetBoolean());
        Assert.Equal(5000, exact.GetProperty("totalMatching").GetInt32());
        Assert.Equal(5000, exact.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Registry_creation_rolls_back_when_audit_append_fails_inside_serialized_transaction()
    {
        var auditSwitch = new AuditFailureSwitch();
        using var factory = new TestGatewayFactory(configureServices: services =>
        {
            services.RemoveAll<IAuditService>();
            services.AddScoped<AuditService>();
            services.AddScoped<IAuditService>(provider => new SwitchableAuditService(provider.GetRequiredService<AuditService>(), auditSwitch));
        });
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var connection = await db.Connections.AsNoTracking().FirstAsync();
        var policy = await db.Policies.AsNoTracking().FirstAsync(p => p.IsActive);
        auditSwitch.Fail = true;
        var registry = scope.ServiceProvider.GetRequiredService<RegistryService>();
        var draft = new AgentDraft(
            "Rollback audit fixture", "Rollback fixture", "tests", "mcp-client",
            connection.Id, policy.Id, ["m365_user_profile"], [connection.TenantId], null, false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.CreateAgentAsync(draft, "fixture-admin", CancellationToken.None));
        db.ChangeTracker.Clear();
        Assert.False(await db.Agents.AsNoTracking().AnyAsync(agent => agent.Name == "Rollback audit fixture"));
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        Assert.True((await audit.VerifyChainAsync()).Valid);
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(entry => entry.EventType == "agent.created" && entry.ActorId == "fixture-admin"));
        auditSwitch.Fail = false;
        var recoveryEvent = await audit.AppendAsync(new AuditDraft
        {
            EventType = "fixture.after_gate_release",
            ActorType = "System",
            ActorId = "rollback-test",
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(recoveryEvent.Id > 0);

        auditSwitch.Fail = true;
        var connectionDraft = new ConnectionDraft(
            "Rollback connection fixture", "Rollback fixture", "graph",
            Guid.NewGuid().ToString(), "fixture tenant", Guid.NewGuid().ToString(), AuthenticationMode.Application, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            registry.CreateConnectionAsync(connectionDraft, "fixture-admin", CancellationToken.None));
        db.ChangeTracker.Clear();
        Assert.False(await db.Connections.AsNoTracking().AnyAsync(connection => connection.Name == "Rollback connection fixture"));
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(entry => entry.EventType == "connection.created"));

        auditSwitch.Fail = false;
        var policyDraft = new PolicyDraft("rollback-policy-fixture", null, policy.DocumentJson, "Rollback fixture");
        auditSwitch.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            registry.CreatePolicyAsync(policyDraft, "fixture-admin", CancellationToken.None));
        db.ChangeTracker.Clear();
        Assert.False(await db.Policies.AsNoTracking().AnyAsync(item => item.Name == "rollback-policy-fixture"));
        Assert.False(await db.PolicyRevisions.AsNoTracking().AnyAsync(revision => revision.CreatedBy == "fixture-admin"));
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(entry => entry.EventType == "policy.created"));
        Assert.True((await audit.VerifyChainAsync()).Valid);
    }

    [Fact]
    public async Task Approval_decision_rolls_back_when_audit_append_fails_inside_serialized_transaction()
    {
        var auditSwitch = new AuditFailureSwitch();
        using var factory = new TestGatewayFactory(configureServices: services =>
        {
            services.RemoveAll<IAuditService>();
            services.AddScoped<AuditService>();
            services.AddScoped<IAuditService>(provider => new SwitchableAuditService(provider.GetRequiredService<AuditService>(), auditSwitch));
        });
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var policy = await db.Policies.AsNoTracking().FirstAsync(p => p.Id == agent.PolicyId);
        var connection = await db.Connections.AsNoTracking().FirstAsync(c => c.Id == agent.ConnectionId);
        var binding = new ApprovalBinding(
            agent.Id, policy.Id, policy.Version, connection.Id, connection.TenantId,
            "dddddddd-dddd-4ddd-8ddd-dddddddddddd", connection.ClientId,
            connection.AuthenticationMode, "m365_send_email", "1.0.0", new string('a', 64));
        var pending = await approvals.CreatePendingAsync(binding, """{"to":["fixture@example.test"]}""", 15, "fixture-correlation", CancellationToken.None);

        auditSwitch.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            approvals.ApproveAsync(pending.Id, "fixture-admin", "Rollback fixture decision", "fixture-correlation", CancellationToken.None));
        db.ChangeTracker.Clear();
        var row = await db.Approvals.AsNoTracking().SingleAsync(approval => approval.Id == pending.Id);
        Assert.Equal(ApprovalStatus.Pending, row.Status);
        Assert.Null(row.DecidedAt);
        Assert.Null(row.DecidedBy);
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        Assert.True((await audit.VerifyChainAsync()).Valid);
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(entry => entry.EventType == "approval.approved"));
    }

    [Fact]
    public async Task Policy_update_version_and_revision_roll_back_when_audit_append_fails()
    {
        var auditSwitch = new AuditFailureSwitch();
        using var factory = new TestGatewayFactory(configureServices: services =>
        {
            services.RemoveAll<IAuditService>();
            services.AddScoped<AuditService>();
            services.AddScoped<IAuditService>(provider => new SwitchableAuditService(provider.GetRequiredService<AuditService>(), auditSwitch));
        });
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var existing = await db.Policies.AsNoTracking().FirstAsync(policy => policy.IsActive);
        var registry = scope.ServiceProvider.GetRequiredService<RegistryService>();
        var draft = new PolicyUpdateDraft(existing.Version, "Rollback fixture description", existing.DocumentJson, "Rollback fixture note");
        auditSwitch.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.UpdatePolicyAsync(existing.Id, draft, "fixture-admin", CancellationToken.None));
        db.ChangeTracker.Clear();
        var current = await db.Policies.AsNoTracking().SingleAsync(policy => policy.Id == existing.Id);
        Assert.Equal(existing.Version, current.Version);
        Assert.Equal(existing.Description, current.Description);
        Assert.Equal(existing.UpdatedBy, current.UpdatedBy);
        Assert.False(await db.PolicyRevisions.AsNoTracking().AnyAsync(revision => revision.PolicyId == existing.Id && revision.Version == existing.Version + 1));
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(entry => entry.EventType == "policy.updated"));
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        Assert.True((await audit.VerifyChainAsync()).Valid);
    }

    [Fact]
    public void Entra_authority_host_requires_https_without_credentials_query_or_fragment()
    {
        Assert.True(EntraAuthorityValidation.IsValidHttpsAuthority("https://login.microsoftonline.com"));
        Assert.True(EntraAuthorityValidation.IsValidHttpsAuthority("https://login.microsoftonline.us/"));
        Assert.False(EntraAuthorityValidation.IsValidHttpsAuthority("http://login.microsoftonline.com"));
        Assert.False(EntraAuthorityValidation.IsValidHttpsAuthority("https://user:pass@login.microsoftonline.com"));
        Assert.False(EntraAuthorityValidation.IsValidHttpsAuthority("https://login.microsoftonline.com?tenant=evil"));
        Assert.False(EntraAuthorityValidation.IsValidHttpsAuthority("https://login.microsoftonline.com#fragment"));
        Assert.False(EntraAuthorityValidation.IsValidHttpsAuthority("https://login.microsoftonline.com/extra"));
        Assert.False(EntraAuthorityValidation.IsValidHttpsAuthority(""));
        Assert.False(EntraAuthorityValidation.IsValidHttpsAuthority(null));
    }
}

public sealed class AuditFailureSwitch
{
    public bool Fail { get; set; }
}

public sealed class SwitchableAuditService(AuditService inner, AuditFailureSwitch failure) : IAuditService
{
    public Task<AuditEventEntity> AppendAsync(AuditDraft draft, CancellationToken cancellationToken = default) =>
        failure.Fail
            ? Task.FromException<AuditEventEntity>(new InvalidOperationException("audit_fixture_failure"))
            : inner.AppendAsync(draft, cancellationToken);

    public Task<AuditVerification> VerifyChainAsync(CancellationToken cancellationToken = default) =>
        inner.VerifyChainAsync(cancellationToken);

    public Task<T> ExecuteSerializedAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        inner.ExecuteSerializedAsync(operation, cancellationToken);
}
