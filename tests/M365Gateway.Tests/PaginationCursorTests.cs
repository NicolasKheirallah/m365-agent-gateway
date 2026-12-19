using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>AGW-TOOL-006: opaque, bound, expiring pagination cursors and Graph next-link validation.</summary>
[Trait("Category", "Unit")]
public sealed class PaginationCursorTests
{
    private const string Continuation = "https://graph.microsoft.com/v1.0/me/messages?$skiptoken=SECRET-SKIP-TOKEN-7f3a&$top=1";

    private static readonly JsonElement Arguments = Json("""{"top":1,"unread_only":false}""");

    [Fact]
    public void Cursor_round_trips_for_the_same_tool_agent_tenant_user_and_arguments()
    {
        var (service, _) = Service();
        var binding = Binding();

        var cursor = service.Seal(binding, Continuation);

        Assert.Equal(Continuation, service.Open(cursor, binding));
    }

    [Fact]
    public void Cursor_does_not_expose_the_graph_continuation_in_plain_text()
    {
        var (service, _) = Service();

        var cursor = service.Seal(Binding(), Continuation);

        Assert.DoesNotContain("SECRET-SKIP-TOKEN", cursor, StringComparison.Ordinal);
        Assert.DoesNotContain("graph.microsoft.com", cursor, StringComparison.Ordinal);
    }

    [Fact]
    public void A_tampered_cursor_is_refused_as_invalid_cursor()
    {
        var (service, _) = Service();
        var cursor = service.Seal(Binding(), Continuation);
        var middle = cursor.Length / 2;
        var tampered = cursor[..middle] + (cursor[middle] == 'A' ? 'B' : 'A') + cursor[(middle + 1)..];

        var error = Assert.Throws<ProviderException>(() => service.Open(tampered, Binding()));

        Assert.Equal("invalid_cursor", error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-cursor")]
    [InlineData("eyJhbGciOiJub25lIn0.e30.")]
    public void A_malformed_cursor_is_refused_as_invalid_cursor(string cursor)
    {
        var (service, _) = Service();

        var error = Assert.Throws<ProviderException>(() => service.Open(cursor, Binding()));

        Assert.Equal("invalid_cursor", error.Code);
    }

    [Fact]
    public void A_cursor_issued_to_another_agent_is_refused_as_invalid_cursor()
    {
        var (service, _) = Service();
        var cursor = service.Seal(Binding(agentId: "agt_demo_standard"), Continuation);

        var error = Assert.Throws<ProviderException>(() => service.Open(cursor, Binding(agentId: "agt_demo_readonly")));

        Assert.Equal("invalid_cursor", error.Code);
    }

    [Theory]
    [InlineData("tool")]
    [InlineData("tenant")]
    [InlineData("user")]
    [InlineData("arguments")]
    public void A_cursor_is_bound_to_its_tool_tenant_user_and_arguments(string changed)
    {
        var (service, _) = Service();
        var cursor = service.Seal(Binding(), Continuation);
        var other = changed switch
        {
            "tool" => Binding(tool: "m365_list_calendar_events"),
            "tenant" => Binding(tenantId: "99999999-9999-4999-8999-999999999999"),
            "user" => Binding(userObjectId: "88888888-8888-4888-8888-888888888888"),
            _ => Binding(arguments: Json("""{"top":25,"unread_only":false}""")),
        };

        var error = Assert.Throws<ProviderException>(() => service.Open(cursor, other));

        Assert.Equal("invalid_cursor", error.Code);
    }

    [Fact]
    public void An_expired_cursor_is_refused_as_cursor_expired()
    {
        var (service, clock) = Service();
        var cursor = service.Seal(Binding(), Continuation);
        clock.Advance(TimeSpan.FromMinutes(16));

        var error = Assert.Throws<ProviderException>(() => service.Open(cursor, Binding()));

        Assert.Equal("cursor_expired", error.Code);
    }

    [Fact]
    public void A_cursor_is_still_redeemable_just_inside_its_lifetime()
    {
        var (service, clock) = Service();
        var cursor = service.Seal(Binding(), Continuation);
        clock.Advance(TimeSpan.FromMinutes(14));

        Assert.Equal(Continuation, service.Open(cursor, Binding()));
    }

    [Fact]
    public void The_cursor_property_is_excluded_from_the_argument_binding()
    {
        var withoutCursor = PaginationBinding.HashArguments(Json("""{"top":1,"unread_only":false}"""));
        var withCursor = PaginationBinding.HashArguments(Json("""{"top":1,"unread_only":false,"cursor":"anything"}"""));
        var differentTop = PaginationBinding.HashArguments(Json("""{"top":2,"unread_only":false}"""));

        Assert.Equal(withoutCursor, withCursor);
        Assert.NotEqual(withoutCursor, differentTop);
    }

    [Theory]
    [InlineData("https://graph.microsoft.com/v1.0/me/messages?$skiptoken=abc&$top=1", "/v1.0/me/messages")]
    [InlineData("https://graph.microsoft.com:443/v1.0/me/messages?$skiptoken=abc", "/v1.0/me/messages")]
    [InlineData("https://GRAPH.microsoft.com/v1.0/me/calendarView?$skiptoken=abc", "/v1.0/me/calendarView")]
    [InlineData("https://graph.microsoft.com/v1.0/sites/contoso.sharepoint.com,abc,def/drives?$skiptoken=abc", "/v1.0/sites/contoso.sharepoint.com,abc,def/drives")]
    [InlineData("https://graph.microsoft.com/v1.0/me/drive/root/search(q='budget')?$skiptoken=abc", "/v1.0/me/drive/root/search(")]
    public void A_graph_next_link_on_the_expected_host_and_path_is_accepted(string link, string expectedPath)
    {
        var uri = GraphPageLinks.Accept(link, new Uri("https://graph.microsoft.com/v1.0"), expectedPath);

        Assert.Equal("graph.microsoft.com", uri.Host, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://graph.microsoft.com/v1.0/me/messages?$skiptoken=abc")]
    [InlineData("https://evil.example/v1.0/me/messages?$skiptoken=abc")]
    [InlineData("https://graph.microsoft.com.evil.example/v1.0/me/messages?$skiptoken=abc")]
    [InlineData("https://graph.microsoft.com@evil.example/v1.0/me/messages?$skiptoken=abc")]
    [InlineData("https://graph.microsoft.com\\@evil.example/v1.0/me/messages?$skiptoken=abc")]
    [InlineData("https://graph.microsoft.com:8443/v1.0/me/messages?$skiptoken=abc")]
    [InlineData("https://graph.microsoft.com/v1.0/me/messages?$skiptoken=abc#fragment")]
    [InlineData("https://graph.microsoft.com/v1.0/users?$skiptoken=abc")]
    [InlineData("https://graph.microsoft.com/v1.0/me/messages/../../users?$skiptoken=abc")]
    [InlineData("https://graph.microsoft.com/v1.0/me/messages%2F..%2F..%2Fusers?$skiptoken=abc")]
    [InlineData("not a uri")]
    [InlineData("")]
    public void A_graph_next_link_off_the_expected_host_or_path_is_refused(string link)
    {
        var error = Assert.Throws<ProviderException>(() =>
            GraphPageLinks.Accept(link, new Uri("https://graph.microsoft.com/v1.0"), "/v1.0/me/messages"));

        Assert.Equal("invalid_provider_response", error.Code);
    }

    [Fact]
    public void An_overlong_graph_next_link_is_refused()
    {
        var link = "https://graph.microsoft.com/v1.0/me/messages?$skiptoken=" + new string('a', 4100);

        var error = Assert.Throws<ProviderException>(() =>
            GraphPageLinks.Accept(link, new Uri("https://graph.microsoft.com/v1.0"), "/v1.0/me/messages"));

        Assert.Equal("invalid_provider_response", error.Code);
    }

    private static (PaginationCursorService Service, MutableTimeProvider Clock) Service()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 19, 9, 0, 0, TimeSpan.Zero));
        var protector = new DataProtectionPayloadProtector(new EphemeralDataProtectionProvider());
        return (new PaginationCursorService(protector, clock), clock);
    }

    private static PaginationBinding Binding(
        string tool = "m365_list_mail_metadata",
        string agentId = "agt_demo_standard",
        string tenantId = "11111111-1111-4111-8111-111111111111",
        string userObjectId = "22222222-2222-4222-8222-222222222222",
        JsonElement? arguments = null) =>
        new(tool, agentId, tenantId, userObjectId, PaginationBinding.HashArguments(arguments ?? Arguments));

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
