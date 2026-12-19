using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Resolves a stable client IP for rate limiting. X-Forwarded-For is honoured only when the direct
/// peer is an explicitly configured trusted proxy/CIDR, walking right-to-left past trusted hops.
/// This avoids both a global shared bucket behind an ingress and arbitrary header spoofing.
/// </summary>
public sealed class ClientIpResolver(IOptions<GatewaySettings> settings)
{
    public string Resolve(HttpContext context)
    {
        var remote = Normalize(context.Connection.RemoteIpAddress);
        if (remote == "unknown") return remote;
        var trusted = settings.Value.Http.TrustedProxies;
        if (!IsTrustedProxy(context.Connection.RemoteIpAddress, trusted)) return remote;
        var header = context.Request.Headers["X-Forwarded-For"].ToString();
        if (string.IsNullOrWhiteSpace(header)) return remote;
        var rawEntries = header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .TakeLast(20)
            .ToArray();
        if (rawEntries.Length == 0) return remote;
        var entries = new List<string>(rawEntries.Length);
        foreach (var raw in rawEntries)
        {
            if (!IPAddress.TryParse(raw, out var parsed)) return remote;
            entries.Add(Normalize(parsed));
        }
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            if (!trusted.Any(proxy => MatchesCidr(entries[i], proxy))) return entries[i];
        }
        return entries[0];
    }

    /// <summary>
    /// True only when the direct peer matches an explicitly configured trusted proxy or CIDR.
    /// Shared by client-IP attribution and trusted forwarded-scheme resolution.
    /// </summary>
    public static bool IsTrustedProxy(IPAddress? remoteAddress, string[] trustedProxies)
    {
        var remote = Normalize(remoteAddress);
        if (remote == "unknown") return false;
        return trustedProxies.Any(proxy => MatchesCidr(remote, proxy));
    }

    private static string Normalize(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.ToString();
    }

    public static bool MatchesCidr(string candidate, string allowed)
    {
        if (string.IsNullOrWhiteSpace(allowed)) return false;
        if (!IPAddress.TryParse(candidate, out var candidateAddress)) return false;
        var entry = allowed.Trim();
        var slash = entry.IndexOf('/');
        if (slash < 0)
        {
            return IPAddress.TryParse(entry, out var single) &&
                   Normalize(single) == Normalize(candidateAddress);
        }
        if (!IPAddress.TryParse(entry[..slash], out var networkAddress) ||
            !int.TryParse(entry[(slash + 1)..], out var prefixLength))
        {
            return false;
        }
        if (networkAddress.AddressFamily != candidateAddress.AddressFamily) return false;
        var networkBytes = networkAddress.GetAddressBytes();
        var candidateBytes = candidateAddress.GetAddressBytes();
        if (networkBytes.Length != candidateBytes.Length) return false;
        var maxBits = networkBytes.Length * 8;
        if (prefixLength < 0 || prefixLength > maxBits) return false;
        var fullBytes = prefixLength / 8;
        var remainingBits = prefixLength % 8;
        for (var i = 0; i < fullBytes; i++)
        {
            if (networkBytes[i] != candidateBytes[i]) return false;
        }
        if (remainingBits == 0) return true;
        var mask = (byte)(0xFF << (8 - remainingBits));
        return (networkBytes[fullBytes] & mask) == (candidateBytes[fullBytes] & mask);
    }

    public static bool IsValidNetworkOrAddress(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry)) return false;
        var value = entry.Trim();
        var slash = value.IndexOf('/');
        string addressText;
        int? prefix = null;
        if (slash < 0) addressText = value;
        else
        {
            addressText = value[..slash];
            if (!int.TryParse(value[(slash + 1)..], out var parsedPrefix)) return false;
            prefix = parsedPrefix;
        }
        if (!IPAddress.TryParse(addressText, out var address) || address.IsIPv4MappedToIPv6) return false;
        if (prefix is null) return true;
        var maxBits = address.GetAddressBytes().Length * 8;
        return prefix >= 0 && prefix <= maxBits;
    }
}
