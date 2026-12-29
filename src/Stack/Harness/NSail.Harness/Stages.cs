// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// The board's columns, as the pipeline names them: a board that calls them otherwise maps them.
public static class Stages
{
    public const string Backlog = "Backlog";
    public const string Analyze = "Analyze";
    public const string Ready = "Ready";
    public const string InProgress = "In-Progress";
    // In progress with its PR open: the gate, the read and the merge queue have it.
    public const string Review = "Review";
    public const string Merged = "Merged";
    public const string Released = "Released";
    public const string Qa = "QA";
    public const string Closed = "Closed";

    // The stages a story is open in, in the pipeline's order.
    public static readonly string[] Open = [Backlog, Analyze, Ready, InProgress, Review, Merged, Released, Qa];

    // A story in no column, as a board answers it: with nothing, or with a dash.
    public static bool None(string stage)
    {
        return stage.Length == 0 || stage == "-";
    }

    // A story being built: by a builder, or on its open PR.
    public static bool Building(string stage)
    {
        return stage is InProgress or Review;
    }

    // The columns a `stalled` story is analyzed from; in any other a hand moves it.
    public static bool Stalls(string stage)
    {
        return stage is Ready or InProgress or Review or Analyze;
    }

    // The columns a story with an open PR may stand in while the PR is worked: a Merged story's
    // second PR (a pin, a follow-up) is still read and rounded.
    public static readonly string[] Worked = [Ready, InProgress, Review, Analyze, Merged];

    // A story whose open PR some gate judges: out of the worked columns, no gate takes it.
    public static bool Judged(string stage)
    {
        return Worked.Contains(stage);
    }

    // A story out of these has landed: its code rides main.
    public static readonly string[] Landed = [Merged, Released, Qa, Closed];
}
