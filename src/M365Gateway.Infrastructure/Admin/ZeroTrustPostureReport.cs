using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Admin;

public sealed record ZeroTrustCheck(
    string Id,
    string Pillar,
    string Title,
    string Status,
    string Detail,
    string Remediation);

public sealed record ZeroTrustPostureSummary(
    DateTimeOffset GeneratedAt,
    string DeploymentMode,
    int Passed,
    int Warning,
    int Failed,
    IReadOnlyList<ZeroTrustCheck> Checks);

/// <summary>
/// Deterministic Zero Trust security posture checklist computed from live gateway configuration (AGW-INNO-007).
/// Never performs outbound network calls or inspects secrets.
/// </summary>
public static class ZeroTrustPostureReport
{
    public static ZeroTrustPostureSummary Evaluate(
        GatewaySettings settings,
        bool isProduction,
        bool bootstrapEnabled,
        bool auditChainValid,
        DateTimeOffset nowUtc)
    {
        var checks = new List<ZeroTrustCheck>
        {
            new(
                "ZT-ID-01",
                "Identity",
                "Entra administrator home tenant pinned",
                settings.Entra.AdminTenantIds.Any(id => Guid.TryParse(id?.Trim(), out _)) ? "pass" : isProduction ? "fail" : "warn",
                settings.Entra.AdminTenantIds.Length > 0 ? "AdminTenantIds is configured." : "AdminTenantIds is empty.",
                "Set Gateway:Entra:AdminTenantIds to your home tenant GUID."),
            new(
                "ZT-ID-02",
                "Identity",
                "Static bootstrap admin key disabled",
                !bootstrapEnabled ? "pass" : isProduction ? "fail" : "warn",
                bootstrapEnabled ? "Static bootstrap admin key is active." : "Bootstrap admin key is disabled.",
                "Disable Gateway:Admin:AllowBootstrapKey and sign in with Entra roles."),
            new(
                "ZT-LP-01",
                "Least Privilege",
                "Agent API keys expire automatically",
                settings.AgentKeys.MaxAgeDays > 0 ? "pass" : isProduction ? "fail" : "warn",
                settings.AgentKeys.MaxAgeDays > 0 ? $"MaxAgeDays is {settings.AgentKeys.MaxAgeDays}." : "Agent keys do not expire.",
                "Set Gateway:AgentKeys:MaxAgeDays to 90 or fewer."),
            new(
                "ZT-LP-02",
                "Least Privilege",
                "Two-person policy review enabled",
                settings.Policy.TwoPersonReview ? "pass" : "warn",
                settings.Policy.TwoPersonReview ? "Policy mutations require two distinct administrators." : "Single-administrator policy edits active.",
                "Consider enabling Gateway:Policy:TwoPersonReview for high-impact tenants."),
            new(
                "ZT-DATA-01",
                "Data Protection",
                "Data Protection key ring encrypted at rest",
                !string.IsNullOrWhiteSpace(settings.DataProtection.CertificatePath) ? "pass" : isProduction ? "fail" : "warn",
                !string.IsNullOrWhiteSpace(settings.DataProtection.CertificatePath) ? "Certificate encryption is configured." : "Key ring is stored unencrypted on disk.",
                "Configure Gateway:DataProtection:CertificatePath with a PKCS#12 certificate."),
            new(
                "ZT-AUD-01",
                "Audit & Visibility",
                "Tamper-evident audit hash chain intact",
                auditChainValid ? "pass" : "fail",
                auditChainValid ? "Audit hash chain verified cleanly." : "Audit hash chain verification failed.",
                "Investigate broken audit event immediately via GET /api/admin/audit/verify."),
            new(
                "ZT-NET-01",
                "Transport",
                "Canonical HTTPS public base URL",
                Uri.TryCreate(settings.PublicBaseUrl, UriKind.Absolute, out var pub) && pub.Scheme == Uri.UriSchemeHttps ? "pass" : isProduction ? "fail" : "warn",
                $"PublicBaseUrl is {settings.PublicBaseUrl}.",
                "Set Gateway:PublicBaseUrl to an HTTPS origin in shared deployments."),
        };

        return new ZeroTrustPostureSummary(
            nowUtc,
            settings.DeploymentMode,
            checks.Count(c => c.Status == "pass"),
            checks.Count(c => c.Status == "warn"),
            checks.Count(c => c.Status == "fail"),
            checks);
    }
}
