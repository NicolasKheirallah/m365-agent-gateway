using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Two-approver rule over the admin approval endpoints (AGW-APR-008). Each approver is a distinct Entra object ID, so
/// the first decision is recorded, a repeat by the same approver is refused with 403, and a second distinct approver
/// completes the approval. The approval view exposes the required count and the first approver.
/// </summary>
[Trait("Category", "Security")]
public sealed class TwoApproverHttpTests : IDisposable
{
    private const string ApproverA = "bbbbbbbb-0000-4000-8000-000000000001";
    private const string ApproverB = "bbbbbbbb-0000-4000-8000-000000000002";

    private readonly TestSigningAuthority _authority = new();
    private readonly TestGatewayFactory _factory;

    public TwoApproverHttpTests()
    {
        var configSource = new TestEntraConfigurationSource(_authority);
        _factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(configSource);
        }, new Dictionary<string, string?>
        {
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
            ["Gateway:Approvals:TwoApprover:Enabled"] = "true",
        });
        _factory.Clock.Set(DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        _factory.Dispose();
        _authority.Dispose();
    }

    private HttpClient ApproverClient(string objectId)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId, objectId: objectId, roles: [GatewayRoles.Approver]));
        return client;
    }

    private async Task<string> CreateHighRiskPendingAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var binding = new ApprovalBinding(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, ToolCatalog.MockTenantId, "two-approver-http-requester",
            "two-approver-http-client", AuthenticationMode.MockDelegated, "m365_send_email", "1.0.0",
            $"two-approver-http-{Guid.NewGuid():N}");
        var pending = await approvals.CreatePendingAsync(binding, "{}", 15, "two-approver-http", CancellationToken.None, ToolRisk.High);
        return pending.Id;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Approve_endpoint_records_the_first_approval_then_completes_with_a_second_distinct_approver()
    {
        var approvalId = await CreateHighRiskPendingAsync();
        using var firstApprover = ApproverClient(ApproverA);

        using var first = await firstApprover.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "first look" });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await ReadJsonAsync(first);
        Assert.Equal("first_approval_recorded", firstBody.GetProperty("reasonCode").GetString());
        var firstView = firstBody.GetProperty("approval");
        Assert.Equal("pending", firstView.GetProperty("status").GetString());
        Assert.Equal(2, firstView.GetProperty("requiredApprovals").GetInt32());
        Assert.Equal(ApproverA, firstView.GetProperty("firstApprovedBy").GetString());
        Assert.Equal("first look", firstView.GetProperty("firstApprovalComment").GetString());

        using var repeat = await firstApprover.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "again" });
        Assert.Equal(HttpStatusCode.Forbidden, repeat.StatusCode);
        Assert.Equal("distinct_approver_required", (await ReadJsonAsync(repeat)).GetProperty("reasonCode").GetString());

        using var secondApprover = ApproverClient(ApproverB);
        using var second = await secondApprover.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "second look" });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondBody = await ReadJsonAsync(second);
        Assert.Equal("approved", secondBody.GetProperty("reasonCode").GetString());
        var secondView = secondBody.GetProperty("approval");
        Assert.Equal("approved", secondView.GetProperty("status").GetString());
        Assert.Equal(ApproverB, secondView.GetProperty("decidedBy").GetString());
        Assert.Equal(ApproverA, secondView.GetProperty("firstApprovedBy").GetString());
    }
}
