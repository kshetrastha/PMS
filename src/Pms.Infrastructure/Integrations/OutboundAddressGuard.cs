using System.Net;
using System.Net.Sockets;

namespace Pms.Infrastructure.Integrations;

/// <summary>
/// Phase 10 (S5): outbound interface calls go to a URL an administrator types in. To stop that URL reaching the server's own
/// network (the database, the metadata endpoint 169.254.169.254, other containers), the connection is refused when the host
/// resolves to a loopback, private, link-local, shared or multicast address. The check runs when the socket connects, so a DNS
/// answer that changes after validation (DNS rebinding) cannot get around it. <c>Integrations:AllowPrivateTargets</c> turns it
/// off (it is off in Development, for a vendor simulator on localhost).
/// </summary>
public static class OutboundAddressGuard
{
    public static SocketsHttpHandler CreateHandler() => new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AllowAutoRedirect = false, // a redirect could point anywhere; vendors get the final URL in the settings
        ConnectCallback = async (context, ct) =>
        {
            var addresses = IPAddress.TryParse(context.DnsEndPoint.Host, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            var allowed = addresses.Where(IsPublic).ToArray();
            if (allowed.Length == 0)
                throw new HttpRequestException(HttpRequestError.ConnectionError,
                    $"Refused to connect to {context.DnsEndPoint.Host}: it is not a public internet address.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 0                                   // 0.0.0.0/8 "this network"
                     || b[0] == 10                               // 10.0.0.0/8 private
                     || b[0] == 100 && b[1] is >= 64 and <= 127  // 100.64.0.0/10 shared (carrier-grade NAT)
                     || b[0] == 127                              // loopback
                     || b[0] == 169 && b[1] == 254               // link-local, cloud metadata
                     || b[0] == 172 && b[1] is >= 16 and <= 31   // 172.16.0.0/12 private
                     || b[0] == 192 && b[1] == 168               // 192.168.0.0/16 private
                     || b[0] == 192 && b[1] == 0 && b[2] == 0    // 192.0.0.0/24 protocol assignments
                     || b[0] == 198 && b[1] is 18 or 19          // 198.18.0.0/15 benchmarking
                     || b[0] >= 224);                            // multicast and reserved
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast
                     || (b[0] & 0xFE) == 0xFC                    // fc00::/7 unique local
                     || ip.IsIPv6Teredo);
        }
        return false;
    }
}
