using System.Text.Json;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Parse-once policy cache (AGW-POL-010). The cache can only skip parsing; it must never return a document
/// that differs from the stored text the caller read, whatever the version says.
/// </summary>
[Trait("Category", "Policy")]
public sealed class PolicyDocumentCacheTests
{
    private static string DocumentJson(string description) =>
        PolicyJson.Serialize(PolicyTestData.BasePolicy() with { Description = description });

    private sealed class CountingParser
    {
        public int Calls { get; private set; }

        public PolicyDocument Parse(string json)
        {
            Calls++;
            return PolicyJson.Deserialize(json);
        }
    }

    [Fact]
    public void Unchanged_version_and_text_is_parsed_once_and_the_same_document_is_returned()
    {
        var parser = new CountingParser();
        var cache = new PolicyDocumentCache(parser.Parse);
        var json = DocumentJson("first");

        var first = cache.Get("pol_cache", 3, json);
        var second = cache.Get("pol_cache", 3, json);

        Assert.Same(first, second);
        Assert.Equal(1, parser.Calls);
    }

    [Fact]
    public void A_new_version_is_parsed_again_even_when_the_text_is_identical()
    {
        var parser = new CountingParser();
        var cache = new PolicyDocumentCache(parser.Parse);
        var json = DocumentJson("same text");

        cache.Get("pol_cache", 3, json);
        cache.Get("pol_cache", 4, json);

        Assert.Equal(2, parser.Calls);
    }

    [Fact]
    public void Changed_text_under_the_same_version_is_never_served_from_the_cache()
    {
        var parser = new CountingParser();
        var cache = new PolicyDocumentCache(parser.Parse);

        cache.Get("pol_cache", 3, DocumentJson("before"));
        var after = cache.Get("pol_cache", 3, DocumentJson("after"));

        Assert.Equal("after", after.Description);
        Assert.Equal(2, parser.Calls);
    }

    [Fact]
    public void Documents_that_fail_to_parse_throw_every_time_and_are_not_cached()
    {
        var parser = new CountingParser();
        var cache = new PolicyDocumentCache(parser.Parse);
        const string invalid = """{"schemaVersion": 1, "notAField": true}""";

        Assert.Throws<JsonException>(() => cache.Get("pol_cache", 1, invalid));
        Assert.Throws<JsonException>(() => cache.Get("pol_cache", 1, invalid));
        Assert.Equal(2, parser.Calls);
    }

    [Fact]
    public void The_default_cache_returns_the_same_document_as_direct_deserialization()
    {
        var cache = new PolicyDocumentCache();
        var json = DocumentJson("default parser");

        var cached = cache.Get("pol_default", 1, json);

        Assert.Equal(PolicyJson.Serialize(PolicyJson.Deserialize(json)), PolicyJson.Serialize(cached));
    }
}
