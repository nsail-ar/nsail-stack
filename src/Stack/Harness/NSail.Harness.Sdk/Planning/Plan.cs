// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// Andon: the products whose failed cut holds the harness; while any is lit, Items is release work only.
// Stuck: the stories whose open PR stands red or in conflict that nothing holds and no worker plans.
public sealed record Plan(IReadOnlyList<WorkItem> Items, IReadOnlyList<Chore> Chores, IReadOnlyList<string> Notes)
{
    public IReadOnlyList<Andon> Andon { get; init; } = [];

    public IReadOnlyList<StuckStory> Stuck { get; init; } = [];
}

// A story no worker plans, at the head of the PR that stands for it; Note is what the plan says of it.
public sealed record StuckStory(int Story, string Sha, string Note);
