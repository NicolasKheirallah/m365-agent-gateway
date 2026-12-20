namespace M365Gateway.Infrastructure.Configuration;

public enum DeploymentProfile
{
    LocalDeveloper,
    SelfHosted,
    Enterprise,
}

public sealed record DeploymentProfileDefaults(
    DeploymentProfile Profile,
    bool RequireHttpsPublicBaseUrl,
    bool RequirePinnedAdminTenants,
    bool RequireEncryptedKeyRing,
    bool RequireExpiringAgentKeys,
    bool AllowBootstrapKeyByDefault,
    bool RequireTwoPersonPolicyReview);

/// <summary>
/// Named deployment profiles with explicit, enforceable security baselines (AGW-FND-004).
/// </summary>
public static class DeploymentProfiles
{
    public static bool TryParse(string? value, out DeploymentProfile profile) =>
        Enum.TryParse(value?.Trim(), ignoreCase: true, out profile);

    public static DeploymentProfileDefaults For(DeploymentProfile profile) => profile switch
    {
        DeploymentProfile.LocalDeveloper => new(
            profile,
            RequireHttpsPublicBaseUrl: false,
            RequirePinnedAdminTenants: false,
            RequireEncryptedKeyRing: false,
            RequireExpiringAgentKeys: false,
            AllowBootstrapKeyByDefault: true,
            RequireTwoPersonPolicyReview: false),
        DeploymentProfile.SelfHosted => new(
            profile,
            RequireHttpsPublicBaseUrl: true,
            RequirePinnedAdminTenants: true,
            RequireEncryptedKeyRing: true,
            RequireExpiringAgentKeys: true,
            AllowBootstrapKeyByDefault: false,
            RequireTwoPersonPolicyReview: false),
        DeploymentProfile.Enterprise => new(
            profile,
            RequireHttpsPublicBaseUrl: true,
            RequirePinnedAdminTenants: true,
            RequireEncryptedKeyRing: true,
            RequireExpiringAgentKeys: true,
            AllowBootstrapKeyByDefault: false,
            RequireTwoPersonPolicyReview: true),
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown deployment profile."),
    };
}
