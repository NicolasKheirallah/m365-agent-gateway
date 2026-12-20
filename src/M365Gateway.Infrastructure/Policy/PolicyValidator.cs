using System.Globalization;
using System.Text.RegularExpressions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Policy;

public sealed record PolicyValidationResult(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool IsValid => Errors.Count == 0;
}

public static class PolicyValidator
{
    private static readonly HashSet<string> RateCategories =
        ToolCatalog.All.Select(t => t.RateLimitCategory).ToHashSet(StringComparer.Ordinal);

    public static PolicyValidationResult Validate(PolicyDocument doc)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (doc.SchemaVersion is not (1 or 2 or 3))
        {
            errors.Add("schemaVersion must be 1, 2 or 3.");
        }

        var allowedTools = doc.AllowedTools ?? [];
        var deniedTools = doc.DeniedTools ?? [];
        var allowedTenants = doc.AllowedTenants ?? [];
        var allowedModes = doc.AllowedAuthModes ?? [];
        var rules = new List<PolicyRule>();
        foreach (var candidate in doc.Rules ?? [])
        {
            if (candidate is null)
            {
                errors.Add("rules must not contain null entries.");
            }
            else
            {
                rules.Add(candidate);
            }
        }

        ValidatePatterns("allowedTools", allowedTools, errors, requireAtLeastOneMatch: true);
        ValidatePatterns("deniedTools", deniedTools, errors, requireAtLeastOneMatch: false);

        if (allowedTools.Count == 0)
        {
            warnings.Add("allowedTools is empty: this policy denies every tool.");
        }
        if (allowedTenants.Count == 0)
        {
            warnings.Add("allowedTenants is empty: this policy cannot allow any tenant.");
        }
        foreach (var tenant in allowedTenants)
        {
            if (string.IsNullOrWhiteSpace(tenant) || tenant.Length > 128 || tenant.Contains('*'))
            {
                errors.Add("allowedTenants entries must be explicit non-wildcard tenant IDs (1-128 characters).");
            }
        }
        if (DuplicateValues(allowedTenants))
        {
            errors.Add("allowedTenants contains duplicate entries.");
        }
        if (DuplicateValues(allowedTools) || DuplicateValues(deniedTools))
        {
            errors.Add("allowedTools and deniedTools must not contain duplicates.");
        }
        if (allowedModes.Count == 0)
        {
            errors.Add("allowedAuthModes must contain at least one authentication mode.");
        }
        if (allowedModes.Distinct().Count() != allowedModes.Count)
        {
            errors.Add("allowedAuthModes contains duplicate entries.");
        }
        if (doc.ApprovalTtlMinutes is < 1 or > 240)
        {
            errors.Add("approvalTtlMinutes must be between 1 and 240.");
        }

        var ruleIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id) || rule.Id.Length > 80 || rule.Id.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_')))
            {
                errors.Add("Every rule needs an id of 1-80 characters using letters, digits, '-' or '_'.");
            }
            else if (!ruleIds.Add(rule.Id))
            {
                errors.Add($"Rule id '{rule.Id}' is duplicated.");
            }

            ValidatePatterns($"rule '{rule.Id}'.tools", rule.Tools ?? [], errors, requireAtLeastOneMatch: true);
            if ((rule.Tools ?? []).Count == 0)
            {
                warnings.Add($"Rule '{rule.Id}' matches every tool name; this is intentionally broad.");
            }
            if ((rule.Operations ?? []).Count == 0 && rule.Effect == RuleEffect.Allow)
            {
                warnings.Add($"Allow rule '{rule.Id}' does not restrict operation; ensure write access is intended.");
            }
            if ((rule.Tools ?? []).Count == 0 && (rule.Tenants ?? []).Count == 0 && (rule.Users ?? []).Count == 0)
            {
                warnings.Add($"Rule '{rule.Id}' has no tool, tenant, or user restriction.");
            }

            ValidateUniqueEnums($"rule '{rule.Id}'.operations", rule.Operations, errors);
            ValidateUniqueEnums($"rule '{rule.Id}'.authModes", rule.AuthModes, errors);
            ValidateUniqueEnums($"rule '{rule.Id}'.riskLevels", rule.RiskLevels, errors);
            ValidateUniqueEnums($"rule '{rule.Id}'.dataSensitivities", rule.DataSensitivities, errors);

            foreach (var tenant in rule.Tenants ?? [])
            {
                if (string.IsNullOrWhiteSpace(tenant) || tenant.Contains('*'))
                {
                    errors.Add($"Rule '{rule.Id}' tenants must be explicit non-wildcard values.");
                }
            }
            foreach (var user in rule.Users ?? [])
            {
                if (string.IsNullOrWhiteSpace(user) || user.Length > 128)
                {
                    errors.Add($"Rule '{rule.Id}' users must be non-empty identifiers.");
                }
            }
            if (rule.Groups is not null)
            {
                if (rule.Groups.Count == 0)
                {
                    errors.Add($"Rule '{rule.Id}' groups must not be empty; omit the field to match any user.");
                }
                if (rule.Groups.Count > 50)
                {
                    errors.Add($"Rule '{rule.Id}' groups may name at most 50 groups.");
                }
                foreach (var group in rule.Groups)
                {
                    // Exact "D" form only: no braces, no spaces, so the value is the same string Entra puts in the token.
                    if (!PolicySchema.IsGroupObjectId(group))
                    {
                        errors.Add($"Rule '{rule.Id}' groups must be Entra group object IDs (GUIDs).");
                    }
                }
                if (rule.Groups.Any(g => g is not null) && DuplicateValues(rule.Groups.Where(g => g is not null).Select(g => g.ToLowerInvariant()).ToList()))
                {
                    errors.Add($"Rule '{rule.Id}' groups contains duplicate entries.");
                }
            }
            foreach (var prefix in rule.ResourcePrefixes ?? [])
            {
                if (string.IsNullOrWhiteSpace(prefix) || prefix.Length > 256 || prefix.Contains('*'))
                {
                    errors.Add($"Rule '{rule.Id}' resourcePrefixes must be literal prefixes without wildcards.");
                }
            }
            foreach (var window in rule.TimeWindowsUtc ?? [])
            {
                if (window is null)
                {
                    errors.Add($"Rule '{rule.Id}' timeWindowsUtc must not contain null entries.");
                    continue;
                }
                if (!TimeOnly.TryParseExact(window.Start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
                    !TimeOnly.TryParseExact(window.End, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) ||
                    start >= end)
                {
                    errors.Add($"Rule '{rule.Id}' has an invalid time window. Use HH:mm UTC with start earlier than end (no overnight windows).");
                }
            }
            ValidateRuleConstraints(rule, errors, warnings);

            if (rule.Effect == RuleEffect.Deny && (rule.Tools ?? []).Count == 0 && (rule.Operations ?? []).Count == 0 &&
                (rule.AuthModes ?? []).Count == 0 && (rule.RiskLevels ?? []).Count == 0 &&
                (rule.DataSensitivities ?? []).Count == 0 && (rule.Tenants ?? []).Count == 0 &&
                (rule.Users ?? []).Count == 0 && (rule.ResourcePrefixes ?? []).Count == 0 &&
                (rule.TimeWindowsUtc ?? []).Count == 0 && (rule.Groups ?? []).Count == 0)
            {
                warnings.Add($"Deny rule '{rule.Id}' is unconditional and denies every tool allowed by this policy.");
            }
        }

        var requiredVersion = PolicySchema.RequiredVersion(doc);
        if (doc.SchemaVersion < requiredVersion)
        {
            // Older engines must reject these documents rather than ignore the rules they do not understand.
            errors.Add(requiredVersion == 3
                ? "Rules that use groups require schemaVersion 3."
                : "Rules that use constraints or requireApproval require schemaVersion 2.");
        }

        var effectiveTools = ToolCatalog.All
            .Where(t => allowedTools.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, t.Name)))
            .Where(t => !deniedTools.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, t.Name)))
            .ToList();

        if (effectiveTools.Count > 0 && !rules.Any(r => r.Effect == RuleEffect.Allow))
        {
            warnings.Add("No allow rules are defined, so every request will be denied even though tools are listed.");
        }

        var rateLimits = doc.RateLimits;
        if (rateLimits is null)
        {
            errors.Add("rateLimits must be provided.");
        }
        else
        {
            foreach (var (category, value) in rateLimits)
            {
                if (!RateCategories.Contains(category))
                {
                    errors.Add($"rateLimits category '{category}' is not used by any catalog tool.");
                }
                if (value is < 1 or > 600)
                {
                    errors.Add($"rateLimits['{category}'] must be between 1 and 600 requests per minute.");
                }
            }
            foreach (var category in effectiveTools.Select(t => t.RateLimitCategory).Distinct())
            {
                if (!rateLimits.ContainsKey(category))
                {
                    errors.Add($"rateLimits must define category '{category}' because an allowed tool uses it.");
                }
            }
        }

        // Conflict warnings: surface allow rules whose catalog-tool scope is completely covered by a deny rule.
        foreach (var allow in rules.Where(r => r.Effect == RuleEffect.Allow))
        {
            foreach (var deny in rules.Where(r => r.Effect == RuleEffect.Deny))
            {
                if (RuleFullyCovers(deny, allow))
                {
                    warnings.Add($"Allow rule '{allow.Id}' is shadowed by deny rule '{deny.Id}' for the current catalog.");
                }
                else if (RuleOverlaps(deny, allow))
                {
                    warnings.Add($"Deny rule '{deny.Id}' overlaps allow rule '{allow.Id}'; deny takes precedence for matching requests.");
                }
            }
        }

        if (allowedModes.Count > 0 && !ToolCatalog.All.Where(t => effectiveTools.Contains(t)).Any(t => t.SupportedAuthenticationModes.Any(allowedModes.Contains)))
        {
            warnings.Add("No effective tool supports any allowed authentication mode.");
        }

        return new PolicyValidationResult(errors, warnings);
    }

    /// <summary>
    /// AGW-TOOL-003: a constraint may name only an argument that a tool in the rule's scope declares,
    /// and its form must match that argument's declared type. Constraints exist only on allow rules.
    /// </summary>
    private static void ValidateRuleConstraints(PolicyRule rule, List<string> errors, List<string> warnings)
    {
        var constraints = rule.Constraints;
        if (constraints is null || constraints.Count == 0) return;

        if (rule.Effect != RuleEffect.Allow)
        {
            errors.Add($"Rule '{rule.Id}' constraints are supported only on allow rules.");
        }

        var scope = ToolCatalog.All
            .Where(t => (rule.Tools ?? []).Count == 0 || AnyMatch(rule.Tools!, t.Name))
            .ToList();

        foreach (var (argument, constraint) in constraints)
        {
            if (constraint is null)
            {
                errors.Add($"Rule '{rule.Id}' constraint on '{argument}' must not be null.");
                continue;
            }

            var declaring = scope.Where(t => t.Constraints.Any(d => d.Argument == argument)).ToList();
            if (declaring.Count == 0)
            {
                errors.Add($"Rule '{rule.Id}' constrains '{argument}', which no tool in its scope declares as constrainable.");
                continue;
            }

            var types = declaring.Select(t => t.Constraints.First(d => d.Argument == argument).Type).Distinct().ToList();
            if (types.Count > 1)
            {
                errors.Add($"Rule '{rule.Id}' constraint on '{argument}' matches tools that declare it with different types.");
                continue;
            }

            if (declaring.Count < scope.Count)
            {
                warnings.Add($"Rule '{rule.Id}' constraint on '{argument}' applies only to tools that declare it; other tools in its scope are not matched.");
            }

            ValidateConstraintForm(rule.Id, argument, types[0], constraint, errors);
        }
    }

    private static void ValidateConstraintForm(string ruleId, string argument, ToolConstraintType type, ArgumentConstraint constraint, List<string> errors)
    {
        var prefix = $"Rule '{ruleId}' constraint on '{argument}'";
        switch (type)
        {
            case ToolConstraintType.Recipients:
                if (constraint.Allow is not null || constraint.MaxDays is not null)
                {
                    errors.Add($"{prefix} must use the recipients form: domains with an optional max.");
                }
                if (constraint.Domains is null || constraint.Domains.Count is < 1 or > 50)
                {
                    errors.Add($"{prefix} needs between 1 and 50 domains.");
                }
                else
                {
                    if (constraint.Domains.Any(d => !PlainDomain.IsMatch(d ?? string.Empty)))
                    {
                        errors.Add($"{prefix} domains must be plain domain names (ASCII letters, digits, hyphens and dots).");
                    }
                    if (constraint.Domains.Select(d => (d ?? string.Empty).ToLowerInvariant()).Distinct(StringComparer.Ordinal).Count() != constraint.Domains.Count)
                    {
                        errors.Add($"{prefix} domains must not repeat.");
                    }
                }
                if (constraint.Max is not null && (constraint.Max < 1 || constraint.Max > 5))
                {
                    errors.Add($"{prefix} max must be between 1 and 5.");
                }
                break;

            case ToolConstraintType.Identifier:
                if (constraint.Domains is not null || constraint.Max is not null || constraint.MaxDays is not null)
                {
                    errors.Add($"{prefix} must use the identifier form: an allow list.");
                }
                if (constraint.Allow is null || constraint.Allow.Count is < 1 or > 50)
                {
                    errors.Add($"{prefix} needs an allow list of between 1 and 50 values.");
                }
                else
                {
                    if (constraint.Allow.Any(v => !IdentifierToken.IsMatch(v ?? string.Empty)))
                    {
                        errors.Add($"{prefix} allow values must be 1-512 printable ASCII characters with no spaces.");
                    }
                    if (constraint.Allow.Distinct(StringComparer.Ordinal).Count() != constraint.Allow.Count)
                    {
                        errors.Add($"{prefix} allow values must not repeat.");
                    }
                }
                break;

            case ToolConstraintType.DateSpan:
                if (constraint.Domains is not null || constraint.Max is not null || constraint.Allow is not null)
                {
                    errors.Add($"{prefix} must use the date span form: maxDays.");
                }
                if (constraint.MaxDays is null || constraint.MaxDays < 1 || constraint.MaxDays > 366)
                {
                    errors.Add($"{prefix} maxDays must be between 1 and 366 days.");
                }
                break;

            default:
                errors.Add($"{prefix} uses an unsupported argument type.");
                break;
        }
    }

    private static readonly Regex PlainDomain =
        new(@"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\z", RegexOptions.CultureInvariant);

    private static readonly Regex IdentifierToken =
        new(@"^[\x21-\x7E]{1,512}\z", RegexOptions.CultureInvariant);

    private static bool RuleFullyCovers(PolicyRule deny, PolicyRule allow)
    {
        // A conservative sufficient condition: deny has no narrowing dimension other than tools
        // and its tool scope matches every allow-tool pattern string-for-string or covers all tools.
        if ((deny.Operations ?? []).Count > 0 || (deny.AuthModes ?? []).Count > 0 || (deny.RiskLevels ?? []).Count > 0 ||
            (deny.DataSensitivities ?? []).Count > 0 || (deny.Tenants ?? []).Count > 0 || (deny.Users ?? []).Count > 0 ||
            (deny.ResourcePrefixes ?? []).Count > 0 || (deny.TimeWindowsUtc ?? []).Count > 0)
        {
            return false;
        }

        var denyTools = deny.Tools ?? [];
        var allowTools = allow.Tools ?? [];
        return ToolCatalog.All
            .Where(t => allowTools.Count == 0 || AnyMatch(allowTools, t.Name))
            .All(t => denyTools.Count > 0 && AnyMatch(denyTools, t.Name));
    }

    private static bool RuleOverlaps(PolicyRule deny, PolicyRule allow)
    {
        static bool Overlaps<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) where T : struct, Enum =>
            a is null || b is null || a.Count == 0 || b.Count == 0 || a.Intersect(b).Any();

        static bool StringsOverlap(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
        {
            if (a is null || b is null || a.Count == 0 || b.Count == 0) return true;
            return ToolCatalog.All.Any(t => t.Name is var n && AnyMatch(a, n) && AnyMatch(b, n));
        }

        return StringsOverlap(deny.Tools, allow.Tools) &&
               Overlaps(deny.Operations, allow.Operations) &&
               Overlaps(deny.AuthModes, allow.AuthModes) &&
               Overlaps(deny.RiskLevels, allow.RiskLevels) &&
               Overlaps(deny.DataSensitivities, allow.DataSensitivities) &&
               ((deny.Tenants ?? []).Count == 0 || (allow.Tenants ?? []).Count == 0 || (deny.Tenants ?? []).Intersect(allow.Tenants ?? []).Any()) &&
               ((deny.Users ?? []).Count == 0 || (allow.Users ?? []).Count == 0 || (deny.Users ?? []).Intersect(allow.Users ?? []).Any());
    }

    private static bool AnyMatch(IEnumerable<string> patterns, string value) =>
        patterns.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, value));

    private static void ValidatePatterns(string field, IReadOnlyList<string> patterns, List<string> errors, bool requireAtLeastOneMatch)
    {
        foreach (var pattern in patterns)
        {
            if (!PolicyToolPatterns.IsValidPattern(pattern))
            {
                errors.Add($"{field}: invalid pattern '{pattern}'. Only exact names, '*', and a trailing '*' wildcard are supported.");
                continue;
            }
            if (requireAtLeastOneMatch && !ToolCatalog.All.Any(t => PolicyToolPatterns.Matches(pattern, t.Name)))
            {
                errors.Add($"{field}: pattern '{pattern}' does not match any catalog tool.");
            }
        }
    }

    private static void ValidateUniqueEnums<T>(string field, IReadOnlyList<T>? values, List<string> errors) where T : struct, Enum
    {
        if (values is null) return;
        if (values.Distinct().Count() != values.Count) errors.Add($"{field} contains duplicate entries.");
        if (values.Any(v => !Enum.IsDefined(v))) errors.Add($"{field} contains an undefined value.");
    }

    private static bool DuplicateValues(IReadOnlyList<string> values) =>
        values.Distinct(StringComparer.Ordinal).Count() != values.Count;
}
