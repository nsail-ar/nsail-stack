// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;

namespace NSail.Harness;

// The labels that hold or lock a story, and the ones that order it.
public static class Labels
{
    // Locks: an agent holds the story for the length of its job.
    public const string Claimed = "claimed";
    public const string Review = "review";
    public const string Analyzing = "analyzing";
    public const string Walking = "walking";

    // Holds: whose word the story waits for.
    public const string Ruling = "ruling";
    public const string Stalled = "stalled";
    public const string Blocked = "blocked";
    public const string Hand = "hand";

    // A hand's too, and its own word: the story cannot be walked as it stands, and somebody provides
    // what the walk needs, proves it by hand or closes it. Kept apart from `ruling`, which is a
    // question for whoever rules: most of what cannot be walked asks nobody anything.
    public const string Unwalkable = "unwalkable";

    // The harness's own: a release red whose failed tests no culprit was named for, while its release
    // job halves the commits of the tree that went red to find the one that did it.
    public const string Halving = "halving";

    // The analyst's word that nothing of the story shows on a screen: the gate and its tests are its
    // proof, and no walk is spent on it.
    public const string NoWalk = "no-walk";

    // The analyst's word that a clone of the test environment cannot prove the story (what comes in by a message,
    // what a schedule runs): it is walked on the product's test tenant, once its release is there.
    public const string WalkOnTest = "walk-on-test";

    // A hand's word that a fix made on a line's branch is not owed to the default branch, with the reason on the
    // story: its merge into the line is its landing, and no carry is opened.
    public const string NoCarry = "no-carry";

    // Broken where a customer runs: before everything, a release and any finishing work included.
    public const string Bug = "bug";

    // The next important story: first among the rest.
    public const string P1 = "p1";

    // A story the telemetry watch opened from an error the fleet logged.
    public const string Telemetry = "telemetry";

    // A hand's word that the story's builder may touch the protected paths (HarnessOptions.ProtectedPaths):
    // on a story the screen holds, it also releases the hold.
    public const string AllowProtected = "allow-protected";

    // Worn beside `ruling` when the question is the screen's: `allow-protected` lifts both, and a
    // `ruling` without it is some other question's, which the label does not lift.
    public const string Screened = "screened";

    // A story's product area: `area:{name}`.
    public const string AreaPrefix = "area:";

    // The area label of the product of this name (Harness:Products), case-insensitive: none when no
    // product carries the name or the product wears no area.
    public static string? AreaOf(IEnumerable<ProductOptions> products, string name)
    {
        return products.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Labels
            .FirstOrDefault(l => l.StartsWith(AreaPrefix, StringComparison.Ordinal));
    }

    // Every label the harness acts through, whole names only: what a live start creates where the board
    // lacks it (HarnessLoop.EnsureLabels), `walk-on-test` only where a product's releases have rings. The prefix is no label.
    public static readonly IReadOnlyList<string> All = [.. typeof(Labels).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).Where(l => !l.EndsWith(':'))];

    // What a seat's labels.txt never sets on any story: the machine's locks and holds, and a hand's priority.
    public static readonly string[] SeatForbidden = [Claimed, Review, Analyzing, Walking, Ruling, Stalled, Blocked, Hand, Unwalkable, Halving, P1, AllowProtected, Screened];

    public static readonly string[] Locks = [Claimed, Review, Analyzing, Walking];

    // The holds a person owns, in the order the board, the status page and the standup's mail list them.
    public static readonly string[] Held = [Ruling, Blocked, Stalled, Hand, Unwalkable];

    // The holds no analysis takes a story past, `stalled` or not, whatever its worker's filter says.
    public static readonly string[] NotAnalyzed = [Ruling, Blocked, Hand, Unwalkable];

    // What a hand lifts to send a story back to the machine: the counts start again from there. The
    // harness lifts them by its own rules too, says so (Lifts), and no count starts again.
    public static readonly string[] Lifts = [Stalled, Ruling, Unwalkable];
}
