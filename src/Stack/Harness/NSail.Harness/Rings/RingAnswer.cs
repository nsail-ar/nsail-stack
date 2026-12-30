// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Rings;

public enum RingAct { Make, Update, Remove }

// Where an act stands. Waiting: filed, and no box has taken it. NoRecords: the build runs and no record of it
// reached the telemetry, so the ring is not up. Gone: the release has no ring.
public enum RingState { Waiting, Running, NoRecords, Done, Failed, Gone }

// What Ops answered of a ring: where its last act stands, or the rule that refused the ask (Code), or neither,
// with why it said nothing (Reason). Reason is another program's text: data, never the harness's own words.
public sealed record RingAnswer(RingState? State, RingAct? Act = null, string? Version = null, string? Address = null, string? Reason = null, string? Code = null)
{
    // Ops did not answer, or not as Ops: nothing is known of the ring, and it is asked again later.
    public bool Silent => State is null && Code is null;

    // The act is still under way: asking again is how it is followed.
    public bool Pending => State is RingState.Waiting or RingState.Running or RingState.NoRecords;

    // A box has the act or will take it: until it ends Ops takes no other on the ring. One with no records yet has ended.
    public bool Open => State is RingState.Waiting or RingState.Running;

    // The rules that end by themselves: another ring's room, another act on the same ring. The ask is made again.
    static readonly string[] Passing = ["ServerHoldsNoMoreReleaseRings", "ReleaseRingLives", "ReleaseRingBeingWorkedOn", "CellActInFlight"];

    public bool Waits => Code is { } code && Passing.Contains(code);
}
