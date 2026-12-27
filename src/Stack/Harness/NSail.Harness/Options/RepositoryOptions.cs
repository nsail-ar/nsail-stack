// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// A repository a story may be built in: `owner/name` on its provider, the prefix of the branches the
// harness cuts there, and the area label that routes a story to it (none: the default repository).
public sealed class RepositoryOptions
{
    public string Provider { get; set; } = "GitHub";
    public string Name { get; set; } = "";
    public string BranchPrefix { get; set; } = "story";
    public string? Label { get; set; }

    // The logins whose PRs are the crew's here; none: any author of a PR headed in this repository.
    public List<string> Authors { get; set; } = [];

    // The branch stories land on and every slot starts from.
    public string DefaultBranch { get; set; } = "main";

    // How the harness builds and tests it; none: the workers that build name a Command instead.
    public BuildOptions? Build { get; set; }

    // Another repository whose story PRs the harness gates, reads and lands as the default one's (the
    // default's always are, once the settings name a Verify worker over PRs, enabled here or not): its Build is the gate's, and no CI of its own decides.
    // False: its own CI judges its PRs and its own review reads them.
    public bool Gated { get; set; }

    // How the default repository names the version of this one it builds against; none: this
    // repository's work reaches a release by no pin, and a story built here ships with any release.
    public PinOptions? Pin { get; set; }
}

// A file of the default repository, a pattern whose one group is the version, and the reference
// in this repository that version is (`v{version}`): a release holds a merge here when the
// version its tag pins holds it.
public sealed class PinOptions
{
    public string File { get; set; } = "";
    public string Pattern { get; set; } = "";
    public string Ref { get; set; } = "{version}";

    // The head (`stack/v{version}`) of the PR this repository's release opens in the default one to move
    // the pin: the gate judges it, a green one lands with no read, and a red one goes to the story that
    // owns the adaptation (PinBumps). None: the pin moves by no PR of the harness's.
    public string? Branch { get; set; }

    // The window its PR is gated and lands in (a Start and an End, read like a worker's Schedule): every
    // pin moves every project, so each landing lapses every green of the default repository. Outside it
    // the PR waits, and so do the stories that wait for the pin; one whose released story is a failed
    // release's fix goes at once. None: it lands whenever its gate is green.
    public ScheduleCondition? Lands { get; set; }
}
