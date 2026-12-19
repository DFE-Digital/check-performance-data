using System.Net;
using System.Net.Sockets;

namespace DfE.CheckPerformanceData.Web.Common;

/// <summary>
/// The key that the per-client sign-up limit counts against. It is for rate limiting only, and the
/// limiter hashes it before it is stored. The address comes from the forwarded headers, which the
/// service trusts from any peer, so the limit holds only while the ingress is the only path in.
/// </summary>
public static class ClientNetworkKey
{
    /// <summary>The key for a request with no remote address. Every such request shares one
    /// allowance, because an unknown source must not get its own.</summary>
    public const string Unknown = "unknown-client";

    private const int Ipv6PrefixBytes = 8;

    /// <summary>
    /// An IPv4 address as it is. An IPv4-mapped IPv6 address (<c>::ffff:a.b.c.d</c>) as the IPv4
    /// address, so that one client has one key on a dual-stack socket. A native IPv6 address cut to
    /// its /64 network, because one subscriber line usually gets a whole /64 and can use a new
    /// address for each request. The scope id is not part of the key.
    /// </summary>
    public static string For(IPAddress? address)
    {
        if (address is null) return Unknown;
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4().ToString();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, Ipv6PrefixBytes, bytes.Length - Ipv6PrefixBytes);
        return $"{new IPAddress(bytes)}/64";
    }
}
