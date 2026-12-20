using System.Text.Json;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.WorkIq;

/// <summary>
/// AGW-WIQ-001: the provider behind the Work IQ catalogue tools. It runs only inside <see cref="ToolExecutionPipeline"/>, after
/// policy, rate limit, approval and the on-behalf-of exchange, so it receives one downstream credential per call. It builds a
/// client for that call and gives the client a token source that answers only for the fixed Work IQ scope. It never logs a
/// question, an answer, a token or a response body, and it turns every client failure into a provider code with a safe message.
/// </summary>
public sealed class WorkIqToolProvider(IHttpClientFactory httpClients, IOptions<GatewaySettings> settings) : IMicrosoft365Provider
{
    /// <summary>The connection provider id. Matches <c>MsalConnectionTokenService.WorkIqProvider</c>.</summary>
    public const string Id = "workiq";

    /// <summary>The HTTP client name. Redirects are not followed, because <see cref="WorkIqMcpClient"/> refuses them itself.</summary>
    public const string HttpClientName = "workiq";

    public string ProviderId => Id;
    public string DataSource => "Work IQ MCP";
    public bool IsSynthetic => false;

    public Task<ProviderResult> ExecuteAsync(
        IdentityContext identity,
        JsonElement arguments,
        DownstreamCredential? credential,
        CancellationToken cancellationToken)
    {
        if (credential is null || string.IsNullOrEmpty(credential.AccessToken))
        {
            throw new ProviderException("workiq_token_unavailable", "No delegated Work IQ token is available for this request.");
        }

        var client = new WorkIqMcpClient(httpClients.CreateClient(HttpClientName), settings.Value, new SingleScopeTokenSource(credential.AccessToken));
        return identity.Operation switch
        {
            "m365_workiq_ask" => AskAsync(client, arguments, cancellationToken),
            "m365_workiq_retrieve" => RetrieveAsync(client, arguments, cancellationToken),
            _ => throw new ProviderException("provider_operation_unsupported", "The Work IQ provider does not run that operation."),
        };
    }

    public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
        // No network probe: a probe needs a delegated token for a user, which the health check does not have.
        Task.FromResult(new ProviderHealth(
            ProviderHealthStatus.Unverified,
            "Work IQ is a preview integration. It is not live-verified, and no tenant probe is made.",
            DateTimeOffset.UtcNow,
            LiveVerified: false));

    private static async Task<ProviderResult> AskAsync(WorkIqMcpClient client, JsonElement arguments, CancellationToken cancellationToken)
    {
        var question = arguments.GetProperty("question").GetString() ?? string.Empty;
        try
        {
            var answer = await client.AskAsync(question, cancellationToken);
            var data = JsonSerializer.SerializeToElement(new { response = answer.Response, conversationId = answer.ConversationId });
            return new ProviderResult(data, "Work IQ MCP", IsSynthetic: false);
        }
        catch (WorkIqException ex)
        {
            throw new ProviderException(ex.Code, ex.Message);
        }
    }

    private static async Task<ProviderResult> RetrieveAsync(WorkIqMcpClient client, JsonElement arguments, CancellationToken cancellationToken)
    {
        var query = arguments.GetProperty("query").GetString() ?? string.Empty;
        string? strategy = arguments.TryGetProperty("strategy", out var value) ? value.GetString() : null;
        try
        {
            var result = await client.RetrieveAsync(query, strategy, cancellationToken);
            var data = JsonSerializer.SerializeToElement(new
            {
                results = result.Results.Select(item => new { id = item.Id, markdown = item.Markdown, webUrl = item.WebUrl }),
                withheldCount = result.WithheldCount,
            });
            return new ProviderResult(data, "Work IQ MCP", IsSynthetic: false);
        }
        catch (WorkIqException ex)
        {
            throw new ProviderException(ex.Code, ex.Message);
        }
    }

    /// <summary>Holds one delegated token for one call. It answers only the fixed Work IQ scope, for any other scope it answers null.</summary>
    private sealed class SingleScopeTokenSource(string accessToken) : IWorkIqTokenSource
    {
        public Task<string?> GetAccessTokenAsync(string scope, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(string.Equals(scope, WorkIqMcpClient.Scope, StringComparison.Ordinal) ? accessToken : null);
    }
}
