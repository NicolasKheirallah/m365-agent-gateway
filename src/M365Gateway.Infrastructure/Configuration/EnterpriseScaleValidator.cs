namespace M365Gateway.Infrastructure.Configuration;

/// <summary>
/// Fail-closed guardrails for multi-replica high-availability deployments (AGW-OPS-003, AGW-OPS-004, AGW-OPS-005).
/// Refuses multi-replica startup unless PostgreSQL persistence, Redis distributed coordination, and an
/// encrypted Data Protection key ring are all configured.
/// </summary>
public static class EnterpriseScaleValidator
{
    public static IReadOnlyList<string> Validate(GatewaySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new List<string>();
        var provider = settings.Storage.Provider?.Trim() ?? "Sqlite";

        if (!string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(provider, "PostgreSql", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Unsupported Gateway:Storage:Provider '{provider}'. Use 'Sqlite' or 'PostgreSql'.");
        }

        if (string.Equals(provider, "PostgreSql", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(settings.Storage.ConnectionString))
        {
            errors.Add("Gateway:Storage:ConnectionString is required when Gateway:Storage:Provider is PostgreSql.");
        }

        if (settings.HighAvailability.ReplicaCount > 1)
        {
            if (!string.Equals(provider, "PostgreSql", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("Multi-replica high availability (ReplicaCount > 1) requires Gateway:Storage:Provider=PostgreSql; SQLite is single-node only.");
            }
            if (string.IsNullOrWhiteSpace(settings.Redis.ConnectionString))
            {
                errors.Add("Multi-replica high availability (ReplicaCount > 1) requires Gateway:Redis:ConnectionString for distributed rate limits and Mode A refresh locks.");
            }
            if (string.IsNullOrWhiteSpace(settings.DataProtection.CertificatePath))
            {
                errors.Add("Multi-replica high availability (ReplicaCount > 1) requires Gateway:DataProtection:CertificatePath so all replicas share encrypted Data Protection keys.");
            }
        }

        return errors;
    }
}
