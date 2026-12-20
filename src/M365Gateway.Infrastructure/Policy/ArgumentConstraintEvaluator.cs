using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;

namespace M365Gateway.Infrastructure.Policy;

public enum ConstraintState
{
    /// <summary>The tool does not declare an argument the rule constrains, so the rule does not apply to it.</summary>
    NotApplicable,
    Satisfied,
    Violated,
    /// <summary>The argument is missing, the wrong JSON type, or malformed. The call is denied outright.</summary>
    NotEvaluable,
}

/// <summary>
/// Built-in meaning of argument constraints (AGW-TOOL-003). The rules in policies/rego/gateway.rego
/// mirror this file and the shared parity cases enforce that both engines agree.
/// </summary>
public static class ArgumentConstraintEvaluator
{
    // ASCII only, one '@', dotted domain, no trailing dot, no whitespace or display-name syntax.
    // \z (not $) so that a trailing newline cannot slip past the anchor.
    private static readonly Regex AddressPattern = new(
        @"^[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\z",
        RegexOptions.CultureInvariant);

    // RFC 3339 with an explicit offset, up to 7 fractional digits, years 1900-2199, offsets up to 14:00.
    // Kept narrow so that C# and OPA accept exactly the same strings: OPA rejects years outside about
    // 1678-2262, and DateTimeOffset rejects offsets beyond 14:00.
    private static readonly Regex DateTimePattern = new(
        @"^(19|20|21)[0-9]{2}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])T([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](\.[0-9]{1,7})?(Z|[+-]((0[0-9]|1[0-3]):[0-5][0-9]|14:00))\z",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Overall state of a rule's constraints. When <paramref name="details"/> is given, one entry per constrained
    /// argument is added for administrator explanations; the overall state is the same either way.
    /// </summary>
    public static ConstraintState Evaluate(
        ToolDefinition tool,
        PolicyRule rule,
        IReadOnlyDictionary<string, JsonElement>? arguments,
        List<PolicyConstraintCheck>? details = null)
    {
        var constraints = rule.Constraints;
        if (constraints is null || constraints.Count == 0)
        {
            return ConstraintState.Satisfied;
        }

        var undeclared = false;
        foreach (var argument in constraints.Keys)
        {
            if (tool.Constraints.Any(d => d.Argument == argument)) continue;
            undeclared = true;
            details?.Add(new PolicyConstraintCheck(argument, "undeclared", "not_applicable"));
        }
        if (undeclared)
        {
            return ConstraintState.NotApplicable;
        }

        var result = ConstraintState.Satisfied;
        foreach (var (argument, constraint) in constraints)
        {
            var descriptor = tool.Constraints.First(d => d.Argument == argument);
            var state = EvaluateArgument(descriptor, constraint ?? new ArgumentConstraint(), arguments);
            details?.Add(new PolicyConstraintCheck(argument, TypeName(descriptor.Type), StateName(state)));
            if (state == ConstraintState.NotEvaluable)
            {
                // Fail closed: one malformed argument makes the whole rule unevaluable.
                result = ConstraintState.NotEvaluable;
            }
            else if (state == ConstraintState.Violated && result == ConstraintState.Satisfied)
            {
                result = ConstraintState.Violated;
            }
        }
        return result;
    }

    private static string TypeName(ToolConstraintType type) => type switch
    {
        ToolConstraintType.Recipients => "recipients",
        ToolConstraintType.Identifier => "identifier",
        ToolConstraintType.DateSpan => "dateSpan",
        _ => type.ToString(),
    };

    private static string StateName(ConstraintState state) => state switch
    {
        ConstraintState.Satisfied => "satisfied",
        ConstraintState.Violated => "violated",
        ConstraintState.NotEvaluable => "malformed",
        ConstraintState.NotApplicable => "not_applicable",
        _ => state.ToString(),
    };

    private static ConstraintState EvaluateArgument(
        ToolConstraintDescriptor descriptor,
        ArgumentConstraint constraint,
        IReadOnlyDictionary<string, JsonElement>? arguments) => descriptor.Type switch
    {
        ToolConstraintType.Recipients => EvaluateRecipients(descriptor.Argument, constraint, arguments),
        ToolConstraintType.Identifier => EvaluateIdentifier(descriptor.Argument, constraint, arguments),
        ToolConstraintType.DateSpan => EvaluateDateSpan(descriptor, constraint, arguments),
        _ => ConstraintState.NotEvaluable,
    };

    private static ConstraintState EvaluateRecipients(string argument, ArgumentConstraint constraint, IReadOnlyDictionary<string, JsonElement>? arguments)
    {
        if (!TryGet(arguments, argument, out var value) || value.ValueKind != JsonValueKind.Array) return ConstraintState.NotEvaluable;
        var count = value.GetArrayLength();
        if (count == 0) return ConstraintState.NotEvaluable;

        var domains = new List<string>(count);
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) return ConstraintState.NotEvaluable;
            var address = item.GetString();
            if (address is null || !AddressPattern.IsMatch(address)) return ConstraintState.NotEvaluable;
            domains.Add(address[(address.IndexOf('@') + 1)..]);
        }

        var allowed = constraint.Domains ?? Array.Empty<string>();
        foreach (var domain in domains)
        {
            if (!allowed.Any(d => string.Equals(d, domain, StringComparison.OrdinalIgnoreCase)))
            {
                return ConstraintState.Violated;
            }
        }
        if (constraint.Max is int max && count > max) return ConstraintState.Violated;
        return ConstraintState.Satisfied;
    }

    private static ConstraintState EvaluateIdentifier(string argument, ArgumentConstraint constraint, IReadOnlyDictionary<string, JsonElement>? arguments)
    {
        if (!TryGet(arguments, argument, out var value) || value.ValueKind != JsonValueKind.String) return ConstraintState.NotEvaluable;
        var text = value.GetString();
        if (string.IsNullOrEmpty(text)) return ConstraintState.NotEvaluable;
        var allowed = constraint.Allow ?? Array.Empty<string>();
        return allowed.Contains(text, StringComparer.Ordinal) ? ConstraintState.Satisfied : ConstraintState.Violated;
    }

    private static ConstraintState EvaluateDateSpan(ToolConstraintDescriptor descriptor, ArgumentConstraint constraint, IReadOnlyDictionary<string, JsonElement>? arguments)
    {
        if (descriptor.EndArgument is null) return ConstraintState.NotEvaluable;
        if (!TryGet(arguments, descriptor.Argument, out var startValue) || !TryParseDate(startValue, out var start)) return ConstraintState.NotEvaluable;
        if (!TryGet(arguments, descriptor.EndArgument, out var endValue) || !TryParseDate(endValue, out var end)) return ConstraintState.NotEvaluable;
        if (constraint.MaxDays is not int maxDays || maxDays < 1) return ConstraintState.Violated;

        var span = end.UtcTicks - start.UtcTicks;
        if (span < 0) return ConstraintState.Violated;
        return span > (long)maxDays * TimeSpan.TicksPerDay ? ConstraintState.Violated : ConstraintState.Satisfied;
    }

    private static bool TryParseDate(JsonElement value, out DateTimeOffset result)
    {
        result = default;
        if (value.ValueKind != JsonValueKind.String) return false;
        var text = value.GetString();
        return text is not null &&
               DateTimePattern.IsMatch(text) &&
               DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static bool TryGet(IReadOnlyDictionary<string, JsonElement>? arguments, string name, out JsonElement value)
    {
        if (arguments is not null && arguments.TryGetValue(name, out value)) return true;
        value = default;
        return false;
    }
}
