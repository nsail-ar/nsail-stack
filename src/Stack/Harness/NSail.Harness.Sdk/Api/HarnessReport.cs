// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// What a Harness posts to its Ops: who it is, how it stands, and the jobs that ended since its last
// report Ops accepted, the open stories waiting on a ruling and the outcomes of the answers it was
// handed, and the settings Ops may change here (null from a Harness that does not send them; a current
// one sends the outcomes always). Releases: how each product's versions stand, a product left out where its entry
// does not fit, and null where no version was judged.
public sealed class HarnessReport
{
    public required string Machine { get; init; }
    public string? Version { get; init; }
    public required HarnessStatus Status { get; init; }
    public HarnessStatsView? Stats { get; init; }
    public IReadOnlyList<EndedJob>? Jobs { get; init; }
    public IReadOnlyList<RulingAsk>? Rulings { get; init; }
    public IReadOnlyList<AnswerOutcome>? Answered { get; init; }
    public HarnessSettings? Settings { get; init; }
    public IReadOnlyList<ProductReleases>? Releases { get; init; }
}
