// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// A checkout's work since its merge-base with the default branch, uncommitted work included, as the
// gate builds and tests it. Paths are relative to the checkout.
public sealed class AffectedWork
{
    // What to build: a solution filter, or the solution itself when nothing narrower can be proven;
    // none when nothing a project builds changed.
    public string? Build { get; init; }

    // What to test: a solution filter over the affected test projects the gate runs, the integration
    // ones left out; none when no such project is affected.
    public string? Test { get; init; }

    // What the builder runs before it pushes, and a PR's gate only under GateIntegration: a solution
    // filter over the affected integration test projects (the database suites); none when no such
    // project is affected.
    public string? IntegrationTest { get; init; }

    // What the gate's selected run would run of the browser suites: a file with a line per suite — its
    // project, a tab, the test filter over the classes that fit the PR's budget; none when the repository
    // gives a PR's selected run no minutes, or no suite's record selects a class for this work.
    public string? BrowserTest { get; init; }

    // The projects built, of the solution's.
    public int Projects { get; init; }
    public int Of { get; init; }

    // Affected integration test projects: the builder's to run before it pushes, the integration
    // suite's after.
    public int Integration { get; init; }
}
