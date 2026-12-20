using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Agent owner and backup owner bound to Entra object IDs (AGW-AGT-004). Both are optional and sit beside the free-text
/// owner, which is kept. Object IDs are validated as GUIDs and stored in canonical form. They grant no rights: a token
/// for the owner's object ID, with no admin role, is still refused on admin routes.
/// </summary>
[Trait("Category", "Security")]
public sealed class AgentOwnerBindingTests
{
    private const string OwnerId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string BackupId = "7c9e6679-7425-40de-944b-e07fc1f90ae7";

    private static object AgentBody(string name, string? owner = "Ops team", string? ownerObjectId = null, string? backupOwnerObjectId = null) => new
    {
        name,
        description = "Owner binding test agent.",
        owner,
        clientType = "mcp-client",
        connectionId = DevDataSeeder.MockConnectionId,
        policyId = "pol_read_only",
        allowedTools = new[] { "m365_user_profile" },
        allowedTenants = Array.Empty<string>(),
        ownerObjectId,
        backupOwnerObjectId,
    };

    /// <summary>Update body. Keys passed in <paramref name="extra"/> are sent; keys not passed are omitted from the request.</summary>
    private static Dictionary<string, object?> UpdateBody(string owner, params (string Key, object? Value)[] extra)
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = "Owned agent",
            ["owner"] = owner,
            ["policyId"] = "pol_read_only",
            ["allowedTools"] = new[] { "m365_user_profile" },
            ["allowedTenants"] = Array.Empty<string>(),
        };
        foreach (var (key, value) in extra) body[key] = value;
        return body;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static async Task<string> ErrorsAsync(HttpResponseMessage response)
    {
        var body = await ReadAsync(response);
        return string.Join(" | ", body.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Create_stores_canonical_owner_and_backup_object_ids_and_keeps_the_free_text_owner()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();

        using var response = await admin.PostAsJsonAsync("/api/admin/agents",
            AgentBody("Owned agent", owner: "Ops team", ownerObjectId: OwnerId.ToUpperInvariant(), backupOwnerObjectId: " " + BackupId + " "));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var agent = (await ReadAsync(response)).GetProperty("agent");
        Assert.Equal("Ops team", agent.GetProperty("owner").GetString());
        Assert.Equal(OwnerId, agent.GetProperty("ownerObjectId").GetString());
        Assert.Equal(BackupId, agent.GetProperty("backupOwnerObjectId").GetString());
    }

    [Fact]
    public async Task Owner_object_ids_are_optional_and_null_when_not_given()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();

        using var created = await admin.PostAsJsonAsync("/api/admin/agents", AgentBody("Unbound agent"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var agentId = (await ReadAsync(created)).GetProperty("agent").GetProperty("id").GetString()!;

        using var fetched = await admin.GetAsync($"/api/admin/agents/{agentId}");
        var agent = await ReadAsync(fetched);
        Assert.Equal(JsonValueKind.Null, agent.GetProperty("ownerObjectId").ValueKind);
        Assert.Equal(JsonValueKind.Null, agent.GetProperty("backupOwnerObjectId").ValueKind);
        Assert.Equal("Ops team", agent.GetProperty("owner").GetString());
    }

    [Fact]
    public async Task Invalid_or_inconsistent_owner_object_ids_are_refused_and_name_the_field()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();

        using var notGuid = await admin.PostAsJsonAsync("/api/admin/agents", AgentBody("Bad owner", ownerObjectId: "not-a-guid"));
        Assert.Equal(HttpStatusCode.BadRequest, notGuid.StatusCode);
        Assert.Contains("OwnerObjectId must be a valid Entra object ID", await ErrorsAsync(notGuid), StringComparison.Ordinal);

        using var backupAlone = await admin.PostAsJsonAsync("/api/admin/agents", AgentBody("Backup alone", backupOwnerObjectId: BackupId));
        Assert.Equal(HttpStatusCode.BadRequest, backupAlone.StatusCode);
        Assert.Contains("BackupOwnerObjectId requires OwnerObjectId", await ErrorsAsync(backupAlone), StringComparison.Ordinal);

        using var same = await admin.PostAsJsonAsync("/api/admin/agents",
            AgentBody("Same owner", ownerObjectId: OwnerId, backupOwnerObjectId: OwnerId.ToUpperInvariant()));
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Contains("BackupOwnerObjectId must differ from OwnerObjectId", await ErrorsAsync(same), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_keeps_owner_object_ids_when_omitted_sets_them_and_clears_them_on_an_empty_string()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        using var created = await admin.PostAsJsonAsync("/api/admin/agents", AgentBody("Owned agent", ownerObjectId: OwnerId, backupOwnerObjectId: BackupId));
        var agentId = (await ReadAsync(created)).GetProperty("agent").GetProperty("id").GetString()!;

        using var omitted = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", UpdateBody("Ops team v2"));
        Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
        var afterOmitted = await ReadAsync(omitted);
        Assert.Equal("Ops team v2", afterOmitted.GetProperty("owner").GetString());
        Assert.Equal(OwnerId, afterOmitted.GetProperty("ownerObjectId").GetString());
        Assert.Equal(BackupId, afterOmitted.GetProperty("backupOwnerObjectId").GetString());

        using var clearBackup = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", UpdateBody("Ops team v2", ("backupOwnerObjectId", "")));
        Assert.Equal(HttpStatusCode.OK, clearBackup.StatusCode);
        var afterClearBackup = await ReadAsync(clearBackup);
        Assert.Equal(JsonValueKind.Null, afterClearBackup.GetProperty("backupOwnerObjectId").ValueKind);
        Assert.Equal(OwnerId, afterClearBackup.GetProperty("ownerObjectId").GetString());

        using var backupWithoutOwner = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}",
            UpdateBody("Ops team v2", ("ownerObjectId", ""), ("backupOwnerObjectId", BackupId)));
        Assert.Equal(HttpStatusCode.BadRequest, backupWithoutOwner.StatusCode);
        Assert.Contains("BackupOwnerObjectId requires OwnerObjectId", await ErrorsAsync(backupWithoutOwner), StringComparison.Ordinal);

        using var newOwner = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", UpdateBody("Ops team v2", ("ownerObjectId", BackupId)));
        Assert.Equal(HttpStatusCode.OK, newOwner.StatusCode);
        Assert.Equal(BackupId, (await ReadAsync(newOwner)).GetProperty("ownerObjectId").GetString());

        using var clearOwner = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", UpdateBody("Ops team v2", ("ownerObjectId", "")));
        Assert.Equal(HttpStatusCode.OK, clearOwner.StatusCode);
        var cleared = await ReadAsync(clearOwner);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("ownerObjectId").ValueKind);
        Assert.Equal("Ops team v2", cleared.GetProperty("owner").GetString());
    }

    [Fact]
    public async Task An_owner_object_id_grants_no_admin_or_approval_rights()
    {
        using var authority = new TestSigningAuthority();
        var configSource = new TestEntraConfigurationSource(authority);
        using var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(configSource);
        }, new Dictionary<string, string?> { ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId });
        factory.Clock.Set(DateTimeOffset.UtcNow);
        using (var admin = factory.CreateAdminClient())
        {
            using var created = await admin.PostAsJsonAsync("/api/admin/agents", AgentBody("Owned agent", ownerObjectId: OwnerId));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.Equal(OwnerId, (await ReadAsync(created)).GetProperty("agent").GetProperty("ownerObjectId").GetString());
        }

        using var owner = factory.CreateClient();
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId, objectId: OwnerId));

        // A token with no gateway role is refused (401 from authentication, or 403 from authorization). It is never admitted.
        using var approvals = await owner.GetAsync("/api/admin/approvals?status=pending");
        AssertRefused(approvals);
        using var agents = await owner.GetAsync("/api/admin/agents");
        AssertRefused(agents);
        using var session = await owner.GetAsync("/api/admin/session");
        AssertRefused(session);
    }

    private static void AssertRefused(HttpResponseMessage response) =>
        Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"Expected the owner's token to be refused, got {(int)response.StatusCode}.");
}
