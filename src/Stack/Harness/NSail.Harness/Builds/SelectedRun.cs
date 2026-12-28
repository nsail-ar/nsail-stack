// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Builds;

// Why a gate left a selected piece to the cut.
public enum LeftWhy
{
    // Past the PR's one budget of minutes (BuildOptions.GateMinutes).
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

// The order a budget is spent in: a class its suite always runs, then a class or an integration project
// the story's analysis listed (StoryTests), then a class whose own file changed, then what the change
// reaches, the classes of a browser suite the analysis listed whole among them.
public enum PieceRank
{
    Always,
    Listed,
    Changed,
    Reached,
}

// A piece of a gate's selected run: an integration test project, or a browser suite's classes, with
// the seconds its last cut took for it. Class: the one class it is, as its filter's term names it.
public sealed record SelectedPiece(string Name, double Seconds, int Classes = 0, PieceRank Rank = PieceRank.Reached, string? Class = null)
{
    // The class's own name, its namespace left out.
    public string? Short => Class?.Trim('.').Split('.')[^1];
}

// What a gate's selected run covered past its unit tests, filled as it runs: what it ran and the
// minutes each took, and each piece it left to the cut and why, at the seconds its record gives it
// (zero: none does). Empty: nothing was selected.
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

    // The pieces as a budget is spent on them: by rank, the cheapest first within one.
    public static IReadOnlyList<SelectedPiece> Ordered(IEnumerable<SelectedPiece> pieces)
    {
        return pieces.OrderBy(p => p.Rank).ThenBy(p => p.Seconds).ToList();
    }

    // The pieces, in their order, that fit under one budget together; the rest left past it. What always
    // runs fits whatever it takes, and counts. A budget of zero is none: every piece fits.
    public static (IReadOnlyList<SelectedPiece> Fit, IReadOnlyList<SelectedPiece> Past) Within(IEnumerable<SelectedPiece> pieces, double seconds)
    {
        var fit = new List<SelectedPiece>();
        var past = new List<SelectedPiece>();
        var spent = 0d;
        foreach (var piece in pieces)
        {
            if (seconds > 0 && piece.Rank != PieceRank.Always && spent + piece.Seconds > seconds)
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
