// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Builds;

// Why a gate left a selected piece to the cut.
public enum LeftWhy
{
    // Past the PR's one minute budget (BuildOptions.GateMinutes).
    Budget,
    // The whole solution is affected: the cut runs it all.
    Whole,
    // No record of its last whole run, the fleet's or this machine's.
    NoRecord,
    // Past what was left on the gate's clock.
    Clock,
    // This machine cannot run it (SelectedRun.Unable says why).
    Machine,
}

// A piece of a gate's selected run: an integration test project, or a browser suite's chosen classes,
// with the seconds its last cut took for it.
public sealed record SelectedPiece(string Name, double Seconds, int Classes = 0);

// What a gate's selected run covered past its unit tests, filled as it runs: what it ran and the
// minutes each took, and each piece it left to the cut and why. Empty: nothing was selected.
public sealed class SelectedRun
{
    // The selection was made: false when the build or the unit tests ended the gate first, and nothing
    // can be said of what the change selects.
    public bool Made { get; set; }

    public List<(SelectedPiece Piece, TimeSpan Took)> Ran { get; } = [];

    public List<(SelectedPiece Piece, LeftWhy Why)> Left { get; } = [];

    // Why this machine cannot run each piece it left as LeftWhy.Machine.
    public Dictionary<SelectedPiece, string> Unable { get; } = [];

    public void LeftByMachine(SelectedPiece piece, string why)
    {
        Left.Add((piece, LeftWhy.Machine));
        Unable[piece] = why;
    }

    // The pieces, in their order, that fit under one budget together; the rest left past it. A budget of
    // zero is none: every piece fits.
    public static (IReadOnlyList<SelectedPiece> Fit, IReadOnlyList<SelectedPiece> Past) Within(IEnumerable<SelectedPiece> pieces, double seconds)
    {
        var fit = new List<SelectedPiece>();
        var past = new List<SelectedPiece>();
        var spent = 0d;
        foreach (var piece in pieces)
        {
            if (seconds > 0 && spent + piece.Seconds > seconds)
            {
                past.Add(piece);
                continue;
            }
            spent += piece.Seconds;
            fit.Add(piece);
        }
        return (fit, past);
    }

    // The integration test projects as pieces, each at the seconds the integration suite's last run took
    // for it; a project new to the record at the record's average. Null: no record has a time to plan by.
    public static IReadOnlyList<SelectedPiece>? Integration(IEnumerable<string> projects, SuiteRecord? record)
    {
        if (record is not { Projects.Count: > 0 } r) return null;
        var average = r.Projects.Values.Average();
        return [.. projects.Select(p => new SelectedPiece(p, r.Projects.TryGetValue(Path.GetFileNameWithoutExtension(p), out var s) ? s : average))];
    }
}
