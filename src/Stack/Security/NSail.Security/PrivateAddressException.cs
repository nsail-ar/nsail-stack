// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;

namespace NSail.Security;

/// <summary><see cref="AddressGuard"/> refused a connection because its host is or resolves to a
/// non-public address. Through an <c>HttpClient</c> it arrives as the inner exception of an
/// <see cref="HttpRequestException"/>.</summary>
public sealed class PrivateAddressException : IOException
{
    public PrivateAddressException(string host, IPAddress address)
        : base($"'{host}' resolves to {address}, which is not a public address.")
    {
        Host = host;
        Address = address;
    }

    public string Host { get; }

    public IPAddress Address { get; }
}
