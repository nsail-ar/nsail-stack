// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Storage.Providers;

// Where the install stores, unsealed: the one shape every provider reads, and deliberately
// vendor-free — an address, the place inside it, and the pair that opens it. A provider takes
// what it needs and ignores the rest, which is why there is one target instead of a settings
// type per provider the screen would have to grow a form for. Branch and LinkTemplate are a
// repository's: the ref objects are committed to, and the address pattern they are read at.
public sealed record StorageTarget(
    string Provider,
    string Endpoint,
    string Region,
    string Container,
    string AccessKey,
    string SecretKey,
    string Branch = "",
    string LinkTemplate = "")
{
    public static readonly StorageTarget None = new("", "", "", "", "", "");

    // The install's own target (StorageOptions), which the install chose; a settings row's
    // address was chosen by a tenant, and a provider that connects out guards it.
    public bool IsInstall { get; init; }

    public bool IsConfigured
    {
        get { return Provider.Length > 0 && Container.Length > 0; }
    }
}
