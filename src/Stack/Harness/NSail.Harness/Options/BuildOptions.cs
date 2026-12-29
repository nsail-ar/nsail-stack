// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// How a repository is built and tested, for the harness's own gate and suites (Builds). Roots: the
// folders whose changes seed projects (empty: the whole tree); a Markdown change outside them is prose, any other builds it all. A
// change matching Everything (file names or patterns, paths, folders or globs) builds the whole solution, and
// so runs Npm: build configuration, and what the Npm scripts judge. Tests: the test
// projects the gate runs, by file name; TestFilter narrows them (the browser suites stay out).
// Integration: the packages or projects whose reference makes a test project an integration one (it
// needs a real database): the gate builds it and runs it only under GateIntegration, and a Release
// worker's integration suite runs every one of them. Empty: the gate runs them all.
// Owners: a folder (repository-relative) to the project that builds it, for files no project sits
// above (a front end built by a host project): a change under the folder seeds that project.
// Unbuilt: folders or globs whose changes build nothing, as Markdown does. Everything wins over both.
public sealed class BuildOptions
{
    public string Kind { get; set; } = "DotNet";
    public string Solution { get; set; } = "";
    public List<string> Roots { get; set; } = [];
    public List<string> Everything { get; set; } = ["*.sln", "*.slnx", "global.json", "*.props", "*.targets", "nuget.config", ".editorconfig", "Directory.Build.rsp", "*.globalconfig"];
    public Dictionary<string, string> Owners { get; set; } = [];
    public List<string> Unbuilt { get; set; } = [];
    public string Tests { get; set; } = "*.Tests.csproj";
    public string? TestFilter { get; set; }
    public List<string> Integration { get; set; } = [];
    public string Configuration { get; set; } = "Release";
    public List<string> RestoreArgs { get; set; } = [];

    // The root npm scripts a suite and a gate that builds the whole solution run, after `npm ci` and the
    // .NET build and before its tests (a repository that ships an npm workspace beside its solution): the
    // files they judge belong in Everything. Empty: npm is not run.
    public List<string> Npm { get; set; } = [];

    // The gate also runs the affected integration test projects, the integration suite's own reds left
    // out. A machine where an endpoint the integration worker's When names as Reachable does not answer
    // leaves them to the integration suite, as it does when the whole solution is affected.
    public bool GateIntegration { get; set; }

    // The parts of the repository (folder patterns, as "src/Kits/*"; a part is named by the folder
    // the pattern matches): the gate's integration projects and browser classes run for the parts a
    // change touches — a test project of a touched part's name, a class that opened a page of one —
    // rather than for everything that builds on them; a project in no part (an app's tests, which
    // compose what they reference) whenever the change affects it. Empty: for every project the change affects.
    public List<string> Parts { get; set; } = [];

    // The one budget, in minutes, of a PR's selected run: the affected integration projects and the
    // classes of each browser suite a change can break (SuiteRecords.Select), class by class, at the
    // minutes their last cut took, by the fleet's newest record of each suite (FleetRecords). The classes
    // a suite always runs go first and run whatever they take, then the tests the story's analysis listed
    // (StoryTests), whether the change reaches them or not, then those whose own file changed, then the
    // rest and the integration projects, the cheapest first; what does not fit, has no record, or this
    // machine cannot run, the cut runs, and with the whole solution affected so does all but the classes a
    // suite always runs and the listed tests. Zero: no browser class runs, and the integration projects run with no budget.
    public int GateMinutes { get; set; }

    // The test projects, by file name, the harness itself runs on a builder's commits before it pushes
    // them (tests that read the tree and need nothing running): a red goes back to the same builder in
    // the same voyage, and the push waits for its fix (DevJob). A run that names no failed test — out
    // of GuardMinutes, a build that broke — holds nothing: the push goes up and the gate judges it.
    // Empty: no push is judged before the gate.
    public List<string> Guards { get; set; } = [];

    // The path globs whose files make the carry of a fix from its line's branch a builder's and a reviewer's,
    // however cleanly it picks (DevJob): files that must reach the default branch as the line holds them, where
    // a pick that applies in text proves nothing. Empty: a clean pick lands on its gate's green with no read.
    public List<string> CarryRead { get; set; } = [];

    // The most a run of the Guards takes, in minutes, and the most it waits for its build turn; what is left
    // of the voyage's own time bounds both.
    public int GuardMinutes { get; set; } = 10;
}
