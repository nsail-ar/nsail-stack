// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// Andon: the products whose failed cut holds the harness; while any is lit, Items is release work only.
// Stuck: the stories whose open PR stands red or in conflict that nothing holds and no worker plans.
// HeldPins: the pin PRs that wait open on a red of their tests.
// AwaitedBuilds: the test tenants whose waiting walks need a build they do not run.
public sealed record Plan(IReadOnlyList<WorkItem> Items, IReadOnlyList<Chore> Chores, IReadOnlyList<string> Notes)
{
    public IReadOnlyList<Andon> Andon { get; init; } = [];

    public IReadOnlyList<StuckStory> Stuck { get; init; } = [];

    public IReadOnlyList<HeldPin> HeldPins { get; init; } = [];

    public IReadOnlyList<AwaitedBuild> AwaitedBuilds { get; init; } = [];
}
