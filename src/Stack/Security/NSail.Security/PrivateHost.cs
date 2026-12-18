// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Net.Sockets;

namespace NSail.Security;

/// <summary>Whether a host a tenant typed into a setting points the server at its own network:
/// an address <see cref="Is(IPAddress)"/> calls non-public, or a name only a local resolver
/// answers. Whether a caller lets such a host through is the caller's own option;
/// <see cref="AddressGuard"/> asks the same of the address a connection actually opens to.</summary>
public static class PrivateHost
{
    /// <summary>True when the host is empty, <c>localhost</c>, <c>*.localhost</c>, <c>*.local</c>,
    /// <c>*.internal</c> or a single-label name, a literal private address (brackets allowed),
    /// or a name any of whose addresses is private. A name that does not resolve now is not
    /// refused for it.</summary>
    public static Task<bool> Is(string host, CancellationToken cancellationToken = default)
    {
        return Is(host, Dns.GetHostAddressesAsync, cancellationToken);
    }

    internal static async Task<bool> Is(string host, Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken)
    {
        host = host.Trim().Trim('[', ']').TrimEnd('.');

        if (IPAddress.TryParse(host, out var literal))
        {
            return Is(literal);
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || !host.Contains('.'))
        {
            return true;
        }

        IPAddress[] addresses;

        try
        {
            addresses = await resolve(host, cancellationToken);
        }
        catch (SocketException)
        {
            // Unresolvable now: the connection fails on its own and says nothing about the network.
            return false;
        }

        return addresses.Any(Is);
    }

    /// <summary>True when the address is in a range the IANA IPv4 and IPv6 Special-Purpose Address
    /// Registries mark as not globally reachable, in multicast, site-local, NAT64 (64:ff9b::/96,
    /// 64:ff9b:1::/48) or 6to4 (2002::/16) space, or is an IPv4-mapped address of any of
    /// them.</summary>
    public static bool Is(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        var ranges = address.AddressFamily == AddressFamily.InterNetworkV6 ? V6 : V4;
        var reachable = address.AddressFamily == AddressFamily.InterNetworkV6 ? V6Reachable : V4Reachable;

        return ranges.Any(range => range.Contains(bytes)) && !reachable.Any(range => range.Contains(bytes));
    }

    // NAT64 and 6to4 embed an IPv4 address the gateway forwards to, so the registry's "globally
    // reachable" says nothing about where the packet lands; they are non-public whole.
    static readonly Range[] V4 =
    [
        new("0.0.0.0", 8),
        new("10.0.0.0", 8),
        new("100.64.0.0", 10),
        new("127.0.0.0", 8),
        new("169.254.0.0", 16),
        new("172.16.0.0", 12),
        new("192.0.0.0", 24),
        new("192.0.2.0", 24),
        new("192.168.0.0", 16),
        new("198.18.0.0", 15),
        new("198.51.100.0", 24),
        new("203.0.113.0", 24),
        new("224.0.0.0", 3),
    ];

    static readonly Range[] V4Reachable =
    [
        new("192.0.0.9", 32),
        new("192.0.0.10", 32),
    ];

    static readonly Range[] V6 =
    [
        new("::", 128),
        new("::1", 128),
        new("64:ff9b::", 96),
        new("64:ff9b:1::", 48),
        new("100::", 64),
        new("2001::", 23),
        new("2001:db8::", 32),
        new("2002::", 16),
        new("3fff::", 20),
        new("5f00::", 16),
        new("fc00::", 7),
        new("fe80::", 10),
        new("fec0::", 10),
        new("ff00::", 8),
    ];

    static readonly Range[] V6Reachable =
    [
        new("2001:1::1", 128),
        new("2001:1::2", 128),
        new("2001:1::3", 128),
        new("2001:3::", 32),
        new("2001:4:112::", 48),
        new("2001:20::", 28),
        new("2001:30::", 28),
    ];

    sealed class Range
    {
        readonly byte[] _prefix;
        readonly int _length;

        public Range(string prefix, int length)
        {
            _prefix = IPAddress.Parse(prefix).GetAddressBytes();
            _length = length;
        }

        public bool Contains(byte[] address)
        {
            for (var bit = 0; bit < _length; bit++)
            {
                var mask = 0x80 >> (bit % 8);

                if ((address[bit / 8] & mask) != (_prefix[bit / 8] & mask))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
