// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// A red fix ready to be cut: the reader already checked every condition the cut needs. Why names a
// red with no fix merged that the release job acts on itself (ReleaseJob.Halving, or ReleaseJob.Capped
// while no open PR of the red's own is awaited).
public sealed record ReleaseCandidate(int Story, string Workflow, string? Sha, string? Why = null);
