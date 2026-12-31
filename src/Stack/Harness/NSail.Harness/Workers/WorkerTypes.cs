// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Harness.Planning;

namespace NSail.Harness.Workers;

// What each worker Type is: the job it runs, whether it runs over stories or on its own (a release,
// main's verification, a QA drain), what it needs from the machine, and its defaults — the filter a
// worker of the type starts from, the events its jobs end in, and what each event does on the board
// unless the worker says otherwise. A worker changes only what it names.
public sealed record WorkerType(
    string Name,
    WorkKind? Kind,
    bool OverStories,
    bool HasAgent,
    FilterOptions Filter,
    IReadOnlyList<string> Events,
    IReadOnlyDictionary<string, IReadOnlyList<ActionOptions>> Defaults,
    int Minutes)
{
    // The events every job ends in: before it runs, then succeeded or failed, then always.
    public static readonly string[] BaseEvents = ["Starting", "Succeeded", "Failed", "Executed"];
}

public static class WorkerTypes
{
    static readonly string PrStages = string.Join('|', Stages.Worked);

    // The holds a story waits under for someone's word; locks (a job's own labels) are the engine's.
    static readonly List<string> Holds = ["!ruling", "!stalled", "!blocked", "!hand", "!unwalkable", "!halving"];

    static ActionOptions MoveTo(string stage)
    {
        return new() { MoveTo = stage };
    }

    static ActionOptions Add(string labels)
    {
        return new() { AddLabel = labels };
    }

    static ActionOptions Remove(string labels)
    {
        return new() { RemoveLabel = labels };
    }

    static ActionOptions Say(string comment)
    {
        return new() { Comment = comment };
    }

    static ActionOptions Close()
    {
        return new() { Close = true };
    }

    // A bug's comment carries the marker the next walk counts (BugAgain).
    public const string QaBugMarker = "<!-- qa-bug -->";
    const string QaBug = "QA caminó esto y no pasa.\n\n{report}\n\n" + QaBugMarker;
    public const string QaDoubtMarker = "<!-- qa-doubt -->";
    const string QaDoubt = "QA no pudo caminarla.\n\n{report}\n\n" + QaDoubtMarker;

    // Beside a doubt's marker, in its report: the instant the doubt holds the story until (QaJob.Doubted).
    public static string QaHoldMarker(DateTimeOffset until)
    {
        return $"<!-- qa-hold:{until.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture)} -->";
    }

    static readonly IReadOnlyDictionary<string, IReadOnlyList<ActionOptions>> None = new Dictionary<string, IReadOnlyList<ActionOptions>>();

    public static readonly IReadOnlyDictionary<string, WorkerType> All = new Dictionary<string, WorkerType>(StringComparer.OrdinalIgnoreCase)
    {
        // Ready: shaped for a cold builder. Ruling: a question waits for a hand. Unwalkable: the story
        // cannot be proven by a walk and nothing in it can be changed so it can — it waits where it is
        // for a hand to provide what is missing, and asks nobody a question. Ready, Ruling and Unwalkable end a stalled
        // story's stall. Split: filed again as parts under it, which are what is built.
        // Elsewhere: its parts in other repositories are filed first and it waits for them blocked; it ends a stall too, so the
        // story returns from its blockers to the round on its PR.
        // Reverted: a release red sorted complex, whose culprits' revert the harness opened onto
        // main: to Review, where its release job proves it and it lands on green with no read.
        // Halve: a release red sorted with no culprit: to Ready wearing `halving`,
        // while its release job halves the commits for the one that turned its tests red.
        // Closed: a `telemetry` story whose error did not recur, closed as completed — the watch files it again.
        // Acted: a stalled story's verbs ran (Jobs.Verbs), which end the stall. Repeated: a cause took the same
        // verb a second time in a week, so the harness filed a story about itself and this one waits on it.
        // Held: what moves it is a hand's (the analyst's `hand`, or a stall nothing moved since the one before):
        // it waits `stalled` where it stands, which the job put on, until a hand lifts the label.
        ["Analyze"] = new("Analyze", WorkKind.Analyze, true, true,
            new FilterOptions { Status = Stages.Analyze, SubIssues = "0", Pr = "none", Labels = Holds },
            [.. WorkerType.BaseEvents, "Ready", "Reverted", "Halve", "Ruling", "Unwalkable", "Done", "Closed", "Split", "Elsewhere", "Acted", "Repeated", "Held"],
            new Dictionary<string, IReadOnlyList<ActionOptions>>
            {
                ["Ready"] = [MoveTo(Stages.Ready), Remove(Labels.Stalled)],
                ["Reverted"] = [MoveTo(Stages.Review), Remove(Labels.Stalled)],
                ["Halve"] = [MoveTo(Stages.Ready), Add(Labels.Halving), Remove(Labels.Stalled)],
                ["Ruling"] = [Add(Labels.Ruling), Remove(Labels.Stalled)],
                ["Unwalkable"] = [Add(Labels.Unwalkable), Remove(Labels.Stalled)],
                ["Done"] = [MoveTo(Stages.Merged), Remove(Labels.Stalled)],
                ["Closed"] = [MoveTo(Stages.Closed), Remove(Labels.Stalled), Close()],
                ["Split"] = [MoveTo(Stages.Backlog), Remove(Labels.Stalled)],
                ["Elsewhere"] = [MoveTo(Stages.Backlog), Remove(Labels.Stalled)],
                ["Acted"] = [Remove(Labels.Stalled)],
                ["Repeated"] = [Add(Labels.Blocked), Remove(Labels.Stalled)],
                ["Held"] = [],
            }, Minutes: 45),
        // Started: a builder took it. Opened, Pushed: to Review, where the gate decides what follows. Answered:
        // the builder answered its review's findings in words, with nothing to push: to Review, where the
        // same head is read again. Ruling: the builder's question waits for a hand's word. Reanalyze: a
        // release red's question, a change that has to land in another repository first, or the builder's
        // word that main already carries the story's work, which goes to the analyst with no hold. Held: the
        // builder asks for a hand, or its wall names no story: it waits `stalled` in Analyze, which the job
        // put on, until a hand lifts the label. HandedOff: the next voyage takes it. Walled: something
        // outside the story must change first, so it waits blocked in Backlog, where the rule that lifts
        // `blocked` lifts it. Landed: it rode main meanwhile. Unfinished: the voyage ended with no PR open
        // (it died, its push was refused, the quota wall), so a builder takes it again. Stalled: two dead
        // voyages, for the analyst.
        ["Develop"] = new("Develop", WorkKind.Dev, true, true,
            new FilterOptions { Status = Stages.Ready, SubIssues = "0", Pr = "none", Unblocked = true, Labels = Holds },
            [.. WorkerType.BaseEvents, "Started", "Opened", "Pushed", "Answered", "Ruling", "Reanalyze", "Held", "HandedOff", "Walled", "Landed", "Unfinished", "Stalled"],
            new Dictionary<string, IReadOnlyList<ActionOptions>>
            {
                ["Started"] = [MoveTo(Stages.InProgress)],
                ["Opened"] = [MoveTo(Stages.Review)],
                ["Pushed"] = [MoveTo(Stages.Review)],
                ["Answered"] = [MoveTo(Stages.Review)],
                ["Ruling"] = [Add(Labels.Ruling), MoveTo(Stages.Analyze)],
                ["Reanalyze"] = [MoveTo(Stages.Analyze)],
                ["Held"] = [MoveTo(Stages.Analyze)],
                ["HandedOff"] = [MoveTo(Stages.Ready)],
                ["Walled"] = [Add(Labels.Blocked), MoveTo(Stages.Backlog)],
                ["Landed"] = [MoveTo(Stages.Merged)],
                ["Unfinished"] = [MoveTo(Stages.Ready)],
                ["Stalled"] = [MoveTo(Stages.Analyze)],
            }, Minutes: 240),
        // Clean: merged, nothing of the story left open. StillOpen: merged, another PR of it open.
        // Findings: Ready again, where the planner sends it to a round. Ruling: the PR found the story
        // itself wrong, and it waits for a hand's word: the PR stays, so a review would read it again.
        // A release red waits for no hand: its crack goes back to the builder as Findings. MergeRefused:
        // a clean read the code host would not merge. Stalled: no verdict, or findings on the fourth read.
        // Carry: clean and merged into a line's branch (ReleaseJob.LineBranch): the fix is owed to the default
        // branch, and the story goes back to Ready for the voyage that carries it (DevJob).
        // Approved: clean, from a worker that does not merge (Merge false): the head carries the
        // reviewer's status (Markers.ReviewContext) and the PR waits for a hand's merge.
        ["Review"] = new("Review", WorkKind.Review, true, true,
            new FilterOptions { Status = PrStages, Pr = "open", Checks = "unread", Labels = Holds },
            [.. WorkerType.BaseEvents, "Clean", "StillOpen", "Carry", "Findings", "Ruling", "MergeRefused", "Stalled", "Approved"],
            new Dictionary<string, IReadOnlyList<ActionOptions>>
            {
                ["Clean"] = [MoveTo(Stages.Merged), Remove($"{Labels.Claimed},{Labels.Stalled}")],
                ["StillOpen"] = [Remove(Labels.Claimed), MoveTo(Stages.Ready)],
                ["Carry"] = [Remove(Labels.Claimed), MoveTo(Stages.Ready)],
                ["Findings"] = [MoveTo(Stages.Ready)],
                ["Ruling"] = [Add(Labels.Ruling), MoveTo(Stages.Analyze)],
                ["MergeRefused"] = [MoveTo(Stages.Ready)],
                ["Stalled"] = [MoveTo(Stages.Analyze)],
                ["Approved"] = [Remove(Labels.Stalled)],
            }, Minutes: 60),
        // Verify a PR (Target pr) runs over stories; Verify main (Target main) on its own: see Kind.
        // OutOfTime: a PR's head red by time alone (the clock ran out with nothing failed, past the one
        // retry a saturated machine earns); no builder can make the machine faster, so the analyst reads it
        // (`stalled`), and may have the head gated again (Jobs.Verbs).
        // Stalled: red again at the one more gate a round's words bought (DevJob.Rerun), for the analyst and a hand, or
        // the PR's fourth red of its own with no green between, for the analyst. Held: another own red after that
        // stall, still with no green: it waits `stalled` in Analyze until a hand lifts the label.
        ["Verify"] = new("Verify", WorkKind.Gate, true, false,
            new FilterOptions { Status = PrStages, Pr = "open", Checks = "ungated", Labels = Holds },
            [.. WorkerType.BaseEvents, Jobs.GateJob.OutOfTimeEvent, Jobs.GateJob.StalledEvent, Jobs.GateJob.HeldEvent],
            new Dictionary<string, IReadOnlyList<ActionOptions>>
            {
                [Jobs.GateJob.OutOfTimeEvent] = [Add(Labels.Stalled), MoveTo(Stages.Analyze)],
                [Jobs.GateJob.StalledEvent] = [MoveTo(Stages.Analyze)],
                [Jobs.GateJob.HeldEvent] = [MoveTo(Stages.Analyze)],
            }, Minutes: 45),
        // One story walked in a browser on the test tenant, the one its release went live on; its
        // events are the walker's verdicts, and {report} in a comment is what the walker wrote. Ok and
        // NotApplicable close it. Bug sends it back to Analyze with the report; BugAgain is a second
        // bug since a hand last lifted a hold — a fix that did not hold waits for a hand. Unwalkable: the
        // story cannot be walked as it stands (it needs something nobody provided: an account, an
        // environment, a person, a payment), so it stays Released wearing `unwalkable` and the report
        // says what a hand provides; the label off, it is walked again. NotLive: its tenant does not run it yet; nothing moves, and the pass plans no walk of it until it does (LiveBuilds), or for QaJob.DoubtRecheck where it reads otherwise.
        // Doubt: the walk could not be made for a reason outside the story (the tenant is down, the
        // tools failed); its report goes on the story, nothing moves and it is tried once more after
        // QaJob.DoubtRecheck, or at the horizon its report names (`Until:`, capped by DoubtHoldHours).
        // DoubtAgain is a second doubt since a hand last lifted a hold — one that names a horizon is not
        // the second over plain ones, and counts against the next once its hold passed: the wall did
        // not go away by itself, so the story waits for a hand where it stands. NoVerdict: the
        // walker died. The story stands in QA only while it is walked (QaJob.Walk); one a dead harness left
        // there is walked again.
        ["Test"] = new("Test", WorkKind.Qa, true, false,
            new FilterOptions { Status = $"{Stages.Released}|{Stages.Qa}", InVersion = true, Labels = Holds },
            [.. WorkerType.BaseEvents, "Ok", "NotApplicable", "Bug", "BugAgain", "Unwalkable", "NotLive", "Doubt", "DoubtAgain", "NoVerdict"],
            new Dictionary<string, IReadOnlyList<ActionOptions>>
            {
                ["Ok"] = [Say("{report}"), MoveTo(Stages.Closed), Close()],
                ["NotApplicable"] = [Say("{report}"), MoveTo(Stages.Closed), Close()],
                ["Bug"] = [Say(QaBug), MoveTo(Stages.Analyze)],
                ["BugAgain"] = [Say(QaBug), Add(Labels.Stalled), MoveTo(Stages.Analyze)],
                ["Unwalkable"] = [Say("**QA no puede caminarla**\n\n{report}"), Add(Labels.Unwalkable)],
                ["Doubt"] = [Say(QaDoubt)],
                ["DoubtAgain"] = [Say(QaDoubt), Add(Labels.Stalled)],
                ["NoVerdict"] = [Say("QA terminó sin veredicto.\n\n{report}")],
            }, Minutes: 60),
        ["Release"] = new("Release", WorkKind.Release, false, false, new FilterOptions(), WorkerType.BaseEvents, None, Minutes: 150),
        // Reads a log source for errors and files a story per new one (Watching): no agent, no story of its own.
        ["Watch"] = new("Watch", WorkKind.Watch, false, false, new FilterOptions(), WorkerType.BaseEvents, None, Minutes: 10),
        ["Standup"] = new("Standup", WorkKind.Standup, false, false, new FilterOptions(), WorkerType.BaseEvents, None, Minutes: 10),
        // Prunes the organization's container packages once per firing (Pruning.PackagePrune): no agent, no story.
        ["Packages"] = new("Packages", WorkKind.Packages, false, false, new FilterOptions(), WorkerType.BaseEvents, None, Minutes: 60),
        ["UpdateBoard"] = new("UpdateBoard", null, true, false, new FilterOptions(), ["Executed"], None, Minutes: 0),
    };

    // The type that runs a kind of job.
    public static WorkerType? Of(WorkKind kind)
    {
        return All.Values.FirstOrDefault(t => t.Kind == kind);
    }
}
