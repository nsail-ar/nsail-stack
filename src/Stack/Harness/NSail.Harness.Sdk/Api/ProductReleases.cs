// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// How a product's versions stand on the board, read at once: whoever promotes one asks here whether it was walked. One it
// does not name is one nobody judged. Product: its tag's lowercase segment (`optical/v1.9.0` → `optical`).
public sealed record ProductReleases(string Product, DateTimeOffset ReadAt, IReadOnlyList<ReleaseStanding> Versions);

// A version (`x.y.z`) and its release issue. Walked: that issue is closed, which is what says every story of it was
// walked, or signed by a person where it could not be.
public sealed record ReleaseStanding(string Version, int Issue, bool Walked);
