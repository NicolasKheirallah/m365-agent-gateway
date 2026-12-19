using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
                ["Gateway:DataProtection:CertificatePath"] = certificatePath,
                ["Gateway:DataProtection:CertificatePassword"] = password,
                ["Gateway:DataProtection:RequireEncryptedKeyRing"] = "true",
            });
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
        }
        finally
        {
            if (File.Exists(certificatePath)) File.Delete(certificatePath);
        }
    }
}
