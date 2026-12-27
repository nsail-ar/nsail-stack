// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Workers;

// The order of the work, as the workers say it. One pass:
//   1. the board keepers (UpdateBoard): every story their filter matches gets their actions;
//   2. the workers over stories, by Priority, over the `bug` stories only;
//   3. the workers that run on their own (a release, main's verification, a QA drain), by Priority,
//      a release's rehearsals after every cut and before main's gate;
//   4. the workers over stories, by Priority, over the p1 stories (and a red main's, suite's or
//      merge-back's);
//   5. the same workers over every other story.
// At the WIP limit no new story starts but a `bug`, a red main's, suite's or merge-back's (their fix
// is finishing work) and, while an andon is lit, the release's own.
// A lit andon plans the release's work and nothing else, until it has stood with none of it to start
// or running for long enough (`open`): then the line runs behind it, the release's work still first.
// Inside a worker, stories go by the configured Order (epic progress, then age). A story gets one
// job per pass: the first worker that takes it. Locks (a job's own labels), a story already worked
// here and a driver this machine cannot run hold it below any filter.
public static class WorkerPlanner
{
    const string Executed = "Executed";

    // What a read says of itself when its head was already read clean and only its merge waited.
    public const string Lands = "approved, nothing holds its merge";

    // What a check says of itself when a cut asked for it.
    public const string AwaitedCheck = "a red fix's cut waits for it";

    public static Plan Make(BoardSnapshot board, IReadOnlyList<Worker> workers, PlannerOptions options, Func<Worker, bool>? may = null)
    {
        may ??= _ => true;
        var chores = new List<Chore>();
        var notes = new List<string>();
        var issues = Planner.ReleaseStaleLocks(board, options, chores, notes);
        // A failed cut holds nothing: the release's own work goes first below, and its fix is built on
        // the release branch (DevJob; a rehearsal's red on main), so the default branch never waits for it.
        var andon = ReleaseAndon.Read(issues, board.ShippedFixes, workers, options, board.RedsLit, board.RedsAwaited);
        var release = ReleaseAndon.Stories(issues, andon, options);
        foreach (var a in andon)
        {
            notes.Add($"release andon ({a.Product}): its work goes first until its cut ships — waits for {a.Waits}");
            if (a is { AwaitsPr: { } own, RevertsAt: { } reverts } && reverts <= board.ReadAt) notes.Add($"#{a.Story}: past its two hours, waits for its own {own} — no culprit is looked for while it is open and not red");
        }
        var lookup = new StoryLookup(issues, board.Prs, board.MergedStories, board.AwaitingRelease);
        var flight = board.Flight;
        var prsByStory = board.Prs.GroupBy(p => p.Story).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Number).ToList());

        foreach (var keeper in workers.Where(w => w.Kind is null && may(w)))
        {
            // A story a job works is that job's to move.
            foreach (var i in issues.Where(i => !Busy(i, flight, options) && !Settling(keeper, i, board, options) && keeper.Takes(i, null, null, lookup)))
            {
                chores.AddRange(ChoresOf(keeper, Executed, i).Select(c => c with { NoPr = keeper.Filter.Pr == "none" }));
            }
        }

        // A stalled story the analyst cannot take from where it stands is a hand's to move.
        foreach (var i in issues.Where(i => i.Has(Labels.Stalled) && !i.Has(Labels.Ruling) && !Stages.Stalls(i.Stage)))
        {
            notes.Add($"#{i.Number}: stalled in {i.Stage}, not Analyze — a hand moves it");
        }

        // One held for a hand waits where it stands, and no analysis starts for it.
        var handHeld = issues.Where(i => i.Has(Labels.Stalled) && Stages.Stalls(i.Stage) && board.HandHeld.Contains(i.Number)).Select(i => i.Number).ToHashSet();
        notes.AddRange(handHeld.Select(n => $"#{n}: held for a hand, until one lifts `{Labels.Stalled}`"));

        // A PR of the crew that names no story is no worker's: said with its age and what would link it.
        foreach (var pr in board.Unlinked)
        {
            var age = pr.OpenedAt is { } opened ? $", open for {Age(board.ReadAt - opened)}" : "";
            notes.Add($"{(pr.Repo == board.Repo ? "" : pr.Repo.Split('/')[^1] + " ")}PR #{pr.Number} names no story{age} — {options.Links} links it");
        }

        // Another repository's review is its CI's to start; one that never came is said, not repaired.
        foreach (var i in issues.Where(i => Stages.Building(i.Stage) && Planner.HoldOf(i, options) is null))
        {
            foreach (var pr in prsByStory.GetValueOrDefault(i.Number) ?? [])
            {
                if (pr.GreenAt is not { } at || StateOf(pr, board, options) != "elsewhere") continue;
                var waited = board.ReadAt - at;
                if (waited <= options.UnreadElsewhere) continue;
                notes.Add($"#{i.Number}: {pr.Repo.Split('/')[1]} PR #{pr.Number} green and unread for {(int)waited.TotalMinutes} min — its own review never read it");
            }
        }

        foreach (var pr in board.Prs.Where(p => p.Shared && issues.Any(i => i.Number == p.Story && Stages.Building(i.Stage) && Planner.HoldOf(i, options) is null && !FixesMain(i, options))))
        {
            notes.Add($"#{pr.Story}: {(pr.Repo == board.Repo ? "" : pr.Repo.Split('/')[1] + " ")}PR #{pr.Number} red only where main's own CI is red — no round until main moves");
        }

        var items = new List<WorkItem>();
        var taken = new HashSet<int>();
        var wip = prsByStory.Keys.Where(n => issues.FirstOrDefault(i => i.Number == n) is { } i && Planner.HoldOf(i, options) is not (Labels.Ruling or Labels.Blocked or Labels.Hand or Labels.Stalled or Labels.Unwalkable))
            .Union(flight.DevStories).Distinct().Count();
        var full = options.WipLimit > 0 && wip >= options.WipLimit;
        var limit = full ? notes.Count : -1;
        int? next = null;
        if (limit >= 0) notes.Add($"{wip} stories under way (limit {options.WipLimit}): no new story starts until one closes");

        // A red-main story whose fix merged waits for main's gate to judge a head that holds it: only
        // Develop waits, everything else goes on.
        foreach (var n in board.UnjudgedFixes.Where(n => !handHeld.Contains(n)))
        {
            notes.Add($"#{n}: its fix merged and no gate of main has judged a head that holds it — Develop waits");
        }

        var sea = issues.Where(i => flight.DevStories.Contains(i.Number))
            .SelectMany(i => i.Labels.Where(l => l.StartsWith(Labels.AreaPrefix, StringComparison.Ordinal)))
            .ToHashSet();

        // A lit andon's own work goes before everything, a bug included, and the WIP limit does not
        // hold it. A bug goes next: the workers on their own (a release, main's gate) wait behind it,
        // and the WIP limit does not hold it.
        Sweep(i => i.Has(Labels.Bug), bug: true);
        notes.AddRange(board.RehearsalNotes);
        notes.AddRange(board.ReleaseNotes);
        items.AddRange(InTurn(workers.Where(w => w.Kind is not null && !w.OverStories && may(w))
            .SelectMany(w => OnItsOwn(w, board, issues, options, notes))
            .Select(item => andon.Count > 0 && Owned(item) ? item with { Tier = ReleaseAndon.Tier } : item).ToList()));
        // A pin's PR and a release branch's merge-back are the first gate worker's, on their own: its job
        // lands one or sends its red on.
        if (options.Gate && workers.FirstOrDefault(w => w.Kind == WorkKind.Gate && may(w)) is { } gate)
        {
            items.AddRange(Bumps(gate, board, release, options, notes));
            items.AddRange(MergeBacks(gate, board));
        }
        // A red main's, red suite's or merge-back's story is swept with the p1 ones, whatever its labels,
        // and the WIP limit does not hold it; the limit's note names the first story it holds.
        Sweep(i => !i.Has(Labels.Bug) && (i.Has(Labels.P1) || Red(i, options)), bug: false);
        Sweep(i => !i.Has(Labels.Bug) && !i.Has(Labels.P1) && !Red(i, options), bug: false);
        if (limit >= 0 && next is { } waiting) notes[limit] += $" — #{waiting} would be next";
        var stuck = Stuck(issues, prsByStory, taken, workers, board, options, lookup);
        notes.AddRange(stuck.Select(s => s.Note));
        notes.AddRange(Waiting(issues, board, notes));
        return new Plan(items, chores, notes) { Andon = andon, Stuck = stuck, HeldPins = HeldPins(board, issues) };

        // The release's own: a lit product's cut or walk, main's gate, and the check a red fix's cut waits for.
        bool Owned(WorkItem item)
        {
            return ReleaseAndon.Owns(item, andon) || item is { Kind: WorkKind.Release, Workflow: { } key } && board.AwaitedChecks.Contains(key);
        }

        void Sweep(Func<Issue, bool> which, bool bug)
        {
            foreach (var w in workers.Where(w => w.Kind is not null && w.OverStories && may(w)))
            {
                var holding = w.TakesNew && full && !bug;
                var stories = Ordered(issues.Where(which), w, options);
                // Lanes in different parts of the tree conflict less: a new story in an area no lane
                // builds goes first.
                if (w.TakesNew) stories = stories.Where(i => !sea.Any(i.Has)).Concat(stories.Where(i => sea.Any(i.Has))).ToList();
                foreach (var i in stories)
                {
                    if (taken.Contains(i.Number) || Busy(i, flight, options)) continue;
                    // A lock held is a job, whatever it wears: a gate puts no label on its story, and a
                    // pick the lock then refuses would spend the turn another story could take.
                    if (board.LockHolders.ContainsKey(i.Number)) continue;
                    var owned = andon.Count > 0 && release.Contains(i.Number);
                    if (w.Kind == WorkKind.Dev && board.UnjudgedFixes.Contains(i.Number)) continue;
                    if (w.Kind == WorkKind.Analyze && (handHeld.Contains(i.Number) || Labels.NotAnalyzed.Any(i.Has))) continue;
                    var (pr, state) = Deciding(i, w, prsByStory.GetValueOrDefault(i.Number), board, options, lookup);
                    if (!w.Takes(i, w.Filter.Pr == "open" ? pr : null, state, lookup)) continue;
                    if (holding && !owned && !Red(i, options))
                    {
                        next ??= i.Number;
                        continue;
                    }
                    taken.Add(i.Number);
                    chores.AddRange(ChoresOf(w, "Starting", i));
                    var item = ItemOf(w, i, w.Filter.Pr == "open" ? pr : null, state, board, options);
                    items.Add(owned ? item with { Tier = ReleaseAndon.Tier } : item);
                }
            }
        }
    }

    // An open PR whose story no gate or review takes: it stands in another column, is closed or off the
    // board, or wears a hold a person owns. Said once per story, unless another note already names the story.
    static List<string> Waiting(IReadOnlyList<Issue> issues, BoardSnapshot board, IReadOnlyList<string> notes)
    {
        var lines = new List<string>();
        foreach (var story in board.Prs.GroupBy(p => p.Story))
        {
            if (notes.Any(n => n.StartsWith($"#{story.Key}:", StringComparison.Ordinal))) continue;
            var prs = string.Join(", ", story.OrderBy(p => p.Number).Select(p => $"{(p.Repo == board.Repo ? "" : p.Repo.Split('/')[^1] + " ")}PR #{p.Number}"));
            var i = issues.FirstOrDefault(i => i.Number == story.Key);
            var why = i is null ? "its story is closed or not on the board"
                : Labels.Held.Where(i.Has).ToList() is { Count: > 0 } holds ? $"its story wears {string.Join(", ", holds.Select(h => $"`{h}`"))}"
                : !Stages.Judged(i.Stage) ? $"its story stands in {i.Stage}, which no gate or review takes"
                : null;
            if (why is not null) lines.Add($"#{story.Key}: {prs} waits — {why}");
        }
        return lines;
    }

    static string Age(TimeSpan age)
    {
        return age.TotalDays >= 1 ? $"{(int)age.TotalDays} days" : age.TotalHours >= 1 ? $"{(int)age.TotalHours} hours" : $"{Math.Max(0, (int)age.TotalMinutes)} min";
    }

    // A story being built whose open PR stands red or in conflict is a round's: one that nothing holds
    // (no hold, no lock, no job here or on another machine) and that no worker takes, untouched past
    // StaleLock, waits for nobody. One a worker whose conditions do not hold this pass would take waits
    // for them. A head red only where main's CI is red reads as pending: its own note says it.
    // Where the round is another machine's to run, that machine judges it: this one says nothing is stuck.
    static List<StuckStory> Stuck(IReadOnlyList<Issue> issues, Dictionary<int, List<StoryPr>> prsByStory, HashSet<int> taken, IReadOnlyList<Worker> workers, BoardSnapshot board, PlannerOptions options, StoryLookup lookup)
    {
        if (options.RoundsElsewhere) return [];
        var over = workers.Where(w => w.Kind is not null && w.OverStories).ToList();
        var stuck = new List<StuckStory>();
        foreach (var i in issues.Where(i => Stages.Building(i.Stage) && !taken.Contains(i.Number)))
        {
            if (Planner.HoldOf(i, options) is not null || Busy(i, board.Flight, options) || board.LockHolders.ContainsKey(i.Number) || board.UnjudgedFixes.Contains(i.Number)) continue;
            if (i.TouchedAt is not { } at || board.ReadAt - at <= options.StaleLock) continue;
            var prs = prsByStory.GetValueOrDefault(i.Number) ?? [];
            if (prs.Any(p => options.Reads(p.Repo, board.Repo) && board.Flight.Reviewing(p.Repo, p.Number, board.Repo))) continue;
            if (over.Any(w => Deciding(i, w, prs, board, options, lookup) is var (pr, state) && w.Takes(i, w.Filter.Pr == "open" ? pr : null, state, lookup))) continue;
            foreach (var pr in prs)
            {
                var state = StateOf(pr, board, options, FixesMain(i, options));
                if (state is not ("red" or "conflict")) continue;
                var where = pr.Repo == board.Repo ? $"PR #{pr.Number}" : $"{pr.Repo.Split('/')[1]} PR #{pr.Number}";
                var what = state == "conflict" ? "in conflict" : options.Gates(pr.Repo, board.Repo) ? "red at its gate" : "red at its CI";
                stuck.Add(new StuckStory(i.Number, pr.Sha, $"#{i.Number}: {where} {what}, untouched for {(int)(board.ReadAt - at).TotalMinutes} min, and no worker plans it — stuck"));
                break;
            }
        }
        return stuck;
    }

    // A red main's or red suite's story, or a merge-back's that carries a release red's fix, first,
    // whatever the worker; then oldest first, and a worker that starts new stories takes those of the
    // epics closest to done first.
    static List<Issue> Ordered(IEnumerable<Issue> issues, Worker w, PlannerOptions options)
    {
        var red = issues.OrderBy(i => Red(i, options) ? 0 : 1);
        return w.TakesNew
            ? red.ThenByDescending(i => Math.Max(i.ParentPercent, 0)).ThenBy(i => i.Number).ToList()
            : red.ThenBy(i => i.Number).ToList();
    }

    static bool Red(Issue i, PlannerOptions options)
    {
        return i.Title.StartsWith(options.SuiteRedPrefix, StringComparison.Ordinal) || FixesMain(i, options) || options.MergeBackOf(i.Title) is not null;
    }

    // The open merge-back of one of the product's release branches: a PR not landed yet, or the story
    // that carries what one did not land, short of Merged. A cut of main's head without it would go red
    // on the tests its fix fixed. The planner sees a branch only through its merge-back, and one of an
    // older branch is a fix main lacks just the same. The snapshot reads merge-back PRs only where a
    // gate judges (SnapshotReader.ReadPrs); without it the story is what holds the cut.
    static string? OpenMergeBack(string product, BoardSnapshot board, IReadOnlyList<Issue> issues, PlannerOptions options)
    {
        var prefix = ReleaseJob.BranchPrefix(product.ToLowerInvariant());
        if (board.MergeBacks.Where(b => b.Branch.StartsWith(prefix, StringComparison.Ordinal)).OrderByDescending(b => b.Branch, StringComparer.Ordinal).FirstOrDefault() is { } pr)
        {
            return $"{pr.Branch}'s merge-back PR #{pr.Number}";
        }
        var story = issues.Where(i => Stages.Open.Contains(i.Stage) && !Stages.Landed.Contains(i.Stage))
            .Select(i => (i.Number, Branch: options.MergeBackOf(i.Title)))
            .Where(s => s.Branch?.StartsWith(prefix, StringComparison.Ordinal) == true)
            .OrderByDescending(s => s.Branch, StringComparer.Ordinal).FirstOrDefault();
        return story.Branch is null ? null : $"{story.Branch}'s merge-back, carried by #{story.Number}";
    }

    // The red-main story: its PR is the one that moves main, so main's red is never a wait of its own.
    // A story no hold keeps from landing and a gate takes: its approved head holds a place in the merge queue.
    static Func<int, bool> Free(BoardSnapshot board, PlannerOptions options)
    {
        return story => board.Issues.FirstOrDefault(i => i.Number == story) is { } i && Stages.Judged(i.Stage) && Planner.HoldOf(i, options) is null;
    }

    static bool FixesMain(Issue i, PlannerOptions options)
    {
        return i.Title.StartsWith(options.MainRedPrefix, StringComparison.Ordinal);
    }

    // A story some job already works, here or on another machine, or one this machine cannot run.
    static bool Busy(Issue i, Flight flight, PlannerOptions options)
    {
        if (flight.DevStories.Contains(i.Number) || flight.AnalyzeStories.Contains(i.Number) || flight.TestStories.Contains(i.Number)) return true;
        if (Labels.Locks.Any(i.Has)) return true;
        return Planner.HoldOf(i, options) is { } hold && hold.StartsWith("no ", StringComparison.Ordinal);
    }

    // A keeper that takes a story with no open PR reads an absence: a story In-Progress that a job on
    // any harness of the fleet holds, or that anything touched within OrphanGrace, may be a job's
    // ending whose PR is still opening.
    static bool Settling(Worker keeper, Issue i, BoardSnapshot board, PlannerOptions options)
    {
        if (keeper.Filter.Pr != "none" || !Stages.Building(i.Stage)) return false;
        if (board.LockHolders.ContainsKey(i.Number)) return true;
        return i.TouchedAt is { } at && board.ReadAt - at <= options.OrphanGrace;
    }

    // The PR a story's PR work is about: the first open one nobody here is already reading that the
    // worker takes; none taken, the first unread one stands for the story's state.
    // A head its reviewer read clean and could not merge yet (its green lapsed) is that reviewer's again
    // (unread, to its filter): it lands with no second read.
    static (StoryPr?, string?) Deciding(Issue i, Worker w, List<StoryPr>? prs, BoardSnapshot board, PlannerOptions options, StoryLookup lookup)
    {
        var free = (prs ?? []).Where(p => !options.Reads(p.Repo, board.Repo) || !board.Flight.Reviewing(p.Repo, p.Number, board.Repo)).ToList();
        if (free.Count == 0) return (null, null);
        var fixesMain = FixesMain(i, options);
        if (w.Filter.Pr == "open")
        {
            foreach (var p in free)
            {
                var s = StateOf(p, board, options, fixesMain);
                if (s == "approved" && options.Reads(p.Repo, board.Repo) && w is { Kind: WorkKind.Review, Options.Merge: true }) s = MergeQueue.Ahead(p, board, Free(board, options), Red(i, options)).Count > 0 ? "queued" : "unread";
                if (w.Takes(i, p, s, lookup)) return (p, s);
            }
        }
        return (free[0], StateOf(free[0], board, options, fixesMain));
    }

    // A PR's state at its head, as a filter's Checks names it. fixesMain: the PR is the red-main
    // story's, which waits on main's red never: a head that waits is gated again (its red, with what
    // failed, is its round's work order) and a CI red main shares is its round.
    public static string StateOf(StoryPr pr, BoardSnapshot board, PlannerOptions options, bool fixesMain = false)
    {
        var home = pr.Repo == board.Repo;
        var gated = options.Gates(pr.Repo, board.Repo);
        if (gated && pr.Ci != CiState.Conflict)
        {
            switch (pr.Gate)
            {
                case null: return "ungated";
                case CiState.Pending: return fixesMain ? "ungated" : "pending";
                case CiState.Red: return "red";
            }
        }
        else
        {
            switch (pr.Ci)
            {
                // A red main's own CI shares waits for main to move, as the gate's does.
                case CiState.Red when pr.Shared && !fixesMain: return "pending";
                case CiState.Pending: return "pending";
                case CiState.Red: return "red";
                case CiState.Conflict: return "conflict";
            }
        }
        // A clean read that waits for a hand's merge, or for its green's selected run, is no round's and no reviewer's.
        if (pr.Word == "approved") return pr.Selecting ? "pending" : "approved";
        if (pr.Word is not null) return "read";
        // A green head in an ungated repository is read by that repository's own review, which its CI
        // starts; one unread past UnreadElsewhere is a plan's note.
        return home || gated ? "unread" : "elsewhere";
    }

    static IEnumerable<WorkItem> OnItsOwn(Worker w, BoardSnapshot board, IReadOnlyList<Issue> issues, PlannerOptions options, List<string> notes)
    {
        var flight = board.Flight;
        switch (w.Kind)
        {
            // A worker's product: its newest release to walk, its red fix merged (a cut now), the check
            // a red fix's cut waits for, its day's cut due, or its rehearsal due; the last two wait for
            // its open merge-back. The walk moves only the board, so it goes while a cut runs.
            case WorkKind.Release when w.Options.ReleaseKey is { } wf:
                if (w.Options.Product is { } product && board.Unshipped.TryGetValue(product.ToLowerInvariant(), out var tag) && !flight.ShipTags.Contains(tag))
                {
                    yield return new WorkItem(WorkKind.Ship, null, null, "release", $"{tag} published", wf, Worker: w.Name, ProductName: product, Tag: tag);
                }
                if (flight.ReleaseWorkflows.Contains(wf)) break;
                var fix = board.Releases.FirstOrDefault(r => r.Workflow == wf);
                // Its start would be refused for the lock, whoever holds it.
                if (fix is { Why: ReleaseJob.Halving or ReleaseJob.Capped } && board.LockHolders.TryGetValue(fix.Story, out var holder))
                {
                    notes.Add($"#{fix.Story}: {holder.Machine} holds its lock — no culprit is looked for until it is released");
                    fix = null;
                }
                if (fix is not null)
                {
                    yield return new WorkItem(WorkKind.Release, fix.Story, null, "release", fix.Why ?? $"the red fix #{fix.Story} merged", wf, fix.Sha, Worker: w.Name, ProductName: w.Options.Product, Browserless: w.Options.Browserless);
                }
                else if (board.AwaitedChecks.Contains(wf))
                {
                    yield return new WorkItem(WorkKind.Release, null, null, "release", AwaitedCheck, wf, Worker: w.Name, ProductName: w.Options.Product, Browserless: w.Options.Browserless);
                }
                else if (board.DueReleases.Contains(wf))
                {
                    // A release red's fix not back on main yet would turn the day's cut red on the same tests: the day stays due.
                    if (w.Options.Product is { } p && OpenMergeBack(p, board, issues, options) is { } back)
                    {
                        notes.Add($"{p}'s day's cut waits for {back}");
                        break;
                    }
                    yield return new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.DaysCut, wf, Worker: w.Name, ProductName: w.Options.Product, Browserless: w.Options.Browserless);
                }
                else if (board.DueRehearsals.Contains(wf))
                {
                    // A rehearsal on main without a release red's fix would go red on the tests it fixed, as the cut would.
                    if (w.Options.Product is { } p && OpenMergeBack(p, board, issues, options) is { } back)
                    {
                        notes.Add($"{p}'s rehearsal waits for {back}");
                        break;
                    }
                    yield return new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.Rehearsal, wf, Worker: w.Name, ProductName: w.Options.Product, Browserless: w.Options.Browserless);
                }
                break;
            case WorkKind.Watch when board.DueWatches.Contains(w.Name):
                yield return new WorkItem(WorkKind.Watch, null, null, "watch", "due", Worker: w.Name);
                break;
            case WorkKind.Standup or WorkKind.Packages when board.DueScheduled.Contains(w.Name):
                yield return new WorkItem(w.Kind.Value, null, null, w.Kind.Value.ToString().ToLowerInvariant(), "due", Worker: w.Name);
                break;
            // main moved past what the gate last judged: it is judged before anything is built on it.
            case WorkKind.Main when options.Gate && board.MainSha is { } head && head != board.MainGated && !flight.MainGating:
                yield return new WorkItem(WorkKind.Main, null, null, "red", "main moved", Sha: head, Worker: w.Name);
                break;
        }
    }

    // The work on its own in its turn: the rehearsals after the release cuts and before main's gate,
    // whatever the workers' Priority puts between them; with neither planned, where Priority puts them.
    internal static IReadOnlyList<WorkItem> InTurn(IReadOnlyList<WorkItem> own)
    {
        var rehearsals = own.Where(IsRehearsal).ToList();
        var rest = own.Where(i => !IsRehearsal(i)).ToList();
        var afterCuts = rest.FindLastIndex(i => i.Kind == WorkKind.Release) + 1;
        var main = rest.FindIndex(i => i.Kind == WorkKind.Main);
        if (afterCuts == 0 && main < 0) return own;
        rest.InsertRange(main < afterCuts ? afterCuts : main, rehearsals);
        return rest;
    }

    static bool IsRehearsal(WorkItem item)
    {
        return item is { Kind: WorkKind.Release, Why: ReleaseJob.Rehearsal };
    }

    // Every open pin PR no job here works, but one red only where main is red: it waits for main to move;
    // one outside its window (PinOptions.Lands), unless it carries a failed release's fix; and one with no
    // verdict at its head, a green that ran less included (PinBumps.Standing), on a machine that cannot run every browser suite of the fleet (PinSuites).
    static IEnumerable<WorkItem> Bumps(Worker w, BoardSnapshot board, IReadOnlySet<int> release, PlannerOptions options, List<string> notes)
    {
        // A worker's Command gates the default repository by itself and runs no browser suite.
        var lacks = w.Options.Command is null ? options.PinSuitesLacked : options.PinSuites;
        foreach (var b in board.Bumps)
        {
            if (board.Flight.ReviewPrs.Contains(b.Number) || b.Gate == CiState.Pending && !b.Conflict) continue;
            if (b.Gate == CiState.Red && b.Held is { } held && !b.Conflict)
            {
                notes.Add($"pin PR #{b.Number} (to {b.Version}) waits open on its red tests: #{held}");
                continue;
            }
            if (b.Waits && !(b.Story is { } s && release.Contains(s)))
            {
                notes.Add($"pin PR #{b.Number} (to {b.Version}) waits for its window");
                continue;
            }
            if (b.Gate is null && !b.Conflict && lacks.Count > 0)
            {
                notes.Add($"pin PR #{b.Number} (to {b.Version}) waits for a machine that runs {PinSuites.Owned(options.PinSuites)}; this one lacks {PinSuites.Lacked(lacks, options.PinSuites.Count)}");
                continue;
            }
            var why = b.Conflict ? "does not merge with main" : b.Gate switch
            {
                CiState.Green => "green: lands",
                CiState.Red => "red: its tests to the story built on its branch, else to the story that owns the adaptation",
                _ => "no gate at this head",
            };
            yield return new WorkItem(WorkKind.Gate, null, b.Number, "gate", $"pin to {b.Version}, {why}", Worker: w.Name, Suites: b.Gate is null && !b.Conflict && w.Options.Command is null);
        }
    }

    // The pin PRs that wait open on a red of their tests, with the stories they wait on.
    internal static IReadOnlyList<HeldPin> HeldPins(BoardSnapshot board, IReadOnlyList<Issue> issues)
    {
        var held = new List<HeldPin>();
        foreach (var b in board.Bumps)
        {
            if (b.Gate != CiState.Red || b.Held is not { } story || b.HeldSince is not { } since) continue;
            var blockers = issues.FirstOrDefault(i => i.Number == story)?.OpenBlockers ?? [];
            held.Add(new HeldPin(b.Number, b.Version, since, [story, .. blockers]));
        }
        return held;
    }

    // Every open merge-back no job here works, but one red only where main is red: it waits for main to move.
    static IEnumerable<WorkItem> MergeBacks(Worker w, BoardSnapshot board)
    {
        foreach (var b in board.MergeBacks)
        {
            if (board.Flight.ReviewPrs.Contains(b.Number) || b.Gate == CiState.Pending && !b.Conflict) continue;
            var why = b.Conflict ? "does not merge with main" : b.Gate switch
            {
                CiState.Green => "green: lands",
                CiState.Red => "red: to a story that carries it",
                _ => "no gate at this head",
            };
            yield return new WorkItem(WorkKind.Gate, null, b.Number, "gate", $"merge-back of {b.Branch}, {why}", Worker: w.Name);
        }
    }

    static WorkItem ItemOf(Worker w, Issue i, StoryPr? pr, string? state, BoardSnapshot board, PlannerOptions options)
    {
        var red = Red(i, options);
        var bug = i.Has(Labels.Bug);
        if (pr is not null)
        {
            var home = pr.Repo == board.Repo;
            var where = home ? $"PR #{pr.Number}" : $"{pr.Repo.Split('/')[1]} PR #{pr.Number}";
            var other = home ? null : pr.Repo;
            return w.Kind switch
            {
                WorkKind.Gate => new WorkItem(WorkKind.Gate, i.Number, pr.Number, bug ? "bug" : red ? "red" : "gate", "no gate at this head", PrRepo: other, Worker: w.Name,
                    Ahead: MergeQueue.Ahead(pr, board, Free(board, options), Red(i, options)) is { Count: > 0 } ahead ? Markers.Ahead(ahead) : null),
                WorkKind.Review => new WorkItem(WorkKind.Review, i.Number, pr.Number, bug ? "bug" : red ? "red" : "review", pr.Word == "approved" ? Lands : "green, unread", PrRepo: other, Worker: w.Name),
                _ => new WorkItem(w.Kind!.Value, i.Number, pr.Number, bug ? "bug" : red ? "red" : "round", state switch
                {
                    "red" when options.Gates(pr.Repo, board.Repo) => $"round ({where}: gate red)",
                    "red" => $"round ({where}: CI red)",
                    "conflict" => $"round ({where}: CI conflict)",
                    _ => $"round ({where} read {pr.Word} at {pr.Sha[..Math.Min(8, pr.Sha.Length)]})",
                }, Sha: pr.Sha, PrRepo: pr.Repo, Worker: w.Name),
            };
        }
        if (w.Kind == WorkKind.Qa) return new WorkItem(WorkKind.Qa, i.Number, null, "qa", "released", Worker: w.Name);
        if (w.Kind == WorkKind.Analyze)
        {
            var stalled = i.Has(Labels.Stalled);
            return new WorkItem(WorkKind.Analyze, i.Number, null, bug ? "bug" : stalled ? "stalled" : "analyze", stalled ? "stalled" : "analyze", Worker: w.Name);
        }
        var tier = bug ? "bug" : red ? "red" : i.Has(Labels.P1) ? "p1" : i.ParentPercent > 0 ? "epic" : "rest";
        return new WorkItem(w.Kind!.Value, i.Number, null, tier, tier, Worker: w.Name);
    }

    // A chore a worker's Starting event planned: it runs only for an item that starts.
    internal static bool IsStarting(Chore c)
    {
        return c.Why.EndsWith(": Starting", StringComparison.Ordinal);
    }

    // A keeper's chore: planned from the pass's read, with no job's lock on the story behind it.
    internal static bool Kept(Chore c)
    {
        return c.Why.EndsWith($": {Executed}", StringComparison.Ordinal);
    }

    // A worker's actions on a story, as chores the loop applies: what is already so is left out.
    static IEnumerable<Chore> ChoresOf(Worker w, string evt, Issue i)
    {
        if (!w.On.TryGetValue(evt, out var actions)) yield break;
        var why = $"{w.Name}: {evt}";
        foreach (var a in actions)
        {
            if (a.MoveTo is { } stage && stage != i.Stage) yield return new Chore(ChoreKind.MoveStage, i.Number, stage, why);
            if (a.RemoveLabel is { } remove)
            {
                foreach (var l in ActionOptions.Names(remove).Where(i.Has)) yield return new Chore(ChoreKind.Unlock, i.Number, l, why);
            }
            if (a.AddLabel is { } add)
            {
                foreach (var l in ActionOptions.Names(add).Where(l => !i.Has(l))) yield return new Chore(ChoreKind.AddLabel, i.Number, l, why);
            }
            if (a.Comment is { } comment) yield return new Chore(ChoreKind.Comment, i.Number, comment, why);
            if (a.Close is true) yield return new Chore(ChoreKind.Close, i.Number, "", why);
        }
    }
}
