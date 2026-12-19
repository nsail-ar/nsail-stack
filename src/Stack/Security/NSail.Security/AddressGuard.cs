// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Net.Sockets;

namespace NSail.Security;

/// <summary>Opens an outbound connection to a host a tenant chose only when every address the
/// name resolves to now is public (<see cref="PrivateHost.Is(IPAddress)"/>), and dials the address
/// it judged, never a second resolution of the name: a name repointed after it was saved, or a
/// redirect, does not reach the server's own network.</summary>
public static class AddressGuard
{
    /// <summary>A socket connected to <paramref name="host"/>, for a client that takes one it
    /// did not open (an SMTP client). Throws <see cref="PrivateAddressException"/> before
    /// anything is dialled when the host is or resolves to a non-public address.</summary>
    public static Task<Socket> Connect(string host, int port, CancellationToken cancellationToken = default)
    {
        return Connect(host, port, Dns.GetHostAddressesAsync, PrivateHost.Is, cancellationToken);
    }

    /// <summary>A handler whose every connection, a redirect's included, goes through
    /// <see cref="Connect(string, int, CancellationToken)"/>. It uses no proxy: through one, the
    /// guard would judge the proxy's address and not the host's.</summary>
    public static SocketsHttpHandler Handler()
    {
        return Handler(Dns.GetHostAddressesAsync, PrivateHost.Is);
    }

    internal static SocketsHttpHandler Handler(
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPAddress, bool> refuses)
    {
        return new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = await Connect(context.DnsEndPoint.Host, context.DnsEndPoint.Port, resolve, refuses, cancellationToken);

                return new NetworkStream(socket, ownsSocket: true);
            },
        };
    }

    internal static async Task<Socket> Connect(
        string host,
        int port,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPAddress, bool> refuses,
        CancellationToken cancellationToken)
    {
        host = host.Trim().Trim('[', ']').TrimEnd('.');

        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await resolve(host, cancellationToken);

        if (addresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        // Any one non-public address refuses the name: which of them a client would dial is not
        // the caller's to pick, and a name that answers both is the rebinding shape.
        if (addresses.FirstOrDefault(refuses) is { } refused)
        {
            throw new PrivateAddressException(host, refused);
        }

        SocketException? last = null;

        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);

                return socket;
            }
            catch (SocketException exception)
            {
                socket.Dispose();
                last = exception;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw last!;
    }
}
