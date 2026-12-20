using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-SPO-004. <c>m365_list_sharepoint_lists</c> (<c>GET /sites/{site-id}/lists</c>) and
/// <c>m365_list_sharepoint_list_items</c> (<c>GET /sites/{site-id}/lists/{list-id}/items</c>) are read-only and
/// delegated only, with <c>Sites.Read.All</c>. No application contract is offered and <c>Sites.Selected</c> is not
/// declared, because Learn does not document it for these endpoints. These tests pin the catalog shape, the argument
/// boundary, the output fields, the per-agent sign-in scope and the readiness states.
/// </summary>
[Trait("Category", "Security")]
public sealed class SharePointListCatalogTests
{
    private const string Lists = "m365_list_sharepoint_lists";
    private const string Items = "m365_list_sharepoint_list_items";
    private const string ListId = "9d1a0c3e-1111-4a4b-9a10-000000000001";

    private static readonly string[] OriginalTools =
    [
        "m365_user_profile", "m365_search_files", "m365_get_file_metadata", "m365_list_sites", "m365_get_site",
        "m365_list_drives", "m365_list_calendar_events", "m365_list_mail_metadata", "m365_get_message_metadata",
        "m365_send_email", "m365_post_teams_message",
    ];

    private static readonly AuthenticationMode[] DelegatedOnly =
    [
        AuthenticationMode.MockDelegated,
        AuthenticationMode.OnBehalfOf,
        AuthenticationMode.Delegated,
    ];

    [Fact]
    public void Catalog_contains_both_list_tools_and_the_original_tools_are_still_present()
    {
        Assert.True(ToolCatalog.TryGet(Lists, out _));
        Assert.True(ToolCatalog.TryGet(Items, out _));
        foreach (var name in OriginalTools)
        {
            Assert.True(ToolCatalog.TryGet(name, out _), $"{name} is missing from the catalog.");
        }
    }

    [Fact]
    public void Both_list_tools_request_only_sites_read_all_and_are_offered_only_in_delegated_modes()
    {
        foreach (var name in new[] { Lists, Items })
        {
            var tool = ToolCatalog.Get(name);

            Assert.Equal(new[] { "Sites.Read.All" }, tool.RequiredDelegatedPermissions);
            Assert.Empty(tool.RequiredApplicationPermissions);
            Assert.True(tool.SupportedAuthenticationModes.ToHashSet().SetEquals(DelegatedOnly), name);
            Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
            Assert.False(tool.SupportsSitesSelected, name);
        }
    }

    [Fact]
    public void List_tool_is_low_risk_internal_and_the_item_tool_is_medium_confidential_and_both_label_content_untrusted()
    {
        var lists = ToolCatalog.Get(Lists);
        Assert.Equal(ToolOperation.Read, lists.Operation);
        Assert.Equal(ToolRisk.Low, lists.Risk);
        Assert.Equal(DataSensitivity.Internal, lists.DataSensitivity);
        Assert.False(lists.RequiresApproval);
        Assert.Equal("read", lists.RateLimitCategory);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, lists.ContentTrust);
        Assert.Equal(ToolCatalog.GraphProviderFamily, lists.Provider);

        var items = ToolCatalog.Get(Items);
        Assert.Equal(ToolOperation.Read, items.Operation);
        Assert.Equal(ToolRisk.Medium, items.Risk);
        Assert.Equal(DataSensitivity.Confidential, items.DataSensitivity);
        Assert.False(items.RequiresApproval);
        Assert.Equal("read", items.RateLimitCategory);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, items.ContentTrust);
        Assert.Equal(ToolCatalog.GraphProviderFamily, items.Provider);
    }

    [Fact]
    public void Both_list_tools_bind_the_site_resource_and_declare_identifier_constraints_on_their_path_arguments()
    {
        var lists = ToolCatalog.Get(Lists);
        Assert.Equal("site_id", lists.ResourceArgument);
        Assert.Equal(
            new[] { ("site_id", ToolConstraintType.Identifier) },
            lists.Constraints.Select(c => (c.Argument, c.Type)).ToArray());

        var items = ToolCatalog.Get(Items);
        Assert.Equal("site_id", items.ResourceArgument);
        Assert.Equal(
            new[] { ("site_id", ToolConstraintType.Identifier), ("list_id", ToolConstraintType.Identifier) },
            items.Constraints.Select(c => (c.Argument, c.Type)).ToArray());
    }

    [Theory]
    [InlineData("""{"site_id":"site-contoso-finance"}""", true)]
    [InlineData("""{"site_id":"site-contoso-finance","top":25,"cursor":"c"}""", true)]
    [InlineData("{}", false)]
    [InlineData("""{"site_id":"site-contoso-finance","top":0}""", false)]
    [InlineData("""{"site_id":"site-contoso-finance","top":26}""", false)]
    [InlineData("""{"site_id":"site-contoso-finance","system":true}""", false)]
    [InlineData("""{"site_id":"site-contoso-finance","select":"id"}""", false)]
    [InlineData("""{"site_id":"site-contoso-finance","filter":"hidden eq false"}""", false)]
    public void List_tool_input_takes_a_site_and_paging_only(string arguments, bool valid)
    {
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(ToolCatalog.Get(Lists).InputSchema, document.RootElement);

        Assert.True(result.IsValid == valid, $"{arguments}: expected valid={valid}, got {result.Error}");
    }

    [Theory]
    [InlineData($$"""{"site_id":"site-contoso-finance","list_id":"{{ListId}}"}""", true)]
    [InlineData($$"""{"site_id":"site-contoso-finance","list_id":"{{ListId}}","top":5,"cursor":"c"}""", true)]
    [InlineData("""{"site_id":"site-contoso-finance"}""", false)]
    [InlineData($$"""{"site_id":"site-contoso-finance","list_id":"a/b"}""", false)]
    [InlineData($$"""{"site_id":"site-contoso-finance","list_id":"../{{ListId}}"}""", false)]
    [InlineData($$"""{"site_id":"site-contoso-finance","list_id":"{{ListId}}","expand":"fields"}""", false)]
    [InlineData($$"""{"site_id":"site-contoso-finance","list_id":"{{ListId}}","select":"Title"}""", false)]
    [InlineData($$"""{"site_id":"site-contoso-finance","list_id":"{{ListId}}","filter":"x"}""", false)]
    [InlineData($$"""{"site_id":"site-contoso-finance","list_id":"{{ListId}}","top":26}""", false)]
    public void Item_tool_input_takes_a_site_list_and_paging_only(string arguments, bool valid)
    {
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(ToolCatalog.Get(Items).InputSchema, document.RootElement);

        Assert.True(result.IsValid == valid, $"{arguments}: expected valid={valid}, got {result.Error}");
    }

    [Fact]
    public void List_tool_output_declares_only_identifiers_names_and_web_url()
    {
        using var output = JsonDocument.Parse(ToolCatalog.Get(Lists).OutputSchema!);
        var root = output.RootElement;

        Assert.Equal(new[] { "count", "lists" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var listProperties = PropertyNames(root.GetProperty("properties").GetProperty("lists").GetProperty("items").GetProperty("properties"));
        Assert.Equal(new[] { "displayName", "id", "name", "webUrl" }, listProperties);
    }

    [Fact]
    public void Item_tool_output_declares_capped_scalar_fields_and_no_people_or_attachment_values()
    {
        using var output = JsonDocument.Parse(ToolCatalog.Get(Items).OutputSchema!);
        var root = output.RootElement;

        Assert.Equal(new[] { "count", "items" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var itemSchema = root.GetProperty("properties").GetProperty("items").GetProperty("items");
        Assert.Equal(
            new[] { "createdDateTime", "fields", "fieldsTruncated", "id", "lastModifiedDateTime", "webUrl" },
            PropertyNames(itemSchema.GetProperty("properties")));

        var fields = itemSchema.GetProperty("properties").GetProperty("fields");
        Assert.Equal(25, fields.GetProperty("maxProperties").GetInt32());
        var values = fields.GetProperty("additionalProperties");
        Assert.Equal(256, values.GetProperty("maxLength").GetInt32());
        Assert.DoesNotContain("object", values.GetProperty("type").EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain("array", values.GetProperty("type").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void Sign_in_scope_requests_sites_read_all_only_when_a_list_tool_is_assigned()
    {
        var (agent, connection, document) = Fixture([]);
        Assert.DoesNotContain("Sites.Read.All", DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document));

        var (listsAgent, _, _) = Fixture([Lists]);
        Assert.Contains("Sites.Read.All", DelegatedOAuthService.ComputeEffectivePermissions(listsAgent, connection, document));

        var (itemsAgent, _, _) = Fixture([Items]);
        Assert.Contains("Sites.Read.All", DelegatedOAuthService.ComputeEffectivePermissions(itemsAgent, connection, document));
    }

    [Fact]
    public void Readiness_marks_both_list_tools_not_supported_on_application_connections_and_unknown_when_delegated()
    {
        var application = ToolReadinessPreflight.FromApplicationRoles(["Sites.Read.All"]);
        foreach (var name in new[] { Lists, Items })
        {
            var entry = application.Single(e => e.Name == name);
            Assert.Equal(ToolReadinessPreflight.StatusNotSupported, entry.Status);
            Assert.Empty(entry.RequiredPermissions);
        }

        var delegated = ToolReadinessPreflight.Unverified(
            AuthenticationMode.OnBehalfOf,
            ToolReadinessPreflight.ReasonUserConsentNotVerifiable,
            "Consent is per user.");
        foreach (var name in new[] { Lists, Items })
        {
            var entry = delegated.Single(e => e.Name == name);
            Assert.Equal(ToolReadinessPreflight.StatusUnknown, entry.Status);
            Assert.Equal(new[] { "Sites.Read.All" }, entry.RequiredPermissions);
        }

        var synthetic = ToolReadinessPreflight.Synthetic(AuthenticationMode.MockDelegated);
        Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == Lists).Status);
        Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == Items).Status);
    }

    private static string[] PropertyNames(JsonElement properties) =>
        properties.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    /// <summary>An agent assigned the given tools under a policy that would allow every catalog tool, so only assignment decides scope.</summary>
    private static (AgentEntity Agent, ConnectionEntity Connection, PolicyDocument Document) Fixture(IEnumerable<string> tools)
    {
        var connection = new ConnectionEntity
        {
            Id = "conn-sharepoint-list-fixture",
            Name = "SharePoint list scope fixture",
            Provider = "graph",
            TenantId = "tenant-sharepoint-list-fixture",
            ClientId = "client-sharepoint-list-fixture",
            AuthenticationMode = AuthenticationMode.Delegated,
        };
        var agent = new AgentEntity
        {
            Id = "agt-sharepoint-list-fixture",
            Name = "SharePoint list scope agent",
            ConnectionId = connection.Id,
            PolicyId = "pol-sharepoint-list-fixture",
            AllowedToolsJson = JsonSerializer.Serialize(tools.Distinct(StringComparer.Ordinal).ToArray()),
            AllowedTenantsJson = JsonSerializer.Serialize(new[] { connection.TenantId }),
            KeyHash = "fixture-hash",
            KeyPrefix = "fixture",
        };
        var document = new PolicyDocument
        {
            SchemaVersion = 1,
            Description = "Scope fixture",
            AllowedTools = ["*"],
            DeniedTools = [],
            AllowedTenants = [connection.TenantId],
            AllowedAuthModes = [AuthenticationMode.Delegated],
            Rules =
            [
                new PolicyRule
                {
                    Id = "allow-every-tool",
                    Effect = RuleEffect.Allow,
                    Tools = ["*"],
                },
            ],
            RateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
            ApprovalTtlMinutes = 15,
        };
        return (agent, connection, document);
    }
}
