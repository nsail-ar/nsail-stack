// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Builds;

// What builds and tests a repository for the harness: its gate over what a change can affect, and a
// suite run by project and filter. Each run's output is one ShellResult, as a command's would be.
public interface IBuilder
{
    // The projects a change since base can affect, repository-relative; null when no narrower answer
    // can be proven (no base, build configuration changed), empty when nothing builds.
    Task<IReadOnlyList<string>?> Affected(string dir, string? baseSha, CancellationToken ct = default);

    // A checkout that is a head merged with `to`: whether its own work and what the default branch
    // brought from..to meet, one having changed a project the other changed or builds on. Null when
    // it cannot be proven either way.
    Task<bool?> Meets(string dir, string from, string to, CancellationToken ct = default);

    // A checkout's work since base, its uncommitted work included, as the gate builds and tests it:
    // the gate's two solution filters written into the checkout, the solution itself to build when
    // nothing narrower can be proven, and a third over the affected integration test projects, which
    // the builder runs before it pushes; and, given the suites a PR's gate would select by, a file of what
    // its selected run would run of each browser suite. A lane's builder asks it through the `affected` shim.
    Task<Api.AffectedWork> Work(string dir, string baseSha, CancellationToken ct = default, GateSuites? suites = null);

    // Restore, build what the change affects, test the affected test projects, and as the repository's
    // Build asks, its affected integration projects and the browser suites' classes the change can
    // break under one budget (BuildOptions.GateIntegration, GateMinutes); as runAs when it is set. With
    // a selected run to make, `owed` is asked first with what it will run, once the build and unit tests
    // are green: false ends the gate there, green.
    Task<ShellResult> Gate(string dir, string? baseSha, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null, GateSuites? suites = null, Func<IReadOnlyList<SelectedPiece>, Task<bool>>? owed = null);

    // Every integration test project of the repository (BuildOptions.Integration) built and run, its
    // tests narrowed by the filter: the suite a gate leaves out.
    Task<ShellResult> Integration(string dir, string? filter, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null);

    // One test project (a browser suite) built and run, its tests narrowed by the filter.
    Task<ShellResult> Suite(string dir, string project, string? filter, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null);

    // The repository's guard test projects (BuildOptions.Guards) built and run in a checkout as it stands:
    // what a builder's commits are judged by before they are pushed. A builder that runs none tests nothing.
    Task<GuardRun> Guards(string dir, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
    {
        return Task.FromResult(new GuardRun(new ShellResult(2, "This builder runs no guards.", TimedOut: false), Tested: false));
    }

    // One host project published at a version into the output folder: what a release's image is built from.
    Task<ShellResult> Publish(string dir, string project, string version, string output, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null);

    // One solution or project packed at a version into the output folder, from the build a suite ran:
    // what a release's packages are.
    Task<ShellResult> Pack(string dir, string project, string version, string output, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null);
}
