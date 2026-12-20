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
    /// <summary>
    /// The application permission that scopes an app-only token to the sites an administrator granted (AGW-SPO-003).
    /// Microsoft documents that it needs per-site grants in SharePoint Online and is admin-consented.
    /// </summary>
    public const string SitesSelectedPermission = "Sites.Selected";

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
/// Label that tells clients what kind of text a tool result carries (AGW-TOOL-004). It is declared per
/// tool in the reviewed catalog and returned as <c>meta.contentTrust</c>. It is a label for clients only:
/// it does not prevent prompt injection, and the gateway never alters or filters the content it labels.
/// Use the presets; the vocabulary is closed so clients can branch on it.
/// </summary>
public sealed record ToolContentTrust(string Level, string Source)
{
    /// <summary>The result carries text that people or other principals in the tenant wrote.</summary>
    public const string UntrustedLevel = "untrusted";

    /// <summary>The result carries only identifiers, timestamps, counts and enumerated values; no free text written by others.</summary>
    public const string StructuredLevel = "structured";

    /// <summary>The text originates from tenant content such as mail subjects, file and site names, or calendar subjects.</summary>
    public const string TenantContentSource = "tenant-content";

    /// <summary>The values were produced by the Microsoft 365 service, such as message identifiers and submission times.</summary>
    public const string ServiceMetadataSource = "service-metadata";

    public static readonly ToolContentTrust UntrustedTenantContent = new(UntrustedLevel, TenantContentSource);
    public static readonly ToolContentTrust StructuredServiceMetadata = new(StructuredLevel, ServiceMetadataSource);
}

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

    /// <summary>
    /// Reviewed label for the text this tool returns (AGW-TOOL-004). Required, with no default, so a new
    /// catalog entry cannot omit it. The value is chosen by review, never inferred from the response data.
    /// </summary>
    public required ToolContentTrust ContentTrust { get; init; }

    /// <summary>
    /// Whether this tool may run on an application connection that uses <c>Sites.Selected</c> (AGW-SPO-003). False hides
    /// the tool from tools/list and refuses it on such connections. True means the operation is not documented as
    /// unsupported with Sites.Selected. For the three reviewed reads, the Microsoft permission tables do not list
    /// Sites.Selected at all, so their support is unconfirmed (docs/research/MICROSOFT_PERMISSIONS.md).
    /// </summary>
    public bool SupportsSitesSelected { get; init; }

    /// <summary>
    /// True when the tool exists only while <c>Gateway:FileText:Enabled</c> is set (AGW-SPO-005). It is then hidden from
    /// tools/list and refused, and no default agent or policy assigns it.
    /// </summary>
    public bool RequiresFileTextEnabled { get; init; }

    /// <summary>
    /// True when the tool exists only while <c>Gateway:FileWrite:Enabled</c> is set (AGW-SPO-006). It is then hidden from
    /// tools/list and refused, and no default agent or policy assigns it.
    /// </summary>
    public bool RequiresFileWriteEnabled { get; init; }

    /// <summary>True when the tool exists only while <c>Gateway:MailBody:Enabled</c> is set (AGW-TMO-007). It is then hidden from tools/list and refused.</summary>
    public bool RequiresMailBodyEnabled { get; init; }

    /// <summary>True when the tool exists only while <c>Gateway:WorkIq:Enabled</c> is set (AGW-WIQ-001). Hidden from tools/list and refused.</summary>
    public bool RequiresWorkIqEnabled { get; init; }

    /// <summary>
    /// True when the tool exists only while <c>Gateway:WorkIqRetrieve:Enabled</c> is set (AGW-WIQ-001). That flag needs
    /// <c>Gateway:WorkIq:Enabled</c> too, because the parent flag is checked first.
    /// </summary>
    public bool RequiresWorkIqRetrieveEnabled { get; init; }

    /// <summary>
    /// The longest string the output sanitizer keeps for this tool (AGW-SPO-005). Null keeps the default bound that
    /// applies to every other tool. The provider must itself stay within the bound it declares.
    /// </summary>
    public int? MaxOutputStringCharacters { get; init; }

    /// <summary>
    /// Deprecation and sunset metadata (AGW-TOOL-007). Null for a tool that is not deprecated. It describes the tool and
    /// changes nothing else: a deprecated tool keeps its contract, policy and approval behaviour, and the gateway does
    /// not refuse a tool on its sunset date.
    /// </summary>
    public ToolDeprecation? Deprecation { get; init; }

    /// <summary>
    /// The permissions the token must carry for this call. On an application connection that uses <c>Sites.Selected</c>,
    /// a supporting tool needs <c>Sites.Selected</c> in place of its declared application permissions. Per-site grants are
    /// set by an administrator in SharePoint Online and are not checked here.
    /// </summary>
    public IReadOnlyList<string> RequiredPermissionsFor(Auth.AuthenticationMode mode, bool sitesSelected) =>
        mode == Auth.AuthenticationMode.Application && sitesSelected && SupportsSitesSelected
            ? [ToolClassification.SitesSelectedPermission]
            : RequiredPermissionsFor(mode);

    public IReadOnlyList<string> RequiredPermissionsFor(Auth.AuthenticationMode mode) =>
        ToolClassification.IsDelegatedMode(mode)
            ? RequiredDelegatedPermissions
            : RequiredApplicationPermissions;
}

/// <summary>Deprecation of one catalogue tool (AGW-TOOL-007). Metadata for clients and reviewers only.</summary>
public sealed record ToolDeprecation
{
    /// <summary>The tool version that is deprecated. It must be the tool's current <see cref="ToolDefinition.Version"/>.</summary>
    public required string DeprecatedInVersion { get; init; }

    /// <summary>The planned removal date, when one has been set. Null means no sunset date is planned.</summary>
    public DateOnly? SunsetOn { get; init; }

    /// <summary>The catalogue tool that replaces this one. Null when no replacement exists.</summary>
    public string? ReplacedBy { get; init; }

    /// <summary>Why the tool is deprecated. Required.</summary>
    public required string Reason { get; init; }

    /// <summary>The metadata published in tools/list as <c>m365-gateway/deprecation</c>.</summary>
    public IReadOnlyDictionary<string, object?> ToMetadata() => new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["deprecatedInVersion"] = DeprecatedInVersion,
        ["sunsetOn"] = SunsetOn?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ["replacedBy"] = ReplacedBy,
        ["reason"] = Reason,
    };

    /// <summary>Errors in one tool's deprecation, checked against the whole catalogue. Empty when the tool is not deprecated.</summary>
    public static IReadOnlyList<string> Validate(ToolDefinition tool, IReadOnlyCollection<ToolDefinition> catalog)
    {
        var deprecation = tool.Deprecation;
        if (deprecation is null) return [];

        var errors = new List<string>();
        if (deprecation.DeprecatedInVersion != tool.Version)
        {
            errors.Add($"Deprecation of '{tool.Name}' must name its current version {tool.Version}.");
        }
        if (string.IsNullOrWhiteSpace(deprecation.Reason))
        {
            errors.Add($"Deprecation of '{tool.Name}' requires a reason.");
        }
        if (deprecation.ReplacedBy is { } replacement)
        {
            var target = catalog.FirstOrDefault(t => t.Name == replacement);
            if (replacement == tool.Name)
            {
                errors.Add($"Deprecation of '{tool.Name}' cannot name the tool itself as its replacement.");
            }
            else if (target is null)
            {
                errors.Add($"Deprecation of '{tool.Name}' names replacement '{replacement}', which is not in the catalogue.");
            }
            else if (target.Deprecation is not null)
            {
                errors.Add($"Deprecation of '{tool.Name}' names replacement '{replacement}', which is itself deprecated.");
            }
        }
        return errors;
    }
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
    string? ProviderClientRequestId = null,
    ToolContentTrust? ContentTrust = null);

public sealed record ToolResultEnvelope
{
    public required bool Ok { get; init; }
    public required string Status { get; init; }
    public System.Text.Json.JsonElement? Data { get; init; }
    public ToolError? Error { get; init; }
    public ApprovalInfo? Approval { get; init; }
    public required ToolResultMeta Meta { get; init; }
}
