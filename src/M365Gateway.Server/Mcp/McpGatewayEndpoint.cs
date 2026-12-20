using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Infrastructure.RateLimiting;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace M365Gateway.Server.Mcp;

public static class McpGatewayEndpoint
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions MetaOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static IServiceCollection AddGatewayMcp(this IServiceCollection services)
    {
        var mcp = services.AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "m365-agent-gateway",
                    Title = "Microsoft 365 Agent Gateway",
                    Version = "0.1.0-alpha",
                };
                options.ServerInstructions =
                    "Use only the tools listed for your authenticated agent. Tools return a structured envelope with " +
                    "status, data or error, and provenance meta. Write tools return approval_required before execution: " +
                    "a human must approve the exact operation, and only an identical retry after approval is consumed. " +
                    "Never claim a pending or denied write succeeded. Mock responses are synthetic and are never live Microsoft 365 data.";
                options.Handlers.ListToolsHandler = ListToolsAsync;
                options.Handlers.CallToolHandler = CallToolAsync;
            })
            .WithHttpTransport(transport =>
            {
                transport.Stateless = true;
            });
        mcp.AddAuthorizationFilters();
        return services;
    }

    private static async ValueTask<ListToolsResult> ListToolsAsync(
        RequestContext<ListToolsRequestParams> context,
        CancellationToken cancellationToken)
    {
        var principal = ResolvePrincipal(context.Services);
        if (principal is null || context.Services is null)
        {
            return new ListToolsResult { Tools = [] };
        }

        var pipeline = context.Services.GetRequiredService<IToolExecutionPipeline>();
        var tools = await pipeline.ListVisibleToolsAsync(principal, cancellationToken);
        return new ListToolsResult { Tools = tools.Select(ToProtocolTool).ToList() };
    }

    private static async ValueTask<CallToolResult> CallToolAsync(
        RequestContext<CallToolRequestParams> context,
        CancellationToken cancellationToken)
    {
        var services = context.Services;
        if (services is null)
        {
            return ToCallToolResult(ErrorEnvelope(ToolResultStatuses.InternalError, new ToolError("internal_error", "The gateway request scope is unavailable."), "gateway_internal", null, contentTrust: ContentTrustFor(context.Params?.Name ?? string.Empty)));
        }
        var principal = ResolvePrincipal(services);
        var httpContext = services.GetService<IHttpContextAccessor>()?.HttpContext;
        var correlation = httpContext?.Request.Headers["X-Correlation-Id"].FirstOrDefault();
        var toolName = context.Params.Name ?? string.Empty;
        ToolResultEnvelope envelope;

        if (principal is null)
        {
            envelope = ErrorEnvelope(
                ToolResultStatuses.AuthenticationError,
                new ToolError("unauthenticated", "An authenticated agent identity is required."),
                "authentication_error", correlation, contentTrust: ContentTrustFor(toolName));
        }
        else
        {
            try
            {
                var arguments = BuildArguments(context.Params.Arguments);
                var pipeline = services.GetRequiredService<IToolExecutionPipeline>();
                var limiter = services.GetRequiredService<IAgentConcurrencyLimiter>();
                if (!limiter.TryAcquire(principal.AgentId ?? string.Empty, out var lease))
                {
                    envelope = ErrorEnvelope(
                        ToolResultStatuses.RateLimited,
                        new ToolError("agent_concurrency_limited", "Too many concurrent tool calls for this agent. Wait for an in-flight call to complete and retry.", "rate_limit", new Dictionary<string, string> { ["retryAfterSeconds"] = "1" }),
                        "rate_limit", correlation, contentTrust: ContentTrustFor(toolName));
                }
                else
                {
                    using (lease)
                    {
                        envelope = await pipeline.ExecuteAsync(principal, toolName, arguments, correlation, cancellationToken);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                envelope = ErrorEnvelope(ToolResultStatuses.Cancelled, new ToolError("cancelled", "The tool call was cancelled."), null, correlation, contentTrust: ContentTrustFor(toolName));
            }
            catch (Exception ex)
            {
                var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("McpCallTool");
                logger.LogError("Gateway pipeline failure for tool {Tool}: {ErrorType}", toolName.Length > 100 ? toolName[..100] : toolName, ex.GetType().Name);
                envelope = ErrorEnvelope(ToolResultStatuses.InternalError, new ToolError("internal_error", "The gateway could not complete the request safely. No write was attempted."), "gateway_internal", correlation, contentTrust: ContentTrustFor(toolName));
            }
        }

        return ToCallToolResult(envelope);
    }

    private static CallToolResult ToCallToolResult(ToolResultEnvelope envelope)
    {
        var json = JsonSerializer.Serialize(envelope, SerializerOptions);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = json }],
            StructuredContent = JsonSerializer.SerializeToElement(envelope, SerializerOptions),
            IsError = envelope.Status is not (ToolResultStatuses.Completed or ToolResultStatuses.ApprovalRequired),
        };
    }

    private static GatewayPrincipal? ResolvePrincipal(IServiceProvider? requestServices) =>
        requestServices?.GetService<IHttpContextAccessor>()?.HttpContext?.Items[GatewayPrincipalContext.ItemKey] as GatewayPrincipal;

    private static JsonElement BuildArguments(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return JsonSerializer.SerializeToElement(new Dictionary<string, object?>());
        }
        return JsonSerializer.SerializeToElement(arguments, SerializerOptions);
    }

    private static ToolResultEnvelope ErrorEnvelope(
        string status, ToolError error, string? category, string? correlation, ToolContentTrust? contentTrust = null)
    {
        return new ToolResultEnvelope
        {
            Ok = false,
            Status = status,
            Error = error,
            Meta = new ToolResultMeta(
                "req_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),
                "gateway",
                false,
                null,
                0,
                correlation,
                null,
                ContentTrust: contentTrust),
        };
    }

    /// <summary>The reviewed content-trust label for a catalog tool name; null for any other name (AGW-TOOL-004).</summary>
    private static ToolContentTrust? ContentTrustFor(string toolName) =>
        ToolCatalog.TryGet(toolName, out var definition) ? definition.ContentTrust : null;

    private static Tool ToProtocolTool(ToolDefinition tool)
    {
        var meta = new JsonObject
        {
            ["m365-gateway/requiredDelegatedPermissions"] = ToNode(tool.RequiredDelegatedPermissions),
            ["m365-gateway/requiredApplicationPermissions"] = ToNode(tool.RequiredApplicationPermissions),
            ["m365-gateway/supportedAuthenticationModes"] = ToNode(tool.SupportedAuthenticationModes),
            ["m365-gateway/operation"] = tool.Operation.ToString(),
            ["m365-gateway/risk"] = tool.Risk.ToString(),
            ["m365-gateway/dataSensitivity"] = tool.DataSensitivity.ToString(),
            ["m365-gateway/requiresApproval"] = tool.RequiresApproval,
            ["m365-gateway/provider"] = tool.Provider,
            ["m365-gateway/toolVersion"] = tool.Version,
        };
        if (tool.Deprecation is not null)
        {
            // AGW-TOOL-007: present only for a deprecated tool, so the tools/list output of every other tool is unchanged.
            meta["m365-gateway/deprecation"] = ToNode(tool.Deprecation.ToMetadata());
        }
        return new Tool
        {
            Name = tool.Name,
            Title = tool.Title,
            Description = tool.Description,
            InputSchema = ParseSchema(tool.InputSchema),
            OutputSchema = BuildEnvelopeOutputSchema(tool.OutputSchema),
            Annotations = new ToolAnnotations
            {
                Title = tool.Title,
                ReadOnlyHint = tool.Operation == ToolOperation.Read,
                DestructiveHint = tool.Operation == ToolOperation.Write,
                IdempotentHint = tool.Operation == ToolOperation.Read,
                OpenWorldHint = true,
            },
            Meta = meta,
        };
    }

    private static JsonNode ToNode<T>(T value) =>
        JsonSerializer.SerializeToNode(value, MetaOptions) ?? JsonValue.Create((string?)null)!;

    private static JsonElement ParseSchema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Wraps the internal data contract in the gateway's public result envelope so MCP
    /// structuredContent always conforms to the published outputSchema.
    /// </summary>
    private static JsonElement BuildEnvelopeOutputSchema(string? dataSchemaJson)
    {
        JsonNode dataSchema = dataSchemaJson is null
            ? new JsonObject { ["type"] = "object" }
            : JsonNode.Parse(dataSchemaJson) ?? new JsonObject { ["type"] = "object" };
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("ok", "status", "meta"),
            ["properties"] = new JsonObject
            {
                ["ok"] = new JsonObject { ["type"] = "boolean" },
                ["status"] = new JsonObject { ["type"] = "string" },
                ["data"] = dataSchema.DeepClone(),
                ["error"] = new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray("code", "message"),
                    ["properties"] = new JsonObject
                    {
                        ["code"] = new JsonObject { ["type"] = "string" },
                        ["message"] = new JsonObject { ["type"] = "string" },
                        ["category"] = new JsonObject { ["type"] = "string" },
                        ["details"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["additionalProperties"] = new JsonObject { ["type"] = "string" },
                        },
                    },
                },
                ["approval"] = new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray("approvalId", "status", "expiresAt", "reason"),
                    ["properties"] = new JsonObject
                    {
                        ["approvalId"] = new JsonObject { ["type"] = "string" },
                        ["status"] = new JsonObject { ["type"] = "string" },
                        ["expiresAt"] = new JsonObject { ["type"] = "string" },
                        ["reason"] = new JsonObject { ["type"] = "string" },
                    },
                },
                ["meta"] = new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray("requestId", "dataSource", "isSynthetic", "durationMs", "contentTrust"),
                    ["properties"] = new JsonObject
                    {
                        ["requestId"] = new JsonObject { ["type"] = "string" },
                        ["dataSource"] = new JsonObject { ["type"] = "string" },
                        ["isSynthetic"] = new JsonObject { ["type"] = "boolean" },
                        ["provider"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                        ["durationMs"] = new JsonObject { ["type"] = "integer" },
                        ["correlationId"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                        ["auditId"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                        ["contentTrust"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["required"] = new JsonArray("level", "source"),
                            ["properties"] = new JsonObject
                            {
                                ["level"] = new JsonObject
                                {
                                    ["type"] = "string",
                                    ["enum"] = new JsonArray(ToolContentTrust.UntrustedLevel, ToolContentTrust.StructuredLevel),
                                },
                                ["source"] = new JsonObject
                                {
                                    ["type"] = "string",
                                    ["enum"] = new JsonArray(ToolContentTrust.TenantContentSource, ToolContentTrust.ServiceMetadataSource),
                                },
                            },
                        },
                    },
                },
            },
        };
        // JSON Schema local references such as "#/$defs/mailMetadata" resolve against the root of
        // the published schema. The data contract is nested under properties.data in the envelope,
        // so hoist its root definitions to the envelope root; otherwise SDK validators (for example
        // the official TypeScript client) fail to compile output schemas.
        if (dataSchema is JsonObject dataObject)
        {
            foreach (var keyword in new[] { "$defs", "definitions" })
            {
                if (dataObject[keyword] is { } definitions)
                {
                    dataObject.Remove(keyword);
                    schema[keyword] = definitions.DeepClone();
                    (schema["properties"]?["data"] as JsonObject)?.Remove(keyword);
                }
            }
        }
        using var document = JsonDocument.Parse(schema.ToJsonString());
        return document.RootElement.Clone();
    }
}
