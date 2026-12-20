using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Synthetic data for the three lookup tools (AGW-GRAPH-006, AGW-TMO-004). Every result is labelled synthetic,
/// and every result satisfies the tool's declared output contract.
/// </summary>
[Trait("Category", "Unit")]
public sealed class MockLookupToolTests
{
    private const string FindPeople = "m365_find_people";
    private const string JoinedTeams = "m365_list_joined_teams";
    private const string TeamChannels = "m365_list_team_channels";
    private const string FinanceTeam = "44444444-4444-4444-4444-444444444444";

    [Fact]
    public async Task Find_people_matches_a_first_name_and_a_later_word_of_the_synthetic_directory()
    {
        var provider = Provider();

        var first = await provider.ExecuteAsync(Identity(FindPeople), Json("""{"query":"alex"}"""), null, CancellationToken.None);
        var later = await provider.ExecuteAsync(Identity(FindPeople), Json("""{"query":"wilber"}"""), null, CancellationToken.None);

        var person = Assert.Single(first.Data.GetProperty("people").EnumerateArray());
        Assert.Equal("Alex Wilber", person.GetProperty("displayName").GetString());
        Assert.Equal("alex.wilber@contoso.example", person.GetProperty("mail").GetString());
        Assert.Equal("Alex Wilber", Assert.Single(later.Data.GetProperty("people").EnumerateArray()).GetProperty("displayName").GetString());
        Assert.True(first.IsSynthetic);
        Assert.Equal("synthetic-mock", first.DataSource);
    }

    [Fact]
    public async Task Find_people_returns_an_empty_page_for_a_name_that_is_not_in_the_directory()
    {
        var result = await Provider().ExecuteAsync(Identity(FindPeople), Json("""{"query":"zzzz"}"""), null, CancellationToken.None);

        Assert.Equal(0, result.Data.GetProperty("count").GetInt32());
        Assert.Empty(result.Data.GetProperty("people").EnumerateArray());
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Joined_teams_lists_the_synthetic_teams_and_pages_them_with_a_gateway_cursor()
    {
        var provider = Provider();

        var first = await provider.ExecuteAsync(Identity(JoinedTeams), Json("""{"top":1}"""), null, CancellationToken.None);
        Assert.Equal(1, first.Data.GetProperty("count").GetInt32());
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var second = await provider.ExecuteAsync(
            Identity(JoinedTeams),
            WithCursor("""{"top":1}""", first.Data.GetProperty("nextCursor").GetString()!),
            null,
            CancellationToken.None);

        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(second.Data.GetProperty("hasMore").GetBoolean());
        Assert.True(first.IsSynthetic);
    }

    [Fact]
    public async Task Team_channels_lists_the_synthetic_channels_including_a_private_one_with_their_ids()
    {
        var result = await Provider().ExecuteAsync(
            Identity(TeamChannels),
            Json($$"""{"team_id":"{{FinanceTeam}}"}"""),
            null,
            CancellationToken.None);

        var channels = result.Data.GetProperty("channels").EnumerateArray().ToArray();
        Assert.Equal(3, channels.Length);
        Assert.Contains(channels, c => c.GetProperty("id").GetString() == "19:general@thread.tacv2");
        Assert.Contains(channels, c => c.GetProperty("membershipType").GetString() == "private");
    }

    [Fact]
    public async Task Team_channels_for_an_unknown_team_is_not_found()
    {
        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider().ExecuteAsync(
            Identity(TeamChannels),
            Json("""{"team_id":"00000000-0000-0000-0000-000000000000"}"""),
            null,
            CancellationToken.None));

        Assert.Equal("not_found", error.Code);
    }

    [Theory]
    [InlineData(FindPeople, """{"query":"alex"}""")]
    [InlineData(JoinedTeams, """{}""")]
    [InlineData(TeamChannels, """{"team_id":"44444444-4444-4444-4444-444444444444"}""")]
    public async Task Lookup_results_satisfy_the_declared_output_contract(string name, string arguments)
    {
        var result = await Provider().ExecuteAsync(Identity(name), Json(arguments), null, CancellationToken.None);

        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(name), result.Data);
    }

    [Fact]
    public async Task Find_people_in_another_synthetic_tenant_does_not_return_contoso_people()
    {
        const string tenant = "tenant-lookup-mock";
        var user = MockIdentity.ResolveUser(tenant);
        var identity = Identity(FindPeople) with { TenantId = tenant, UserObjectId = user.Id };

        var contoso = await Provider().ExecuteAsync(identity, Json("""{"query":"adele"}"""), null, CancellationToken.None);
        var own = await Provider().ExecuteAsync(identity, Json($$"""{"query":"{{MockIdentity.TenantPrefix(tenant)}}"}"""), null, CancellationToken.None);

        Assert.Equal(0, contoso.Data.GetProperty("count").GetInt32());
        Assert.True(own.Data.GetProperty("count").GetInt32() > 0);
        Assert.True(own.IsSynthetic);
    }

    [Fact]
    public async Task Lookup_tools_refuse_any_mode_other_than_synthetic_delegated()
    {
        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider().ExecuteAsync(
            Identity(FindPeople) with { AuthenticationMode = AuthenticationMode.OnBehalfOf },
            Json("""{"query":"alex"}"""),
            null,
            CancellationToken.None));

        Assert.Equal("mock_requires_synthetic_mode", error.Code);
    }

    private static MockMicrosoft365Provider Provider() =>
        new(TimeProvider.System, TestPaginationCursors.Create(null));

    private static IdentityContext Identity(string operation) => new()
    {
        RequestId = "req-mock-lookup",
        AgentId = "agent-mock-lookup",
        ConnectionId = "conn-mock-lookup",
        TenantId = ToolCatalog.MockTenantId,
        UserObjectId = ToolCatalog.MockUserId,
        ClientAppId = ToolCatalog.MockClientId,
        AuthenticationMode = AuthenticationMode.MockDelegated,
        DownstreamResource = "Synthetic Microsoft 365 data",
        GrantedPermissions = new HashSet<string> { "User.ReadBasic.All", "Team.ReadBasic.All", "Channel.ReadBasic.All" },
        Operation = operation,
    };

    private static JsonElement WithCursor(string argumentsJson, string cursor)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(argumentsJson)!.AsObject();
        node["cursor"] = cursor;
        return Json(node.ToJsonString());
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
