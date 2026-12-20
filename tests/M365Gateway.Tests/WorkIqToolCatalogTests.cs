using System.Net;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.WorkIq;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-WIQ-003: the pinned, reviewed Work IQ tool allowlist. The 12 names are the ones Microsoft Learn lists in the
/// Work IQ MCP overview and tool reference (2026-12-20). A name outside the table is never callable, so a tool that a
/// server advertises later is not exposed.
/// </summary>
[Trait("Category", "Unit")]
public sealed class WorkIqToolCatalogTests
{
    private static readonly string[] DocumentedToolNames =
    [
        "fetch", "fetch_blob", "create_entity", "update_entity", "delete_entity", "do_action", "call_function",
        "ask", "retrieve", "list_agents", "get_schema", "search_paths",
    ];

    [Fact]
    public void The_table_has_each_documented_tool_name_exactly_once()
    {
        var names = WorkIqToolCatalog.Reviewed.Select(review => review.Name).ToList();

        Assert.Equal(DocumentedToolNames.OrderBy(n => n, StringComparer.Ordinal), names.OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Only_ask_is_callable_in_this_slice_and_retrieve_waits_for_its_preview_flag()
    {
        Assert.Equal(WorkIqToolDecision.Allowed, WorkIqToolCatalog.DecisionFor("ask"));
        Assert.Equal(WorkIqToolDecision.AllowedPreview, WorkIqToolCatalog.DecisionFor("retrieve"));
        Assert.True(WorkIqToolCatalog.IsCallable("ask"));
        Assert.True(WorkIqToolCatalog.IsCallable("retrieve"));

        foreach (var name in DocumentedToolNames.Except(new[] { "ask", "retrieve" }))
        {
            Assert.False(WorkIqToolCatalog.IsCallable(name), name);
        }
    }

    [Theory]
    [InlineData("create_entity")]
    [InlineData("update_entity")]
    [InlineData("delete_entity")]
    [InlineData("do_action")]
    public void Mutation_tools_are_refused(string name)
    {
        Assert.Equal(WorkIqToolDecision.Refused, WorkIqToolCatalog.DecisionFor(name));
        Assert.False(WorkIqToolCatalog.IsCallable(name));
    }

    [Theory]
    [InlineData("list_agent")]
    [InlineData("discovered_tool_from_tools_list")]
    [InlineData("ASK")]
    [InlineData("")]
    public void A_name_outside_the_table_is_unreviewed_and_never_callable(string name)
    {
        Assert.Equal(WorkIqToolDecision.Unreviewed, WorkIqToolCatalog.DecisionFor(name));
        Assert.False(WorkIqToolCatalog.IsCallable(name));
    }

    [Fact]
    public void Every_entry_states_a_reason()
    {
        Assert.All(WorkIqToolCatalog.Reviewed, review => Assert.True(review.Reason.Length >= 40, review.Name));
    }

    [Fact]
    public async Task The_client_refuses_a_non_allowlisted_name_before_any_request_or_token_use()
    {
        var handler = new CountingHandler();
        var tokens = new CountingTokenSource();
        var settings = new GatewaySettings();
        settings.WorkIq.Enabled = true;
        var client = new WorkIqMcpClient(new HttpClient(handler), settings, tokens);

        var error = await Assert.ThrowsAsync<WorkIqException>(() =>
            client.CallToolAsync("do_action", new { actionUrl = "/me/sendMail" }, CancellationToken.None));

        Assert.Equal("workiq_tool_not_allowlisted", error.Code);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(0, tokens.Calls);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private sealed class CountingTokenSource : IWorkIqTokenSource
    {
        public int Calls { get; private set; }

        public Task<string?> GetAccessTokenAsync(string scope, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<string?>("unused");
        }
    }
}
