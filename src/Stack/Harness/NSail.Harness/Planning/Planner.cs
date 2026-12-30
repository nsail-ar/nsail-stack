// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// Gate: a story PR in the default repository is judged by the harness's own build gate instead of the
// code host's CI, and so is one in a repository Gated names; any other repository's PRs keep their own CI.
// It says nothing of who runs that gate: this machine does with an enabled Verify worker (HarnessOptions.Gate).
public sealed record PlannerOptions(bool Gate = false)
{
    // The other repositories whose story PRs the gate judges and the harness reads and lands (RepositoryOptions.Gated).
    public IReadOnlySet<string> Gated { get; init; } = new HashSet<string>();

    // Whether the harness's gate judges a PR of this repository, the default one being `home`.
    public bool Gates(string repo, string home)
    {
        return Gate && (repo == home || Gated.Contains(repo));
    }

    // Whether the harness's reviewer reads and lands a PR of this repository: the default one's always.
    public bool Reads(string repo, string home)
    {
        return repo == home || Gates(repo, home);
    }

    // Drivers a story's label may name (`{driver}` or `{driver}:{model}`) that no harness here can run: they hold it.
    public IReadOnlyCollection<string> UnrunnableDrivers { get; init; } = [];

    // How the stories the harness files for a red suite and a red main are titled: they come first.
    // SuiteRedTitle is the template of the first, `{product}` its slot.
    public string SuiteRedTitle { get; init; } = "Regression red on main ({product})";
    public string SuiteRedPrefix { get; init; } = "Regression red on main (";
    public string MainRedPrefix { get; init; } = "CI red on main";

    // Every product a Release worker of the fleet names, enabled on this machine or not: a red
    // release's work goes first on every harness, the ones that cut nothing included.
    public IReadOnlyCollection<string> ReleaseProducts { get; init; } = [];

    // The label that makes an issue a release (BoardOptions.ReleaseLabel) and, per product
    // (Harness:Products), the labels that name it: a release issue is its product's (ReleaseIssues).
    public string? ReleaseLabel { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> Products { get; init; } = new Dictionary<string, IReadOnlyCollection<string>>();

    // What the tags of each product a Release worker of the fleet cuts from the default repository start
    // with (ReleaseIssues.PrefixesOf): a milestone titled so names that product's version.
    public IReadOnlyDictionary<string, string> ReleasePrefixes { get; init; } = new Dictionary<string, string>();

    // How each product's releases are walked before their version (ProductOptions.Ring), by its name.
    public IReadOnlyDictionary<string, RingOptions> Rings { get; init; } = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase);

    // What is said on a published release issue when it closes, its version walked (HarnessTexts.ReleaseWalked).
    public string ReleaseWalked { get; init; } = new HarnessTexts().ReleaseWalked;

    // The products whose browser suite every pin's gate runs (PinSuites.Fleet), and those of them this
    // machine lacks — worker off, no record of its cut here, or a record with more reds than a whole run
    // leaves out (PinSuites.Skipped): a machine that lacks one plans no pin's first gate.
    public IReadOnlyList<string> PinSuites { get; init; } = [];
    public IReadOnlyList<string> PinSuitesLacked { get; init; } = [];

    // Whether the fleet's configuration names a round worker (a Develop over open PRs) and this machine
    // runs none: a red PR then waits for a machine that runs one, and only that machine can tell the wait
    // from a story nobody takes (WorkerPlanner.Stuck).
    public bool RoundsElsewhere { get; init; }

    public string SuiteRedTitleOf(string product)
    {
        return HarnessTexts.Fill(SuiteRedTitle, ("product", product));
    }

    // The zone today's date is read in where a milestone's days are counted (MilestonePace.ZoneOf).
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;

    // A lock with no job behind it for this long is a dispatch that never started.
    public TimeSpan StaleLock { get; init; } = TimeSpan.FromMinutes(10);

    // A green head in an ungated repository unread for this long has no review coming: the read its own
    // CI starts gives up by then.
    public TimeSpan UnreadElsewhere { get; init; } = TimeSpan.FromMinutes(60);

    // How many stories may be under way at once (an open PR nobody holds, or a voyage still
    // without one) before a new one leaves the queue: closing comes before starting. 0 is no limit.
    public int WipLimit { get; init; }

    // A story In-Progress is moved by a keeper with no open PR (`Pr: none`) only once nothing touched
    // it for this long: a job's ending (its label off, its PR opening) lands inside it. As long as
    // StaleLock, the age a `claimed` with no job behind it is lifted at.
    public TimeSpan OrphanGrace { get; init; } = TimeSpan.FromMinutes(10);

    // What links a PR to its story, as a note says it (HarnessTexts.Links).
    public string Links { get; init; } = "a title that opens with its story's reference or a branch named for its story";
}

// What every planner shares: the urgency of a tier for whoever waits for a turn, the holds that
// keep a story waiting, and the release of a lock no job holds and of a hold the screen set. The
// order of the work is the workers' (WorkerPlanner).
public static class Planner
{
    // How urgent a tier is, for whoever must wait for a turn: the planner's own order, 0 first. A
    // lane asks for its turn with it over the API, so each one is a rank AcquireBuildLease accepts.
    public static readonly IReadOnlyDictionary<string, int> Ranks = new Dictionary<string, int>
    {
        ["andon"] = -2,
        ["bug"] = -1,
        ["release"] = 0,
        ["manual"] = 0,
        ["red"] = 1,
        ["round"] = 2,
        ["review"] = 3,
        ["gate"] = 3,
        ["prs"] = 3,
        ["qa"] = 4,
        ["stalled"] = 5,
        ["analyze"] = 6,
        ["p1"] = 7,
        ["epic"] = 8,
    };

    public const int Rest = 9;

    public static int Rank(string tier)
    {
        return Ranks.TryGetValue(tier, out var rank) ? rank : Rest;
    }

    // The labels by which a hand or a job holds a story.
    public static readonly string[] Holds = [Labels.Claimed, Labels.Review, Labels.Ruling, Labels.Stalled, Labels.Blocked, Labels.Analyzing, Labels.Walking, Labels.Hand, Labels.Unwalkable, Labels.Halving];

    public static string? HoldOf(Issue i, PlannerOptions options)
    {
        foreach (var hold in Holds)
        {
            if (i.Has(hold)) return hold;
        }
        foreach (var driver in options.UnrunnableDrivers)
        {
            if (i.Labels.Any(l => l == driver || l.StartsWith(driver + ":", StringComparison.Ordinal))) return $"no {driver} driver here";
        }
        return null;
    }

    // A lock with no job behind it comes off, out loud when its chore finds it still on (BoardChores),
    // and the story is simply in the queue again; so does the screen's hold once a hand allows the
    // protected paths.
    internal static List<Issue> ReleaseStaleLocks(BoardSnapshot board, PlannerOptions options, List<Chore> chores, List<string> notes)
    {
        var reviewByStory = board.Prs.Where(p => options.Reads(p.Repo, board.Repo)).GroupBy(p => p.Story)
            .ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<Issue>(board.Issues.Count);
        foreach (var i in board.Issues)
        {
            var drop = new List<string>();
            // A lock a harness holds is that harness's job: never stale.
            if (board.LockHolders.ContainsKey(i.Number))
            {
                result.Add(i);
                continue;
            }
            if (i.Has(Labels.Analyzing) && !board.Flight.AnalyzeStories.Contains(i.Number) && Stale(i.Number, Labels.Analyzing))
            {
                drop.Add(Labels.Analyzing);
            }
            if (i.Has(Labels.Claimed) && !board.Flight.DevStories.Contains(i.Number) && Stale(i.Number, Labels.Claimed))
            {
                drop.Add(Labels.Claimed);
            }
            if (i.Has(Labels.Review))
            {
                var prs = reviewByStory.GetValueOrDefault(i.Number) ?? [];
                if (!prs.Any(p => board.Flight.Reviewing(p.Repo, p.Number, board.Repo)) && Stale(i.Number, Labels.Review))
                {
                    drop.Add(Labels.Review);
                }
            }
            foreach (var label in drop)
            {
                chores.Add(new Chore(ChoreKind.Unlock, i.Number, label, $"`{label}` with no job behind it"));
            }
            var lifted = LiftScreen(i, chores, notes);
            drop.AddRange(lifted);
            result.Add(drop.Count == 0 ? i : i with { Labels = i.Labels.Except(drop).ToHashSet() });
        }
        return result;

        bool Stale(int n, string label)
        {
            return board.LockAges.TryGetValue((n, label), out var age) && age > options.StaleLock;
        }
    }

    // The screen's hold is the harness's own: `allow-protected` lifts it with no hand removing a label.
    // A `screened` left after a hand lifted the `ruling` itself is only a stale mark.
    static List<string> LiftScreen(Issue i, List<Chore> chores, List<string> notes)
    {
        if (!i.Has(Labels.Screened)) return [];
        if (!i.Has(Labels.Ruling))
        {
            chores.Add(new Chore(ChoreKind.Unlock, i.Number, Labels.Screened, $"`{Labels.Ruling}` already lifted"));
            return [Labels.Screened];
        }
        if (!i.Has(Labels.AllowProtected)) return [];
        chores.Add(new Chore(ChoreKind.Unlock, i.Number, Labels.Ruling, $"`{Labels.AllowProtected}` lifts the screen") { Hand = true });
        chores.Add(new Chore(ChoreKind.Unlock, i.Number, Labels.Screened, $"`{Labels.AllowProtected}` lifts the screen"));
        notes.Add($"#{i.Number} wears `{Labels.AllowProtected}` — the screen's `{Labels.Ruling}` lifted, back in the queue");
        return [Labels.Ruling, Labels.Screened];
    }
}
