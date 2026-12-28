// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Builds;

// One run of a repository's guards (IBuilder.Guards). Tested: it built and reached its tests, and the result's
// output is its test step's alone — a red is read only off that, since a restore or a build, failed or not,
// writes lines a failed test's name reads as (a package's download it tried again).
public sealed record GuardRun(ShellResult Result, bool Tested);
