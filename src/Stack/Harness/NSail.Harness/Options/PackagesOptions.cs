// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// The packages a Release worker's cut ships (WorkerOptions.Packages) in place of an image: packed
// from the build its suite tested, at the cut's version, pushed to a feed, and attached to the
// release's page with the npm workspaces' tarballs, so a later publish to a public shelf ships the
// very files the suite ran.
public sealed class PackagesOptions
{
    // The solution or project `dotnet pack` packs, repository-relative.
    public string? Pack { get; set; }

    // The NuGet feed the packages are pushed to, with the registry's token (HarnessOptions.Registry).
    public string? Feed { get; set; }

    // The npm workspaces packed at the cut's version, by folder (repository-relative), each one built
    // first (its `build` script). A dependency one of them already declares on another moves to the
    // same version.
    public List<string> Npm { get; set; } = [];
}
