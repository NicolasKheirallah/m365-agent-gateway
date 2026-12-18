using System.Collections.Concurrent;
using System.Text.Json;
using M365Gateway.Core.Providers;
using NJsonSchema;
using NJsonSchema.Validation;

namespace M365Gateway.Infrastructure.Tools;

public sealed record SchemaValidationResult(bool IsValid, string? Error)
{
    public static readonly SchemaValidationResult Success = new(true, null);
}

/// <summary>
/// JSON Schema validation for tool inputs and provider outputs. It never echoes argument
/// values into validation errors.
/// </summary>
public static class JsonSchemaValidation
{
    private static readonly ConcurrentDictionary<string, JsonSchema> Cache = new(StringComparer.Ordinal);
    private static readonly JsonSchemaValidatorSettings ValidationSettings = new()
    {
        PropertyStringComparer = StringComparer.Ordinal,
    };

    public static SchemaValidationResult Validate(string schemaJson, JsonElement instance)
    {
        JsonSchema schema;
        try
        {
            schema = Cache.GetOrAdd(schemaJson, static text => JsonSchema.FromJsonAsync(text).GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            return new SchemaValidationResult(false, "The schema for this tool is invalid. Contact the gateway administrator.");
        }

        try
        {
            var errors = schema.Validate(instance.GetRawText(), ValidationSettings);
            if (errors.Count == 0)
            {
                return SchemaValidationResult.Success;
            }

            var messages = new List<string>();
            foreach (var error in errors.Take(4))
            {
                var path = string.IsNullOrWhiteSpace(error.Path) ? "/" : error.Path;
                messages.Add($"{path} failed [{error.Kind}]");
            }
            var detail = string.Join("; ", messages);
            return new SchemaValidationResult(false, $"Argument validation failed: {detail}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return new SchemaValidationResult(false, "The argument could not be validated against the tool schema.");
        }
    }

    public static void EnsureValidToolOutput(Core.Tools.ToolDefinition tool, JsonElement data)
    {
        if (string.IsNullOrWhiteSpace(tool.OutputSchema))
        {
            throw new ProviderException("invalid_provider_response", "The tool has no output contract; refusing an unvalidated response.");
        }

        var check = Validate(tool.OutputSchema, data);
        if (!check.IsValid)
        {
            throw new ProviderException("invalid_provider_response", "The provider response did not match the tool output contract.");
        }
    }
}
