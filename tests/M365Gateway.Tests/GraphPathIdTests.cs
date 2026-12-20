using System.Text.Json;
using M365Gateway.Core.Providers;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>An ID of "." or ".." is a relative path segment: it would send the request to a different Graph resource.</summary>
[Trait("Category", "Security")]
public sealed partial class GraphLookupToolTests
{
    [Theory]
    [InlineData("m365_post_teams_message", """{"team_id":"..","channel_id":"19:c@thread.tacv2","message_text":"x"}""")]
    [InlineData("m365_post_teams_message", """{"team_id":"t","channel_id":".","message_text":"x"}""")]
    [InlineData("m365_get_site", """{"site_id":".."}""")]
    [InlineData("m365_list_drives", """{"site_id":"."}""")]
    [InlineData("m365_get_file_metadata", """{"drive_id":"d","item_id":".."}""")]
    [InlineData("m365_get_message_metadata", """{"message_id":".."}""")]
    public async Task Relative_path_segments_are_refused_as_ids_without_calling_graph(string tool, string arguments)
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"m"}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(tool), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }
}
