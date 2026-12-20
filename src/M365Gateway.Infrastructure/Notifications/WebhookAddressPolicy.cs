using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace M365Gateway.Infrastructure.Notifications;

/// <summary>Raised when a webhook destination resolves only to addresses the policy refuses (AGW-APR-004, SSRF guard).</summary>
public sealed class WebhookAddressRefusedException(string message) : Exception(message);

/// <summary>
/// Destination policy for outbound webhooks. Unspecified, multicast and broadcast addresses are always refused.
/// Loopback, private, link-local, shared (CGNAT) and other reserved ranges are refused unless the operator sets
/// Gateway:ApprovalWebhook:AllowPrivateAddresses. The check runs on every resolved address at connect time, so
/// a DNS answer cannot move a request to a refused range after validation.
/// </summary>
public static class WebhookAddressPolicy
{
    public static bool IsAllowed(IPAddress address, bool allowPrivate)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IsUnspecifiedOrMulticast(address)) return false;
        return allowPrivate || !IsPrivateOrReserved(address);
    }

    /// <summary>Resolves the host and returns only the addresses the policy allows. Throws when none are allowed.</summary>
    public static async Task<IPAddress[]> ResolveAllowedAsync(string host, bool allowPrivate, CancellationToken cancellationToken)
    {
        var literal = host.Trim('[', ']');
        IPAddress[] addresses;
        if (IPAddress.TryParse(literal, out var parsed))
        {
            addresses = [parsed];
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        }
        var allowed = addresses.Where(a => IsAllowed(a, allowPrivate)).ToArray();
        if (allowed.Length == 0)
        {
            throw new WebhookAddressRefusedException("The webhook destination resolves only to addresses the webhook policy refuses.");
        }
        return allowed;
    }

    /// <summary>
    /// Builds the production handler. Automatic redirects and proxies are off, and every new connection is checked, so
    /// the address that is checked is the address that is connected to.
    /// </summary>
    /// <summary>
    /// True when the value is an absolute HTTPS URL with no credentials or fragment, and its host is public unless
    /// <paramref name="allowPrivate"/> is set. Shared by the approval webhook and the SIEM stream (AGW-APR-004, AGW-OBS-003).
    /// </summary>
    public static bool IsValidHttpsUrl(string? value, bool allowPrivate)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)) return false;
        var host = uri.Host.Trim('[', ']');
        if (string.IsNullOrEmpty(host)) return false;
        if (!allowPrivate && (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        return !IPAddress.TryParse(host, out var address) || IsAllowed(address, allowPrivate);
    }

    public static SocketsHttpHandler CreateHandler(bool allowPrivate) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectCallback = async (context, cancellationToken) =>
        {
            var endpoint = context.DnsEndPoint;
            var addresses = await ResolveAllowedAsync(endpoint.Host, allowPrivate, cancellationToken);
            SocketException? last = null;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    // Connect to the address that was checked, not to a fresh DNS answer.
                    await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (SocketException ex)
                {
                    socket.Dispose();
                    last = ex;
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
            throw new HttpRequestException("The webhook destination did not accept a connection.", last);
        },
    };

    private static bool IsUnspecifiedOrMulticast(IPAddress address)
    {
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;
        var bytes = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            // 224.0.0.0/4 multicast, 240.0.0.0/4 reserved, and 255.255.255.255 broadcast.
            System.Net.Sockets.AddressFamily.InterNetwork => bytes[0] >= 224,
            // ff00::/8 multicast.
            System.Net.Sockets.AddressFamily.InterNetworkV6 => bytes[0] == 0xFF,
            _ => true,
        };
    }

    private static bool IsPrivateOrReserved(IPAddress address)
    {
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 0                                   // 0.0.0.0/8 this network
                || b[0] == 10                                  // 10.0.0.0/8 private
                || b[0] == 127                                 // 127.0.0.0/8 loopback
                || (b[0] == 169 && b[1] == 254)                // 169.254.0.0/16 link-local, including cloud metadata
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)   // 172.16.0.0/12 private
                || (b[0] == 192 && b[1] == 168)                // 192.168.0.0/16 private
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)     // 192.0.0.0/24 IETF protocol assignments
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)  // 100.64.0.0/10 shared (CGNAT)
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19)); // 198.18.0.0/15 benchmarking
        }
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(address)) return true;    // ::1
            var b = address.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC                       // fc00::/7 unique local
                || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)     // fe80::/10 link-local
                || (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0);    // fec0::/10 site-local (deprecated)
        }
        return true;
    }
}
