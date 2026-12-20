using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-WIQ-001: the Work IQ catalogue tools, their preview gates and their authentication-mode assignment. Offline: no
/// request is sent and no tenant is needed. <c>ask</c> is a Write operation that needs human approval, because Learn
/// describes WorkIQAgent.Ask as covering read and write access and the live server marks <c>ask</c> destructive. <c>retrieve</c>
/// is read-only and needs its own preview flag, so it is listed only when both flags are on.
/// </summary>
[Trait("Category", "Unit")]
public sealed class WorkIqToolWiringTests
{
    private const string Ask = "m365_workiq_ask";
    private const string Retrieve = "m365_workiq_retrieve";

    private static ToolDefinition Tool(string name)
    {
        Assert.True(ToolCatalog.TryGet(name, out var tool), $"{name} is not in the catalogue.");
        return tool;
    }

    [Fact]
    public void The_catalogue_has_exactly_the_two_work_iq_tools_added_by_this_slice()
    {
        Assert.Equal(31, ToolCatalog.All.Count);
        Assert.Equal(2, ToolCatalog.All.Count(t => t.Provider == ToolCatalog.WorkIqProviderFamily));
    }

    [Fact]
    public void Ask_is_a_delegated_write_that_needs_approval_and_is_refused_in_read_only_mode()
    {
        var ask = Tool(Ask);

        Assert.Equal(new[] { AuthenticationMode.WorkIqDelegated }, ask.SupportedAuthenticationModes);
        Assert.Equal(new[] { "WorkIQAgent.Ask" }, ask.RequiredDelegatedPermissions);
        Assert.Empty(ask.RequiredApplicationPermissions);
        Assert.Equal(ToolOperation.Write, ask.Operation);
        Assert.True(ask.RequiresApproval);
        Assert.Equal(ToolRisk.High, ask.Risk);
        Assert.Equal("write", ask.RateLimitCategory);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, ask.ContentTrust);
        Assert.True(ask.RequiresWorkIqEnabled);
        Assert.False(ask.RequiresWorkIqRetrieveEnabled);
        Assert.False(ask.SupportsSitesSelected);
    }

    [Fact]
    public void Retrieve_is_a_delegated_read_that_needs_both_preview_flags_and_no_approval()
    {
        var retrieve = Tool(Retrieve);

        Assert.Equal(new[] { AuthenticationMode.WorkIqDelegated }, retrieve.SupportedAuthenticationModes);
        Assert.Equal(new[] { "WorkIQAgent.Ask" }, retrieve.RequiredDelegatedPermissions);
        Assert.Equal(ToolOperation.Read, retrieve.Operation);
        Assert.False(retrieve.RequiresApproval);
        Assert.Equal("search", retrieve.RateLimitCategory);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, retrieve.ContentTrust);
        Assert.True(retrieve.RequiresWorkIqEnabled);
        Assert.True(retrieve.RequiresWorkIqRetrieveEnabled);
    }

    [Fact]
    public void No_graph_or_other_tool_accepts_the_work_iq_mode_and_no_work_iq_tool_accepts_a_graph_mode()
    {
        foreach (var tool in ToolCatalog.All.Where(t => t.Provider != ToolCatalog.WorkIqProviderFamily))
        {
            Assert.DoesNotContain(AuthenticationMode.WorkIqDelegated, tool.SupportedAuthenticationModes);
        }
        foreach (var tool in ToolCatalog.All.Where(t => t.Provider == ToolCatalog.WorkIqProviderFamily))
        {
            Assert.All(tool.SupportedAuthenticationModes, mode => Assert.Equal(AuthenticationMode.WorkIqDelegated, mode));
        }
    }

    [Fact]
    public void With_both_flags_off_neither_work_iq_tool_is_available()
    {
        var settings = new GatewaySettings();

        Assert.False(PreviewFeatures.IsToolAvailable(settings, Tool(Ask)));
        Assert.False(PreviewFeatures.IsToolAvailable(settings, Tool(Retrieve)));
        Assert.Equal(PreviewFeature.WorkIq, PreviewFeatures.FirstDisabledFeature(settings, Tool(Ask)));
        Assert.Equal(PreviewFeature.WorkIq, PreviewFeatures.FirstDisabledFeature(settings, Tool(Retrieve)));
    }

    [Fact]
    public void With_only_the_parent_flag_on_ask_is_available_and_retrieve_still_needs_its_own_flag()
    {
        var settings = new GatewaySettings();
        settings.WorkIq.Enabled = true;

        Assert.True(PreviewFeatures.IsToolAvailable(settings, Tool(Ask)));
        Assert.False(PreviewFeatures.IsToolAvailable(settings, Tool(Retrieve)));
        Assert.Equal(PreviewFeature.WorkIqRetrieve, PreviewFeatures.FirstDisabledFeature(settings, Tool(Retrieve)));
    }

    [Fact]
    public void With_both_flags_on_both_tools_are_available()
    {
        var settings = new GatewaySettings();
        settings.WorkIq.Enabled = true;
        settings.WorkIqRetrieve.Enabled = true;

        Assert.True(PreviewFeatures.IsToolAvailable(settings, Tool(Ask)));
        Assert.True(PreviewFeatures.IsToolAvailable(settings, Tool(Retrieve)));
    }

    [Fact]
    public void Retrieve_flag_alone_does_not_expose_retrieve_without_the_parent_flag()
    {
        var settings = new GatewaySettings();
        settings.WorkIqRetrieve.Enabled = true;

        Assert.False(PreviewFeatures.IsToolAvailable(settings, Tool(Retrieve)));
        Assert.Equal(PreviewFeature.WorkIq, PreviewFeatures.FirstDisabledFeature(settings, Tool(Retrieve)));
    }

    [Fact]
    public void Refusal_reason_codes_for_the_work_iq_gates_are_stable()
    {
        Assert.Equal("workiq_disabled", PreviewFeatures.DisabledReasonCode(PreviewFeature.WorkIq));
        Assert.Equal("workiq_retrieve_disabled", PreviewFeatures.DisabledReasonCode(PreviewFeature.WorkIqRetrieve));
    }

    [Fact]
    public void The_ask_input_schema_takes_one_bounded_question_and_nothing_else()
    {
        var ask = Tool(Ask);

        Assert.True(JsonSchemaValidation.Validate(ask.InputSchema, Json("""{"question":"What is on my calendar today?"}""")).IsValid);
        Assert.False(JsonSchemaValidation.Validate(ask.InputSchema, Json("""{}""")).IsValid);
        Assert.False(JsonSchemaValidation.Validate(ask.InputSchema, Json("""{"question":""}""")).IsValid);
        Assert.False(JsonSchemaValidation.Validate(ask.InputSchema, Json("""{"question":"x","tenantId":"other"}""")).IsValid);
        var tooLong = System.Text.Json.JsonSerializer.Serialize(new { question = new string('x', 4001) });
        Assert.False(JsonSchemaValidation.Validate(ask.InputSchema, Json(tooLong)).IsValid);
    }

    [Fact]
    public void The_retrieve_input_schema_accepts_only_the_two_documented_strategies()
    {
        var retrieve = Tool(Retrieve);

        Assert.True(JsonSchemaValidation.Validate(retrieve.InputSchema, Json("""{"query":"launch risks"}""")).IsValid);
        Assert.True(JsonSchemaValidation.Validate(retrieve.InputSchema, Json("""{"query":"launch risks","strategy":"grounding"}""")).IsValid);
        Assert.True(JsonSchemaValidation.Validate(retrieve.InputSchema, Json("""{"query":"launch risks","strategy":"copilot"}""")).IsValid);
        Assert.False(JsonSchemaValidation.Validate(retrieve.InputSchema, Json("""{"query":"launch risks","strategy":"items_by_url"}""")).IsValid);
    }

    [Fact]
    public void Output_contracts_accept_the_documented_shapes_and_reject_unexpected_fields()
    {
        var ask = Tool(Ask);
        var retrieve = Tool(Retrieve);

        Assert.True(JsonSchemaValidation.Validate(ask.OutputSchema!, Json("""{"response":"Two meetings.","conversationId":null}""")).IsValid);
        Assert.False(JsonSchemaValidation.Validate(ask.OutputSchema!, Json("""{"conversationId":"c"}""")).IsValid);
        Assert.False(JsonSchemaValidation.Validate(ask.OutputSchema!, Json("""{"response":"x","raw":{}}""")).IsValid);

        Assert.True(JsonSchemaValidation.Validate(retrieve.OutputSchema!,
            Json("""{"results":[{"id":"a","markdown":"text","webUrl":null}],"withheldCount":0}""")).IsValid);
        Assert.False(JsonSchemaValidation.Validate(retrieve.OutputSchema!, Json("""{"results":[{"id":"a"}],"withheldCount":0}""")).IsValid);
    }

    private static System.Text.Json.JsonElement Json(string text) => System.Text.Json.JsonDocument.Parse(text).RootElement.Clone();
}
