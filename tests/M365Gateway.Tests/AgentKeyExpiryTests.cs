using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using M365Gateway.Tests.TestSupport;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class AgentKeyExpiryTests
{
    [Fact]
    public async Task Configured_agent_key_max_age_expires_key_and_rotated_key_or_new_agent_remains_usable()
    {
        await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:AgentKeys:MaxAgeDays"] = "30",
        });
        using var agentHttp = factory.CreateAgentClient();
        using var beforeExpiry = await agentHttp.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Forbidden, beforeExpiry.StatusCode);

        factory.Clock.Advance(TimeSpan.FromDays(31));
        using var expired = await agentHttp.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        using (var auditScope = factory.Services.CreateScope())
        {
            var db = auditScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.True(await db.AuditEvents.AnyAsync(e =>
                e.EventType == "auth.failure" && e.ReasonCode == "agent_key_expired"));
        }

        // Rotating sets KeyRotatedAt to the current gateway time and gives the agent a fresh lifespan.
        using var admin = factory.CreateAdminClient();
        using var rotated = await admin.PostAsync($"/api/admin/agents/{DevDataSeeder.StandardAgentId}/rotate-key", null);
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        using var rotatedBody = System.Text.Json.JsonDocument.Parse(await rotated.Content.ReadAsStringAsync());
        var freshKey = rotatedBody.RootElement.GetProperty("apiKey").GetString();
        Assert.False(string.IsNullOrWhiteSpace(freshKey));
        using var freshClient = factory.CreateAgentClient(freshKey);
        using var fresh = await freshClient.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Forbidden, fresh.StatusCode);
        using var oldAfterRotation = await agentHttp.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Unauthorized, oldAfterRotation.StatusCode);
    }

    [Fact]
    public async Task Agent_key_source_cidr_denies_non_matching_source_and_invalid_network_fails_startup()
    {
        await using (var deniedFactory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:AgentKeys:AllowedSourceCidrs:0"] = "203.0.113.0/24",
        }))
        {
            using var deniedClient = deniedFactory.CreateAgentClient();
            using var denied = await deniedClient.GetAsync("/api/admin/session");
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            using var scope = deniedFactory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.True(await db.AuditEvents.AnyAsync(e =>
                e.EventType == "auth.failure" && e.ReasonCode == "agent_source_not_allowed"));
        }

        await using (var allowedFactory = new TestGatewayFactory(
            services => services.AddSingleton<IStartupFilter, LoopbackRemoteIpStartupFilter>(),
            new Dictionary<string, string?>
            {
                ["Gateway:AgentKeys:AllowedSourceCidrs:0"] = "127.0.0.1/32",
            }))
        {
            using var allowedClient = allowedFactory.CreateAgentClient();
            using var allowed = await allowedClient.GetAsync("/api/admin/session");
            Assert.Equal(HttpStatusCode.Forbidden, allowed.StatusCode);
        }

        await using var invalidFactory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:AgentKeys:AllowedSourceCidrs:0"] = "999.1.1.1/99",
        });
        var error = Assert.Throws<InvalidOperationException>(() => invalidFactory.CreateClient());
        Assert.Contains("AllowedSourceCidrs", error.Message, StringComparison.Ordinal);

        Assert.True(ClientIpResolver.MatchesCidr("10.20.30.40", "10.20.0.0/16"));
        Assert.False(ClientIpResolver.MatchesCidr("10.21.30.40", "10.20.0.0/16"));
        Assert.True(ClientIpResolver.MatchesCidr("2001:db8::1", "2001:db8::/32"));
        Assert.False(ClientIpResolver.MatchesCidr("not-an-ip", "10.0.0.0/8"));
        Assert.False(ClientIpResolver.IsValidNetworkOrAddress("10.0.0.0/33"));
    }

    [Fact]
    public async Task Agent_key_max_age_zero_disables_expiry_and_out_of_range_values_fail_startup()
    {
        await using (var disabled = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:AgentKeys:MaxAgeDays"] = "0",
        }))
        {
            disabled.Clock.Advance(TimeSpan.FromDays(3650));
            using var agentClient = disabled.CreateAgentClient();
            using var response = await agentClient.GetAsync("/api/admin/session");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        foreach (var invalid in new[] { "-1", "3651" })
        {
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:AgentKeys:MaxAgeDays"] = invalid,
            });
            var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("MaxAgeDays", error.Message, StringComparison.Ordinal);
        }
    }

    private sealed class LoopbackRemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                await nextMiddleware();
            });
            next(app);
        };
    }
}
