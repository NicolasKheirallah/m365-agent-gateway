using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-TOOL-008. Every Graph-backed catalogue tool is run through the Graph provider against its recorded Graph replies
/// (TestSupport/GraphRecordings.cs). Each test checks that the provider sends the recorded requests in order and that the
/// output it returns matches the tool's declared output contract, so drift in a documented response shape fails here
/// rather than as an Indeterminate write in production. No network access occurs.
/// </summary>
[Trait("Category", "Unit")]
public sealed class GraphRecordedResponseContractTests
{
    private const string GraphBase = "https://graph.microsoft.com/v1.0";

    public static TheoryData<string> GraphToolNames()
    {
        var data = new TheoryData<string>();
        foreach (var tool in GraphTools())
        {
            data.Add(tool.Name);
        }
        return data;
    }

    private static IReadOnlyList<ToolDefinition> GraphTools() =>
        ToolCatalog.All.Where(t => t.Provider == ToolCatalog.GraphProviderFamily).ToArray();

    [Fact]
    public void Every_graph_backed_catalogue_tool_has_a_recorded_exchange_and_no_recording_is_orphaned()
    {
        var graphNames = GraphTools().Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(graphNames, GraphRecordings.Names.OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.NotEmpty(graphNames);
    }

    [Theory]
    [MemberData(nameof(GraphToolNames))]
    public async Task Recorded_graph_replies_produce_output_that_matches_the_tool_contract(string toolName)
    {
        var tool = ToolCatalog.Get(toolName);
        var recording = GraphRecordings.For(toolName);
        var transport = new ScriptedGraphTransport(recording.Steps);
        var provider = new GraphMicrosoft365Provider(
            TimeProvider.System,
            NullLogger<GraphMicrosoft365Provider>.Instance,
            TestPaginationCursors.Create(null),
            transport,
            GraphRetryPolicy.Default,
            (_, _) => Task.CompletedTask,
            new FileTextSettings(),
            new FileWriteSettings { Enabled = true },
            new MailBodySettings { Enabled = true });

        var arguments = JsonDocument.Parse(tool.ExampleArguments ?? "{}").RootElement.Clone();
        var result = await provider.ExecuteAsync(Identity(tool), arguments, Credential(), CancellationToken.None);

        Assert.Equal(recording.ExpectedRequests, transport.Requests.Select(r => $"{r.Method.Method} {r.Uri.AbsolutePath}").ToArray());
        Assert.NotNull(tool.OutputSchema);
        var validation = JsonSchemaValidation.Validate(tool.OutputSchema!, result.Data);
        Assert.True(validation.IsValid, validation.Error);
    }

    /// <summary>
    /// Negative control for the contract check itself. An output that omits a key the schema requires must be refused,
    /// and the same output with that key must be accepted. Without this, the contract test above could pass for a reason
    /// unrelated to the output shape.
    /// </summary>
    [Fact]
    public void The_output_check_refuses_an_output_that_omits_a_required_key()
    {
        var tool = ToolCatalog.Get("m365_user_profile");

        var missingId = JsonDocument.Parse("""{"displayName":"Synthetic Adele Vance","userPrincipalName":"adele.vance@contoso.example","mail":null,"jobTitle":null,"officeLocation":null}""").RootElement;
        var complete = JsonDocument.Parse("""{"id":"user-contract-0001","displayName":"Synthetic Adele Vance","userPrincipalName":"adele.vance@contoso.example","mail":null,"jobTitle":null,"officeLocation":null}""").RootElement;

        Assert.False(JsonSchemaValidation.Validate(tool.OutputSchema!, missingId).IsValid);
        Assert.True(JsonSchemaValidation.Validate(tool.OutputSchema!, complete).IsValid);
    }

    private static IdentityContext Identity(ToolDefinition tool) => new()
    {
        RequestId = "req-contract-" + tool.Name,
        AgentId = "agent-contract",
        ConnectionId = "conn-contract",
        TenantId = "tenant-contract",
        UserObjectId = "user-contract",
        ClientAppId = "client-contract",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = tool.RequiredDelegatedPermissions.ToHashSet(StringComparer.OrdinalIgnoreCase),
        Operation = tool.Name,
    };

    private static DownstreamCredential Credential() => new()
    {
        AccessToken = "synthetic-access-token",
        ExpiresOn = DateTimeOffset.UtcNow.AddHours(1),
    };
}
