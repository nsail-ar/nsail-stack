// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// The README's table of endings is the list the loop applies (JobEnding.All), row by row and cell by cell. That the
// loop and the jobs do what the list says: JobLimitTests, and each job's own run out of time.
public class JobEndingTableTests
{
    static readonly Dictionary<EndedBy, string> By = new()
    {
        [EndedBy.Story] = "the story's",
        [EndedBy.Machine] = "the machine's",
        [EndedBy.Provider] = "the provider's",
        [EndedBy.OutOfTime] = "out of time",
        [EndedBy.NothingToDo] = "nothing to do",
        [EndedBy.Person] = "stopped by a person",
        [EndedBy.Host] = "stopped with the host",
    };

    static readonly Dictionary<EndingCount, string> Counts = new()
    {
        [EndingCount.Nothing] = "nothing",
        [EndingCount.Try] = "a try",
        [EndingCount.Own] = "a try, and what its job says on the story: a dead voyage, a death of the analysis, a red of the PR's own",
        [EndingCount.Break] = "a try, and a break",
        [EndingCount.DeadVoyage] = "a try, and a dead voyage, unless its PR moved under the round or waits for main",
        [EndingCount.DeadAnalysis] = "a try, and a death of the analysis",
    };

    static readonly Dictionary<EndingWait, string> Waits = new()
    {
        [EndingWait.Board] = "none: the next pass that plans it",
        [EndingWait.Own] = $"none: the next pass that plans it; a QA walk, the next cut, `QaJob.{nameof(QaJob.DoubtRecheck)}` or its doubt's own hold",
        [EndingWait.Item] = $"`HarnessLoop.{nameof(HarnessLoop.Backoff)}`, its item",
        [EndingWait.Worker] = $"`HarnessLoop.{nameof(HarnessLoop.Backoff)}`, every job of its worker on the machine",
        [EndingWait.Turnless] = $"`DevJob.{nameof(DevJob.TurnlessHold)}`, its item",
        [EndingWait.Limit] = $"what it asked, from `HarnessLoop.{nameof(HarnessLoop.MinLimitBackoff)}` to `HarnessLoop.{nameof(HarnessLoop.MaxLimitBackoff)}`, its item and every pass",
        [EndingWait.Quota] = "the wall's reset, every agent on the machine",
        [EndingWait.Pause] = "the harness pauses until a pass runs the step again and it succeeds",
        [EndingWait.PassOrHand] = "none: the next pass gates it again; a person lifts the hold, at the second in a row",
        [EndingWait.Analyst] = "the analyst's word",
        [EndingWait.Lapse] = $"the head's pending mark lapses, `HarnessLoop.{nameof(HarnessLoop.PendingGate)}`",
        [EndingWait.Cut] = "the next cut",
        [EndingWait.Head] = "a new head, or the red's fix",
        [EndingWait.Hand] = "a person lifts the hold",
        [EndingWait.OtherHarness] = "none here: the story is the other harness's",
    };

    static readonly Dictionary<EndingHold, string> Holds = new()
    {
        [EndingHold.None] = "none",
        [EndingHold.Event] = $"what its job put on, and its event's actions (`Worker.{nameof(Worker.On)}`, else its type's in `{nameof(WorkerTypes)}`)",
        [EndingHold.Stalled] = "`stalled`",
        [EndingHold.StalledAtSecond] = "`stalled` at the second in a row",
        [EndingHold.StalledAndRulingAtSecond] = "`stalled` and `ruling` at the second in a row, or the first on a story already stalled",
        [EndingHold.HeldAtSecond] = "`stalled` held for a person, at the second in a row at the PR's head; none with no story, whose head is red",
        [EndingHold.Hand] = "`hand`",
    };

    static string Row(JobEnding e)
    {
        var result = e.Result is { } word ? $"`{word}`" : "`failed`, or `ok` where its outcome is no red";
        return $"| {By[e.By]} | {e.Name} | {result} | {Counts[e.Counts]} | {Waits[e.Waits]} | {Holds[e.Holds]} |";
    }

    static IReadOnlyList<string> Table()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NSail.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return [.. File.ReadLines(Path.Combine(dir.FullName, "src", "Stack", "Harness", "README.md"))
            .SkipWhile(l => l != "## How a job ends").Skip(1)
            .TakeWhile(l => !l.StartsWith("## ", StringComparison.Ordinal))
            .Where(l => l.StartsWith('|'))
            .Skip(2)];
    }

    [Fact]
    public void EveryEndingHasItsRowAndEveryRowSaysWhatTheCodeDoes()
    {
        Assert.Equal(JobEnding.All.Select(Row), Table());
    }

    [Fact]
    public void TheListHoldsEveryEndingAndEveryWhose()
    {
        var declared = typeof(JobEnding).GetFields().Where(f => f.FieldType == typeof(JobEnding)).Select(f => (JobEnding)f.GetValue(null)!);

        Assert.Equal(declared.Select(e => e.Name).Order(), JobEnding.All.Select(e => e.Name).Order());
        Assert.Equal(Enum.GetValues<EndedBy>(), JobEnding.All.Select(e => e.By).Distinct().Order());
    }
}
