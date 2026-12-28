// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Builds;

// One run of a repository's guards (IBuilder.Guards). Tested: it built and reached its tests — a red is
// read only off such a run, since a restore or a build that fails writes lines a failed test's name reads as.
public sealed record GuardRun(ShellResult Result, bool Tested);
