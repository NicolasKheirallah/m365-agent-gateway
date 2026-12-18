namespace M365Gateway.Tests.TestSupport;

public sealed class SimpleHttpClientFactory(Func<string, HttpClient>? factory = null) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => factory?.Invoke(name) ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
}
