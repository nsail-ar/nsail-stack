// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Rings;

// The rings of the releases, asked of the Ops that makes them: a release's own, by its product and its issue,
// and the product's test ring. Every ask is safe to repeat, and asking again is how one is followed; a read
// starts nothing. None throws for what Ops does or fails to do: its answer says it.
public interface IRings
{
    Task<RingAnswer> Read(string product, int release, CancellationToken ct = default);

    // `hotfix`: a patch cut from its line's branch, whose ring lives beside the product's open release.
    Task<RingAnswer> Make(string product, int release, string version, bool hotfix, CancellationToken ct = default);

    Task<RingAnswer> Update(string product, int release, string version, CancellationToken ct = default);

    Task<RingAnswer> Remove(string product, int release, CancellationToken ct = default);

    Task<RingAnswer> ReadTest(string product, CancellationToken ct = default);

    Task<RingAnswer> UpdateTest(string product, string version, CancellationToken ct = default);
}
