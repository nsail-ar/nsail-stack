// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// The board a pass planned from: its open stories per stage, every stage of the pipeline counted,
// and the held ones, an entry per hold.
public sealed record BoardView(string Repository, DateTimeOffset ReadAt, IReadOnlyList<StageCount> Stages, IReadOnlyList<HeldStory> Held);

public sealed record StageCount(string Stage, int Open);

// Hold: the label that holds the story (`ruling`, `blocked`, `stalled`, `hand`, `unwalkable`), `gate` when
// its PR's gate is red, or `lock` when a harness's job holds its lock (Lock), read ahead of the story's
// other holds.
public sealed record HeldStory(int Story, string Title, string Stage, string Hold)
{
    public HeldLock? Lock { get; init; }
}

// Renewed: when the job last showed alive.
public sealed record HeldLock(string Machine, string Job, DateTimeOffset Renewed);
