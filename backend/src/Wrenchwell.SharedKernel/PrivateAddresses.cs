using System.Net;
using System.Net.Sockets;

namespace Wrenchwell.SharedKernel;

/// <summary>
/// The one classification of loopback, private, link-local and other non-public addresses (R6f finding 11), shared by the identity
/// provider policy (Identity PrivateNetworkPolicy) and, from Run 17 R4 (S17-3), the organization's mail server in the hosted edition.
/// </summary>
public static class PrivateAddresses
{
    /// <summary>localhost names and literal addresses that are private (no name resolution).</summary>
    public static bool IsLocalOrPrivateHost(string host, Func<IPAddress, bool>? isPrivate = null)
    {
        var h = host.Trim().TrimEnd('.');
        if (h.StartsWith('[') && h.EndsWith(']')) h = h[1..^1];
        if (h.Equals("localhost", StringComparison.OrdinalIgnoreCase) || h.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(h, out var a) && (isPrivate ?? IsPrivate)(a);
    }

    public static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetwork) return IsPrivateV4(address.GetAddressBytes());
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return true;
        if (address.IsIPv4MappedToIPv6) return IsPrivateV4(address.MapToIPv4().GetAddressBytes());
        var b = address.GetAddressBytes();
        // IPv6 forms that carry an IPv4 address the network may route to: the embedded address decides
        if (b.Take(12).All(x => x == 0)) return IsPrivateV4(b[12..16]); // ::, ::1 and IPv4-compatible ::a.b.c.d
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b.Skip(4).Take(8).All(x => x == 0)) return IsPrivateV4(b[12..16]); // NAT64 64:ff9b::/96
        if (b[0] == 0x20 && b[1] == 0x02) return IsPrivateV4(b[2..6]); // 6to4 2002::/16
        return IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
            || (b[0] & 0xFE) == 0xFC; // RFC 4193 unique local fc00::/7
    }

    private static bool IsPrivateV4(byte[] b) =>
        b[0] is 0 or 10 or 127 || b[0] >= 224 // 0.0.0.0/8, RFC 1918 10/8, loopback, multicast 224/4 and reserved 240/4 (with broadcast)
        || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) // RFC 1918
        || (b[0] == 169 && b[1] == 254) // link-local (cloud metadata)
        || (b[0] == 100 && b[1] is >= 64 and <= 127) // carrier-grade NAT 100.64.0.0/10
        || (b[0] == 198 && b[1] is 18 or 19) // benchmarking 198.18.0.0/15
        || (b[0] == 192 && b[1] == 0 && b[2] == 0); // IETF protocol assignments 192.0.0.0/24
}
