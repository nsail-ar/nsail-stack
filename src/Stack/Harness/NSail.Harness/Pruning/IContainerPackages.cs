// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Pruning;

// An organization's container packages on its code host's registry, read and deleted with the token
// Harness:Packages resolves. A read answers whole or throws.
public interface IContainerPackages
{
    Task<IReadOnlyList<string>> Names(string owner, CancellationToken ct = default);

    Task<IReadOnlyList<ContainerVersion>> Versions(string owner, string package, CancellationToken ct = default);

    Task Delete(string owner, string package, long version, CancellationToken ct = default);
}

// One version of a container package: an untagged one is a platform manifest a multi-arch list points at,
// or what a push left behind.
public sealed record ContainerVersion(long Id, DateTimeOffset CreatedAt, IReadOnlyList<string> Tags);
