namespace M365Gateway.Infrastructure.Configuration;

public enum MicrosoftCloudProfile
{
    Global,
    USGov,
    USGovDoD,
    China,
}

public sealed record CloudEndpoints(
    MicrosoftCloudProfile Profile,
    string AuthorityHost,
    string GraphHost,
    string GraphBaseUrl,
    string GraphScopePrefix);

/// <summary>
/// Paired Microsoft Entra authority, Microsoft Graph host, and Graph scope prefix per cloud (AGW-AUTH-011).
/// Keeps authority, resource audience, and downstream Graph host locked together so a token for one
/// cloud can never be sent to another cloud's Graph endpoint.
/// </summary>
public static class CloudProfiles
{
    public static CloudEndpoints Resolve(MicrosoftCloudProfile profile) => profile switch
    {
        MicrosoftCloudProfile.Global => new(
            profile,
            "https://login.microsoftonline.com",
            "graph.microsoft.com",
            "https://graph.microsoft.com/v1.0",
            "https://graph.microsoft.com/"),
        MicrosoftCloudProfile.USGov => new(
            profile,
            "https://login.microsoftonline.us",
            "graph.microsoft.us",
            "https://graph.microsoft.us/v1.0",
            "https://graph.microsoft.us/"),
        MicrosoftCloudProfile.USGovDoD => new(
            profile,
            "https://login.microsoftonline.us",
            "dod-graph.microsoft.us",
            "https://dod-graph.microsoft.us/v1.0",
            "https://dod-graph.microsoft.us/"),
        MicrosoftCloudProfile.China => new(
            profile,
            "https://login.chinacloudapi.cn",
            "microsoftgraph.chinacloudapi.cn",
            "https://microsoftgraph.chinacloudapi.cn/v1.0",
            "https://microsoftgraph.chinacloudapi.cn/"),
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown cloud profile."),
    };

    public static bool TryParse(string? value, out MicrosoftCloudProfile profile)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            profile = MicrosoftCloudProfile.Global;
            return true;
        }
        return Enum.TryParse(value.Trim(), ignoreCase: true, out profile);
    }
}
