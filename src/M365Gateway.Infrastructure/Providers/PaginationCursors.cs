using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// What a pagination cursor is bound to. A cursor is redeemable only by the same tool, agent, tenant,
/// user and arguments it was issued for.
/// </summary>
public sealed record PaginationBinding(string Tool, string AgentId, string TenantId, string UserObjectId, string ArgumentsHash)
{
    public static PaginationBinding For(IdentityContext identity, JsonElement arguments) =>
        new(identity.Operation, identity.AgentId, identity.TenantId, identity.UserObjectId, HashArguments(arguments));

    /// <summary>
    /// Hash of the arguments with the pagination <c>cursor</c> property removed, so page 2 binds to the same
    /// call as page 1. The canonical form sorts keys, so property order does not change the binding.
    /// </summary>
    public static string HashArguments(JsonElement arguments)
    {
        var kept = new JsonObject();
        if (arguments.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in arguments.EnumerateObject())
            {
                if (property.Name == PaginationCursorService.ArgumentName) continue;
                kept[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }
        return ApprovalCanonicalizer.Canonicalize(JsonSerializer.SerializeToElement(kept)).Hash;
    }
}

/// <summary>
/// Seals provider continuations into opaque, tamper-evident, short-lived cursors. The continuation (for Graph,
/// the validated @odata.nextLink; for the mock, an offset) lives only inside the sealed payload, so clients never
/// see a Graph URL or skip token and no pagination state is stored server-side.
/// </summary>
public sealed class PaginationCursorService(IPayloadProtector protector, TimeProvider timeProvider)
{
    public const string ArgumentName = "cursor";
    public const int MaxCursorLength = 8192;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private const string Purpose = "pagination-cursor-v1";

    public string Seal(PaginationBinding binding, string continuation)
    {
        ArgumentException.ThrowIfNullOrEmpty(continuation);
        var expires = timeProvider.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds();
        var payload = new CursorPayload(binding.Tool, binding.AgentId, binding.TenantId, binding.UserObjectId, binding.ArgumentsHash, continuation, expires);
        return protector.Protect(JsonSerializer.Serialize(payload), Purpose);
    }

    /// <summary>Returns the continuation when the cursor is authentic, unexpired and bound to <paramref name="binding"/>.</summary>
    public string Open(string cursor, PaginationBinding binding)
    {
        if (string.IsNullOrEmpty(cursor) || cursor.Length > MaxCursorLength) throw Invalid();

        CursorPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<CursorPayload>(protector.Unprotect(cursor, Purpose));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            throw Invalid();
        }

        if (payload is null
            || payload.Tool != binding.Tool
            || payload.Agent != binding.AgentId
            || payload.Tenant != binding.TenantId
            || payload.User != binding.UserObjectId
            || payload.Args != binding.ArgumentsHash
            || string.IsNullOrEmpty(payload.Next))
        {
            throw Invalid();
        }

        if (timeProvider.GetUtcNow().ToUnixTimeSeconds() >= payload.Exp)
        {
            throw new ProviderException("cursor_expired", "The pagination cursor has expired. Start the list again.");
        }

        return payload.Next;
    }

    private static ProviderException Invalid() =>
        new("invalid_cursor", "The pagination cursor is not valid for this request.");

    private sealed record CursorPayload(string Tool, string Agent, string Tenant, string User, string Args, string Next, long Exp);
}

/// <summary>
/// Accepts a Graph @odata.nextLink only when it is https on the configured Graph host and port and its decoded
/// path is the collection the tool requested. A path ending in "(" is a prefix match for parameterized
/// collections such as search. Anything else is refused and never requested.
/// </summary>
public static class GraphPageLinks
{
    public const int MaxLength = 4096;

    public static Uri Accept(string nextLink, Uri graphBase, string expectedPath)
    {
        if (string.IsNullOrEmpty(nextLink) || nextLink.Length > MaxLength || nextLink.Contains('\\') || nextLink.Split('?')[0].Contains("%2e", StringComparison.OrdinalIgnoreCase))
        {
            throw Refused();
        }
        if (!Uri.TryCreate(nextLink, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0
            || uri.Fragment.Length > 0
            || uri.Port != graphBase.Port
            || !string.Equals(uri.Host, graphBase.Host, StringComparison.OrdinalIgnoreCase))
        {
            throw Refused();
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var pathMatches = expectedPath.EndsWith('(')
            ? path.StartsWith(expectedPath, StringComparison.OrdinalIgnoreCase) && path.EndsWith(')')
            : string.Equals(path, expectedPath, StringComparison.OrdinalIgnoreCase);
        if (!pathMatches) throw Refused();

        return uri;
    }

    private static ProviderException Refused() =>
        new("invalid_provider_response", "Microsoft Graph returned a paging link that was not expected.");
}
