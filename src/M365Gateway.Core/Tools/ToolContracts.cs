namespace M365Gateway.Core.Tools;

public enum ToolOperation
{
    Read,
    Write,
}

public enum ToolRisk
{
    Low,
    Medium,
    High,
    Critical,
}

public enum DataSensitivity
{
    Public,
    Internal,
    Confidential,
    Restricted,
}

public static class ToolClassification
{
    public static int Rank(ToolRisk risk) => risk switch
    {
        ToolRisk.Low => 0,
        ToolRisk.Medium => 1,
        ToolRisk.High => 2,
        ToolRisk.Critical => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(risk)),
    };

    public static int Rank(DataSensitivity sensitivity) => sensitivity switch
    {
        DataSensitivity.Public => 0,
        DataSensitivity.Internal => 1,
        DataSensitivity.Confidential => 2,
        DataSensitivity.Restricted => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(sensitivity)),
    };

    public static bool IsDelegatedMode(Auth.AuthenticationMode mode) => mode is
        Auth.AuthenticationMode.MockDelegated or
        Auth.AuthenticationMode.OnBehalfOf or
        Auth.AuthenticationMode.Delegated or
        Auth.AuthenticationMode.WorkIqDelegated;
}

/// <summary>How a policy constraint on a declared argument is evaluated (AGW-TOOL-003).</summary>
public enum ToolConstraintType
{
    /// <summary>Email address list. Policy may constrain the exact domains and the count.</summary>
    Recipients,
    /// <summary>Identifier string. Policy may allow-list exact values.</summary>
    Identifier,
    /// <summary>Start and end date-times. Policy may cap the span in days.</summary>
    DateSpan,
}

/// <summary>
/// One argument a policy rule may constrain. Arguments that are not declared here cannot be
/// constrained, so a rule can never depend on a field the tool does not expose.
/// <c>EndArgument</c> names the second bound for <see cref="ToolConstraintType.DateSpan"/>.
/// </summary>
public sealed record ToolConstraintDescriptor(string Argument, ToolConstraintType Type, string? EndArgument = null);

/// <summary>
/// Declarative contract for one gateway tool. Microsoft permission names are data,
/// not claims that tenant consent exists.
/// </summary>
public sealed class ToolDefinition
{
    public required string Name { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string InputSchema { get; init; }
    public string? OutputSchema { get; init; }
    public IReadOnlyList<string> RequiredDelegatedPermissions { get; init; } = [];
    public IReadOnlyList<string> RequiredApplicationPermissions { get; init; } = [];
    public IReadOnlyList<Auth.AuthenticationMode> SupportedAuthenticationModes { get; init; } = [];
    public ToolOperation Operation { get; init; }
    public ToolRisk Risk { get; init; }
    public bool RequiresApproval { get; init; }
    public required string RateLimitCategory { get; init; }
    public DataSensitivity DataSensitivity { get; init; }
    public required string Provider { get; init; }
    public string Version { get; init; } = "1.0.0";
    public int TimeoutSeconds { get; init; } = 15;
    public string? ResourceArgument { get; init; }
    public string? ExampleArguments { get; init; }
    public IReadOnlyList<ToolConstraintDescriptor> Constraints { get; init; } = [];

    public IReadOnlyList<string> RequiredPermissionsFor(Auth.AuthenticationMode mode) =>
        ToolClassification.IsDelegatedMode(mode)
            ? RequiredDelegatedPermissions
            : RequiredApplicationPermissions;
}

public static class ToolResultStatuses
{
    public const string Completed = "completed";
    public const string ApprovalRequired = "approval_required";
    public const string Denied = "denied";
    public const string ValidationError = "validation_error";
    public const string RateLimited = "rate_limited";
    public const string AuthenticationError = "authentication_error";
    public const string PermissionDenied = "permission_denied";
    public const string ProviderError = "provider_error";
    public const string Timeout = "timeout";
    public const string Cancelled = "cancelled";
    public const string Indeterminate = "indeterminate";
    public const string NotFound = "not_found";
    public const string InternalError = "internal_error";
}

public sealed record ToolError(
    string Code,
    string Message,
    string? Category = null,
    IReadOnlyDictionary<string, string>? Details = null);

public sealed record ApprovalInfo(
    string ApprovalId,
    string Status,
    DateTimeOffset ExpiresAt,
    string Reason);

public sealed record ToolResultMeta(
    string RequestId,
    string DataSource,
    bool IsSynthetic,
    string? Provider,
    long DurationMs,
    string? CorrelationId = null,
    string? AuditId = null,
    string? ProviderRequestId = null,
    string? ProviderClientRequestId = null);

public sealed record ToolResultEnvelope
{
    public required bool Ok { get; init; }
    public required string Status { get; init; }
    public System.Text.Json.JsonElement? Data { get; init; }
    public ToolError? Error { get; init; }
    public ApprovalInfo? Approval { get; init; }
    public required ToolResultMeta Meta { get; init; }
}
