using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// The versioned registry cache for agent, connection and policy lookups (AGW-PERF-003). A cached read must never let a
/// revoked, disabled, rotated, expired or edited agent, connection or policy be used after the change commits. Database
/// triggers bump a registry version on every write to those tables, and each decision reads that version first.
/// </summary>
[Trait("Category", "Security")]
public sealed class RegistryCacheTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Columns whose change cannot alter an authorization decision. A trigger that omits them is intentional.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> ExemptColumns = new Dictionary<string, string[]>
    {
        ["Agents"] = ["LastUsedAt"],
        ["Connections"] = [],
        ["Policies"] = [],
    };

    [Fact]
    public async Task Every_column_of_the_registry_tables_is_covered_by_an_update_trigger_except_the_exempt_ones()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();

        foreach (var (table, exempt) in ExemptColumns)
        {
            var columns = await ColumnsAsync(connection, table);
            var triggerSql = await TriggerSqlAsync(connection, $"TR_{table}_RegistryVersion_Update");
            var covered = triggerSql.Split("UPDATE OF", 2)[1].Split(" ON ", 2)[0]
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var required = columns.Except(exempt, StringComparer.OrdinalIgnoreCase).ToArray();
            var missing = required.Except(covered, StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.True(missing.Length == 0, $"{table} columns without an update trigger: {string.Join(", ", missing)}");
        }
    }

    [Fact]
    public async Task Insert_and_delete_triggers_exist_for_every_registry_table()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var connection = scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Database.GetDbConnection();
        await connection.OpenAsync();

        foreach (var table in ExemptColumns.Keys)
        {
            foreach (var kind in new[] { "Insert", "Delete" })
            {
                Assert.NotEmpty(await TriggerSqlAsync(connection, $"TR_{table}_RegistryVersion_{kind}"));
            }
        }
    }

    [Fact]
    public async Task A_warm_read_with_no_registry_change_reuses_the_snapshot()
    {
        using var factory = new TestGatewayFactory();
        var cache = factory.Services.GetRequiredService<RegistryCache>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();

        var first = await cache.GetAsync(db, CancellationToken.None);
        var loadsAfterFirst = cache.Loads;
        var second = await cache.GetAsync(db, CancellationToken.None);

        Assert.Equal(first.Version, second.Version);
        Assert.Equal(loadsAfterFirst, cache.Loads);
    }

    [Fact]
    public async Task A_last_used_update_does_not_invalidate_the_snapshot()
    {
        using var factory = new TestGatewayFactory();
        var cache = factory.Services.GetRequiredService<RegistryCache>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await cache.GetAsync(db, CancellationToken.None);
        var loads = cache.Loads;

        var hash = AgentKeyService.HashKey(factory.AgentKey);
        var stamp = factory.Clock.GetUtcNow().UtcTicks;
        await db.Database.ExecuteSqlAsync($"UPDATE Agents SET LastUsedAt = {stamp} WHERE KeyHash = {hash}");

        var snapshot = await cache.GetAsync(db, CancellationToken.None);
        Assert.Equal(loads, cache.Loads);
        Assert.NotNull(snapshot.AgentByKeyHash(hash));
    }

    [Fact]
    public async Task A_write_made_outside_the_application_is_seen_by_the_next_read()
    {
        using var factory = new TestGatewayFactory();
        var cache = factory.Services.GetRequiredService<RegistryCache>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var hash = AgentKeyService.HashKey(factory.AgentKey);
        Assert.Equal(AgentStatus.Active, (await cache.GetAsync(db, CancellationToken.None)).AgentByKeyHash(hash)!.Status);

        await db.Database.ExecuteSqlAsync($"UPDATE Agents SET Status = {(int)AgentStatus.Revoked} WHERE KeyHash = {hash}");

        Assert.Equal(AgentStatus.Revoked, (await cache.GetAsync(db, CancellationToken.None)).AgentByKeyHash(hash)!.Status);
    }

    [Fact]
    public async Task A_revoked_agent_key_is_refused_on_the_next_request()
    {
        using var factory = new TestGatewayFactory();
        using var http = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(http, factory.AgentKey));

        await SetAgentStatusAsync(factory, factory.AgentKey, AgentStatus.Revoked);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http, factory.AgentKey));
    }

    [Fact]
    public async Task A_disabled_agent_key_is_refused_on_the_next_request()
    {
        using var factory = new TestGatewayFactory();
        using var http = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(http, factory.AgentKey));

        await SetAgentStatusAsync(factory, factory.AgentKey, AgentStatus.Disabled);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http, factory.AgentKey));
    }

    [Fact]
    public async Task A_rotated_key_is_refused_at_once_and_the_new_key_is_accepted()
    {
        using var factory = new TestGatewayFactory();
        using var http = factory.CreateClient();
        var newKey = AgentKeyService.GenerateAgentKey();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(http, factory.AgentKey));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var oldHash = AgentKeyService.HashKey(factory.AgentKey);
            var newHash = AgentKeyService.HashKey(newKey);
            await db.Database.ExecuteSqlAsync($"UPDATE Agents SET KeyHash = {newHash} WHERE KeyHash = {oldHash}");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http, factory.AgentKey));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(http, newKey));
    }

    [Fact]
    public async Task A_key_past_its_expiry_is_refused_as_the_clock_advances()
    {
        using var factory = new TestGatewayFactory();
        using var http = factory.CreateClient();
        // Warm the snapshot first, so the expiry written below reaches a request that already holds a cached copy.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(http, factory.AgentKey));

        var expires = factory.Clock.GetUtcNow().AddMinutes(1).UtcTicks;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var hash = AgentKeyService.HashKey(factory.AgentKey);
            await db.Database.ExecuteSqlAsync($"UPDATE Agents SET KeyExpiresAt = {expires} WHERE KeyHash = {hash}");
        }
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(http, factory.AgentKey));

        factory.Clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http, factory.AgentKey));
    }

    [Fact]
    public async Task A_disabled_connection_refuses_the_agent_key_on_the_next_request()
    {
        // The agent-key path rejects a disabled connection during authentication, before any tool is reached.
        using var factory = new TestGatewayFactory();
        using var http = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(http, factory.AgentKey));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            await db.Database.ExecuteSqlAsync($"UPDATE Connections SET Status = {(int)ConnectionStatus.Disabled}");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http, factory.AgentKey));
    }

    [Fact]
    public async Task A_deactivated_policy_stops_tool_calls_on_the_next_call()
    {
        using var factory = new TestGatewayFactory();
        await using var client = await ConnectAsync(factory);
        Assert.True((await CallAsync(client, "m365_user_profile")).Ok);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            await db.Database.ExecuteSqlAsync($"UPDATE Policies SET IsActive = 0");
        }

        var refused = await CallAsync(client, "m365_user_profile");
        Assert.False(refused.Ok);
        Assert.Equal("policy_unavailable", refused.Error?.Code);
    }

    [Fact]
    public async Task An_edited_policy_document_is_the_one_the_next_read_returns()
    {
        using var factory = new TestGatewayFactory();
        var cache = factory.Services.GetRequiredService<RegistryCache>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var policyId = (await cache.GetAsync(db, CancellationToken.None)).AgentByKeyHash(AgentKeyService.HashKey(factory.AgentKey))!.PolicyId;
        var before = (await cache.GetAsync(db, CancellationToken.None)).PolicyById(policyId)!.DocumentJson;

        await db.Database.ExecuteSqlAsync($"UPDATE Policies SET DocumentJson = {before + " "} WHERE Id = {policyId}");

        Assert.Equal(before + " ", (await cache.GetAsync(db, CancellationToken.None)).PolicyById(policyId)!.DocumentJson);
    }

    [Fact]
    public async Task A_deleted_agent_is_no_longer_found_by_its_key()
    {
        using var factory = new TestGatewayFactory();
        var cache = factory.Services.GetRequiredService<RegistryCache>();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var hash = AgentKeyService.HashKey(factory.ReadOnlyKey);
        Assert.NotNull((await cache.GetAsync(db, CancellationToken.None)).AgentByKeyHash(hash));

        await db.Database.ExecuteSqlAsync($"DELETE FROM Agents WHERE KeyHash = {hash}");

        Assert.Null((await cache.GetAsync(db, CancellationToken.None)).AgentByKeyHash(hash));
    }

    /// <summary>Sends an MCP initialize so the request passes through authentication and returns its status.</summary>
    private static async Task<HttpStatusCode> StatusAsync(HttpClient http, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"registry-test\",\"version\":\"1\"}}}",
                System.Text.Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    private static async Task SetAgentStatusAsync(TestGatewayFactory factory, string key, AgentStatus status)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var hash = AgentKeyService.HashKey(key);
        await db.Database.ExecuteSqlAsync($"UPDATE Agents SET Status = {(int)status} WHERE KeyHash = {hash}");
    }

    private static async Task<List<string>> ColumnsAsync(System.Data.Common.DbConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}')";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<string> TriggerSqlAsync(System.Data.Common.DbConnection connection, string name)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'trigger' AND name = $name";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$name";
        parameter.Value = name;
        command.Parameters.Add(parameter);
        return (await command.ExecuteScalarAsync() as string) ?? string.Empty;
    }

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {factory.AgentKey}",
            },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<ToolResultEnvelope> CallAsync(McpClient client, string tool)
    {
        var raw = await client.CallToolAsync(tool, new Dictionary<string, object?>());
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
               ?? throw new InvalidOperationException("MCP tool result did not deserialize as a gateway envelope.");
    }
}
