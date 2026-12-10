// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// How a repository is built and tested, for the harness's own gate and suites (Builds). Roots: the
// folders whose changes seed projects (empty: the whole tree); a Markdown change outside them is prose, any other builds it all. A
// change matching Everything (file names or patterns, paths, folders or globs) builds the whole solution, and
// so runs Npm: build configuration, and what the Npm scripts judge. Tests: the test
// projects the gate runs, by file name; TestFilter narrows them (the browser suites stay out).
// Integration: the packages or projects whose reference makes a test project an integration one (it
// needs what a gate does not bring up, a real database): the gate builds it and does not run it, and
// a Release worker's integration suite runs every one of them. Empty: the gate runs them all.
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
}
