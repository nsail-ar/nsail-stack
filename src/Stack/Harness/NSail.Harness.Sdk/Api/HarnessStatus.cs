// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;

namespace NSail.Harness.Api;

// Where the harness stands: whether it starts work, what runs, and its last pass.
public sealed record HarnessStatus
{
    public required string Repository { get; init; }
    public required string Machine { get; init; }

    // What runs: the harness's own build (its version and commit) and its host's.
    public string? Version { get; init; }
    public string? HostVersion { get; init; }
    public string? Paused { get; init; }

    // Who holds the pause: PausedByOps or PausedByMachine; null when nothing does.
    public string? PausedBy { get; init; }
    public const string PausedByOps = "ops";
    public const string PausedByMachine = "machine";

    // By when a restart asked for restarts the host, whoever holds the pause: it drains until then.
    public DateTimeOffset? RestartsBy { get; init; }

    // Until when no agent starts: the agent's account refused work (its quota wall). Builds go on.
    public DateTimeOffset? AgentsOffUntil { get; init; }
    public MachineReadings? Readings { get; init; }
    public bool TakeNew { get; init; }

    // Each slot's browser check, by slot: a failed one gets no build round until it passes again.
    public IReadOnlyList<SlotBrowser> Browsers { get; init; } = [];

    // When the browser check failed on every slot: one line naming the slots and their shared error.
    public string? BrowsersFailing { get; init; }

    // The labels of the harness the board lacks and its start could not create, or that it could not read the board's: one line.
    public string? LabelsFailing { get; init; }

    // Since when a lit release andon has had nothing to start and nothing running.
    public DateTimeOffset? AndonStillSince { get; init; }

    // The lit andons that stand still, each since when, the one that does longest first: AndonStillSince
    // is its. A report without them reads none.
    public IReadOnlyList<StandingAndon> AndonsStill { get; init; } = [];
    public required IReadOnlyList<RunningJob> Running { get; init; }
    public Pass? Last { get; init; }
}
