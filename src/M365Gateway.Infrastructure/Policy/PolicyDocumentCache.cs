using System.Collections.Concurrent;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Policy;

/// <summary>
/// Parse-once cache of policy documents (AGW-POL-010), keyed by policy identifier and version.
/// It cannot serve a stale policy: an entry is used only when both its version and its exact stored text match
/// the row the caller just read. Callers still read the policy row on every request, so a change written by any
/// administrator, on any instance, is seen at once. Documents that fail to parse are never cached.
/// </summary>
public sealed class PolicyDocumentCache
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Func<string, PolicyDocument> _parse;

    public PolicyDocumentCache() : this(PolicyJson.Deserialize)
    {
    }

    /// <summary>Test seam: the parser is injected so that tests can count parses.</summary>
    public PolicyDocumentCache(Func<string, PolicyDocument> parse)
    {
        _parse = parse;
    }

    public PolicyDocument Get(PolicyEntity policy) => Get(policy.Id, policy.Version, policy.DocumentJson);

    /// <summary>Returns the parsed document for this exact version and text. Throws <see cref="System.Text.Json.JsonException"/> when the text is invalid.</summary>
    public PolicyDocument Get(string policyId, int version, string documentJson)
    {
        if (_entries.TryGetValue(policyId, out var entry) &&
            entry.Version == version &&
            string.Equals(entry.DocumentJson, documentJson, StringComparison.Ordinal))
        {
            return entry.Document;
        }

        var document = _parse(documentJson);
        _entries[policyId] = new Entry(version, documentJson, document);
        return document;
    }

    private sealed record Entry(int Version, string DocumentJson, PolicyDocument Document);
}
