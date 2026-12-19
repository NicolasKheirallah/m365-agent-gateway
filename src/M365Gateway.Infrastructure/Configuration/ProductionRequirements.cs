namespace M365Gateway.Infrastructure.Configuration;

/// <summary>Protections without which the gateway refuses to start in Production (ADR 0020).</summary>
public static class ProductionRequirements
{
    /// <summary>Returns one operator-facing message per missing protection. Never includes configured values.</summary>
    public static IReadOnlyList<string> FindMissing(GatewaySettings settings)
    {
        var missing = new List<string>();

        // A value that is not a tenant GUID can never match a token, so it would pin nobody and lock administrators out.
        var adminTenants = settings.Entra.AdminTenantIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToArray();
        if (adminTenants.Length == 0 || adminTenants.Any(id => !Guid.TryParse(id, out var tenant) || tenant == Guid.Empty))
        {
            missing.Add("Pin the administrator tenant: set Gateway__Entra__AdminTenantIds__0 to its Microsoft Entra tenant ID (GUIDs only).");
        }
        if (string.IsNullOrWhiteSpace(settings.DataProtection.CertificatePath))
        {
            missing.Add("Encrypt the key ring: set Gateway__DataProtection__CertificatePath and Gateway__DataProtection__CertificatePassword to a PKCS#12 certificate with a private key.");
        }
        if (settings.AgentKeys.MaxAgeDays == 0)
        {
            missing.Add("Expire agent keys: set Gateway__AgentKeys__MaxAgeDays to the maximum key age in days, for example 90.");
        }
        return missing;
    }
}
