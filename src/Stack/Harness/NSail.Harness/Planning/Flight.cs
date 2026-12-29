// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// What is running already: this harness's own jobs, and the release workflows the code host runs.
// ReviewPrs: the default repository's PRs a Review or a Gate is on, but a gate that let its story go
// to run its selected run beside the review (JobContext.Freed).
public sealed record Flight(
    IReadOnlySet<int> DevStories,
    IReadOnlySet<int> ReviewPrs,
    IReadOnlySet<int> AnalyzeStories,
    bool QaRunning,
    IReadOnlySet<string> ReleaseWorkflows)
{
    // The PRs of another repository (RepositoryOptions.Gated) a Review or a Gate is on: a number is
    // only its repository's.
    public IReadOnlySet<(string Repo, int Pr)> ReviewElsewhere { get; init; } = new HashSet<(string, int)>();

    // Whether a Review or a Gate is on this PR, `home` being the default repository.
    public bool Reviewing(string repo, int pr, string home)
    {
        return repo == home ? ReviewPrs.Contains(pr) : ReviewElsewhere.Contains((repo, pr));
    }

    // A gate of main's head is running on this machine.
    public bool MainGating { get; init; }

    // The stories a QA walk of this machine is on.
    public IReadOnlySet<int> TestStories { get; init; } = new HashSet<int>();

    // The releases a walk of this machine is shipping, by tag.
    public IReadOnlySet<string> ShipTags { get; init; } = new HashSet<string>();

    public static Flight Empty { get; } = new(new HashSet<int>(), new HashSet<int>(), new HashSet<int>(), false, new HashSet<string>());
}
