using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class DataProtectionKeyRingTests
{
    [Fact]
    public async Task Requiring_encrypted_key_ring_fails_startup_without_a_private_key_certificate()
    {
        await using var required = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:DataProtection:RequireEncryptedKeyRing"] = "true",
        });
        var requiredError = Assert.Throws<InvalidOperationException>(() => required.CreateClient());
        Assert.Contains("RequireEncryptedKeyRing", requiredError.Message, StringComparison.Ordinal);

        await using var missing = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:DataProtection:CertificatePath"] = "does-not-exist.pfx",
            ["Gateway:DataProtection:RequireEncryptedKeyRing"] = "true",
        });
        var missingError = Assert.Throws<InvalidOperationException>(() => missing.CreateClient());
        Assert.Contains("CertificatePath", missingError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Certificate_protected_key_ring_encrypts_persisted_key_and_still_protects_payloads()
    {
        var certificatePath = Path.Combine(Path.GetTempPath(), $"m365-keyring-{Guid.NewGuid():N}.pfx");
        const string password = "test-certificate-password";
        try
        {
            using (var rsa = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=M365GatewayKeyRingTest", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
                await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Pfx, password));
            }
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:Admin:AllowBootstrapKey"] = "true",
                ["Gateway:AgentKeys:MaxAgeDays"] = "30",
                ["Gateway:AgentKeys:AllowedSourceCidrs:0"] = "127.0.0.1/32",
                ["Gateway:Concurrency:MaxInFlightPerAgent"] = "4",
                ["Gateway:DataProtection:CertificatePath"] = certificatePath,
                ["Gateway:DataProtection:CertificatePassword"] = password,
                ["Gateway:DataProtection:RequireEncryptedKeyRing"] = "true",
            }, environmentName: "Production");
            using var client = factory.CreateClient();
            using var scope = factory.Services.CreateScope();
            var protector = scope.ServiceProvider.GetRequiredService<IPayloadProtector>();
            var protectedPayload = protector.Protect("synthetic approval arguments", "test-purpose");
            Assert.NotEqual("synthetic approval arguments", protectedPayload);
            Assert.Equal("synthetic approval arguments", protector.Unprotect(protectedPayload, "test-purpose"));

            var keyFiles = Directory.GetFiles(Path.Combine(factory.DataDirectory, "keys"), "*.xml");
            var keyXml = await File.ReadAllTextAsync(Assert.Single(keyFiles));
            Assert.Contains("encryptedKey", keyXml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Warning: the key is not encrypted", keyXml, StringComparison.OrdinalIgnoreCase);

            using var admin = factory.CreateAdminClient();
            using var security = await admin.GetAsync("/api/admin/security");
            Assert.Equal(HttpStatusCode.OK, security.StatusCode);
            using var securityJson = JsonDocument.Parse(await security.Content.ReadAsStringAsync());
            Assert.DoesNotContain(securityJson.RootElement.GetProperty("findings").EnumerateArray(),
                finding => finding.GetProperty("code").GetString() == "data_protection_unprotected_key_ring");
            Assert.DoesNotContain(securityJson.RootElement.GetProperty("findings").EnumerateArray(),
                finding => finding.GetProperty("code").GetString() == "agent_key_lifetime_unbounded");
            Assert.DoesNotContain(securityJson.RootElement.GetProperty("findings").EnumerateArray(),
                finding => finding.GetProperty("code").GetString() == "agent_key_source_restriction_disabled");
            Assert.DoesNotContain(securityJson.RootElement.GetProperty("findings").EnumerateArray(),
                finding => finding.GetProperty("code").GetString() == "agent_concurrency_limit_disabled");

            await using (var optionalFactory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:Admin:AllowBootstrapKey"] = "true",
                ["Gateway:DataProtection:CertificatePath"] = certificatePath,
                ["Gateway:DataProtection:CertificatePassword"] = password,
                ["Gateway:DataProtection:RequireEncryptedKeyRing"] = "false",
            }, environmentName: "Production"))
            {
                using var optionalAdmin = optionalFactory.CreateAdminClient();
                using var optionalSecurity = await optionalAdmin.GetAsync("/api/admin/security");
                Assert.Equal(HttpStatusCode.OK, optionalSecurity.StatusCode);
                using var optionalJson = JsonDocument.Parse(await optionalSecurity.Content.ReadAsStringAsync());
                var finding = optionalJson.RootElement.GetProperty("findings").EnumerateArray()
                    .SingleOrDefault(item => item.GetProperty("code").GetString() == "data_protection_key_ring_requirement_not_enforced");
                Assert.Equal("medium", finding.GetProperty("severity").GetString());
            }
        }
        finally
        {
            if (File.Exists(certificatePath)) File.Delete(certificatePath);
        }
    }

    [Fact]
    public async Task Expired_certificate_fails_startup()
    {
        var certificatePath = Path.Combine(Path.GetTempPath(), $"m365-expired-{Guid.NewGuid():N}.pfx");
        try
        {
            using (var rsa = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=M365GatewayExpiredKeyRing", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-3), DateTimeOffset.UtcNow.AddDays(-1));
                await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Pfx, "expired-test-password"));
            }
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:DataProtection:CertificatePath"] = certificatePath,
                ["Gateway:DataProtection:CertificatePassword"] = "expired-test-password",
                ["Gateway:DataProtection:RequireEncryptedKeyRing"] = "true",
            });
            var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("validity period", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(certificatePath)) File.Delete(certificatePath);
        }
    }

    [Fact]
    public async Task Wrong_certificate_password_fails_startup_without_echoing_secret()
    {
        var certificatePath = Path.Combine(Path.GetTempPath(), $"m365-wrong-password-{Guid.NewGuid():N}.pfx");
        const string actualPassword = "actual-secret-passphrase";
        const string configuredPassword = "wrong-secret-passphrase";
        try
        {
            using (var rsa = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=M365GatewayWrongPassword", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
                await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Pfx, actualPassword));
            }
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:DataProtection:CertificatePath"] = certificatePath,
                ["Gateway:DataProtection:CertificatePassword"] = configuredPassword,
                ["Gateway:DataProtection:RequireEncryptedKeyRing"] = "true",
            });
            var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("CertificatePassword", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(configuredPassword, error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(actualPassword, error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(certificatePath)) File.Delete(certificatePath);
        }
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Data_directory_uses_owner_only_unix_permissions()
    {
        var created = Path.Combine(Path.GetTempPath(), $"m365-new-data-{Guid.NewGuid():N}");
        try
        {
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:DataDirectory"] = created,
            });
            using var client = factory.CreateClient();
            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(created);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode);
            }
        }
        finally
        {
            if (Directory.Exists(created)) Directory.Delete(created, recursive: true);
        }
    }

    [Fact]
    public async Task Existing_configured_data_directory_permissions_are_not_rewritten()
    {
        var existing = Path.Combine(Path.GetTempPath(), $"m365-existing-data-{Guid.NewGuid():N}");
        Directory.CreateDirectory(existing);
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(existing,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            }
            var before = OperatingSystem.IsWindows() ? (UnixFileMode)0 : File.GetUnixFileMode(existing);
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:DataDirectory"] = existing,
            });
            using var client = factory.CreateClient();
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(before, File.GetUnixFileMode(existing));
            }
        }
        finally
        {
            if (Directory.Exists(existing)) Directory.Delete(existing, recursive: true);
        }
    }

    [Fact]
    public void Existing_data_directory_broad_unix_modes_are_detected_without_changing_owner_only_mode()
    {
        Assert.False(UnixDataDirectoryPermissions.HasGroupOrOtherAccess(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
        Assert.True(UnixDataDirectoryPermissions.HasGroupOrOtherAccess(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead));
        Assert.True(UnixDataDirectoryPermissions.HasGroupOrOtherAccess(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead));
    }
}
