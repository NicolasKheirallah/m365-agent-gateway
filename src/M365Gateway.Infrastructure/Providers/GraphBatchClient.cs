using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

public sealed record GraphBatchSubRequest(string Id, string RelativeUrl);

public sealed record GraphBatchSubResponse(string Id, int Status, JsonElement Body);

/// <summary>
/// Bounded Microsoft Graph JSON batching client for multi-item GET reads (<c>POST /v1.0/$batch</c>, AGW-GRAPH-005).
/// Enforces Graph's 20-request per batch limit and restricts sub-requests strictly to relative GET paths.
/// </summary>
public static class GraphBatchClient
{
    public const int MaxRequestsPerBatch = 20;

    public static async Task<IReadOnlyList<GraphBatchSubResponse>> ExecuteGetBatchAsync(
        HttpMessageInvoker invoker,
        string graphBaseUrl,
        string accessToken,
        IReadOnlyList<GraphBatchSubRequest> requests,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invoker);
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0) return [];
        if (requests.Count > MaxRequestsPerBatch)
        {
            throw new ProviderException("invalid_arguments", $"Graph JSON batching supports at most {MaxRequestsPerBatch} requests per batch.");
        }

        var batchItems = new List<object>(requests.Count);
        foreach (var item in requests)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.RelativeUrl) ||
                !item.RelativeUrl.StartsWith('/') || item.RelativeUrl.Contains("://", StringComparison.Ordinal) ||
                item.RelativeUrl.Contains("..", StringComparison.Ordinal))
            {
                throw new ProviderException("invalid_arguments", "Batch sub-requests must use relative Graph paths without traversal.");
            }
            batchItems.Add(new { id = item.Id, method = "GET", url = item.RelativeUrl });
        }

        var payload = JsonSerializer.Serialize(new { requests = batchItems });
        var batchUrl = new Uri($"{graphBaseUrl.TrimEnd('/')}/$batch", UriKind.Absolute);
        using var message = new HttpRequestMessage(HttpMethod.Post, batchUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await invoker.SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw GraphMicrosoft365Provider.MapGraphError((int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        if (!document.RootElement.TryGetProperty("responses", out var responsesEl) || responsesEl.ValueKind != JsonValueKind.Array)
        {
            throw new ProviderException("invalid_provider_response", "Microsoft Graph $batch response did not contain a responses array.");
        }

        var results = new List<GraphBatchSubResponse>();
        foreach (var entry in responsesEl.EnumerateArray())
        {
            var id = entry.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? string.Empty : string.Empty;
            var status = entry.TryGetProperty("status", out var stEl) && stEl.ValueKind == JsonValueKind.Number ? stEl.GetInt32() : 500;
            var body = entry.TryGetProperty("body", out var bodyEl) ? bodyEl.Clone() : JsonSerializer.SerializeToElement(new { });
            results.Add(new GraphBatchSubResponse(id, status, body));
        }
        return results;
    }
}
