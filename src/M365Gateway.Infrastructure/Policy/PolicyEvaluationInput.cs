using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using M365Gateway.Core.Policy;

namespace M365Gateway.Infrastructure.Policy;

/// <summary>Serializes the exact, trusted policy evaluation input shared with the OPA adapter.</summary>
public static class PolicyEvaluationInput
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    public static object Build(PolicyEvaluationContext c) => new
    {
        agent = new
        {
            id = c.AgentId,
            allowedTools = c.AgentAllowedTools,
            allowedTenants = c.AgentAllowedTenants,
        },
        policy = new
        {
            name = c.PolicyName,
            version = c.PolicyVersion,
            allowedTools = c.Policy.AllowedTools ?? [],
            deniedTools = c.Policy.DeniedTools ?? [],
            allowedTenants = c.Policy.AllowedTenants ?? [],
            allowedAuthModes = c.Policy.AllowedAuthModes ?? [],
            rules = c.Policy.Rules ?? [],
            rateLimits = c.Policy.RateLimits ?? new Dictionary<string, int>(),
            approvalTtlMinutes = c.Policy.ApprovalTtlMinutes,
        },
        tool = new
        {
            name = c.Tool.Name,
            operation = c.Tool.Operation,
            risk = c.Tool.Risk,
            dataSensitivity = c.Tool.DataSensitivity,
            rateLimitCategory = c.Tool.RateLimitCategory,
        },
        context = new
        {
            authenticationMode = c.AuthenticationMode,
            tenantId = c.TenantId,
            userObjectId = c.UserObjectId,
            resourceValue = c.ResourceValue,
            nowUtc = c.NowUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            nowTimeUtc = FormatTimeUtc(c.NowUtc),
        },
    };

    /// <summary>Culture-invariant HH:mm used by policy time-window comparisons in both engines.</summary>
    public static string FormatTimeUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string Serialize(PolicyEvaluationContext context) =>
        JsonSerializer.Serialize(Build(context), Options);

    public static string SerializeRequest(PolicyEvaluationContext context) =>
        JsonSerializer.Serialize(new { input = Build(context) }, Options);
}
