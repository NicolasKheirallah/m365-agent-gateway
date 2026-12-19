using System.Text.Json;
using M365Gateway.Core.Tools;

namespace M365Gateway.Infrastructure.Policy;

/// <summary>
/// Extracts only the values a tool declares as constrainable. Message bodies and other undeclared
/// arguments never reach a policy engine, including the OPA decision point.
/// </summary>
public static class ToolConstraintArguments
{
    public static IReadOnlyDictionary<string, JsonElement> Extract(ToolDefinition tool, JsonElement arguments)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (arguments.ValueKind != JsonValueKind.Object) return values;

        foreach (var descriptor in tool.Constraints)
        {
            AddIfPresent(values, arguments, descriptor.Argument);
            if (descriptor.EndArgument is not null)
            {
                AddIfPresent(values, arguments, descriptor.EndArgument);
            }
        }
        return values;
    }

    private static void AddIfPresent(Dictionary<string, JsonElement> values, JsonElement arguments, string name)
    {
        if (arguments.TryGetProperty(name, out var value))
        {
            values[name] = value.Clone();
        }
    }
}
