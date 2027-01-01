// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Jobs;

// Whose ending a job's is.
internal enum EndedBy
{
    Story,
    Machine,
    Provider,
    OutOfTime,
    NothingToDo,
    Person,
    Host,
}

// What an ending counts. Any but Nothing is one of the story's tries of the day, when the job ran an agent
// (JobHistory.Seated), and one of the crew's jobs (JobStats).
internal enum EndingCount
{
    Nothing,
    Try,
    // A try, and whatever its job says of itself on the story.
    Own,
    Break,
    DeadVoyage,
    DeadAnalysis,
}

// What the next try waits for.
internal enum EndingWait
{
    Board,
    // The board's, but for a QA walk, which keeps clocks of its own (HarnessLoop.WalkRests).
    Own,
    Item,
    Worker,
    // The hold its builder names (JobOutcome.HeldUntil).
    Turnless,
    Limit,
    Quota,
    Pause,
    // The next pass; a hand where it held the story.
    PassOrHand,
    Analyst,
    Lapse,
    Cut,
    Head,
    Hand,
    OtherHarness,
}

// The hold an ending leaves on the story.
internal enum EndingHold
{
    None,
    Event,
    Stalled,
    StalledAtSecond,
    StalledAndRulingAtSecond,
    // `stalled` held for a hand (Lifts.HoldForHand), at the second in a row at the PR's head.
    HeldAtSecond,
    Hand,
}

// How a job ended: the closed list, with what follows each. HarnessLoop.Sail applies it; the count, the wait and
// the hold of a job out of time are its own job's work, a kind each, before it ends. The README's table of
// endings is this list, row by row (JobEndingTableTests). Result is the word its record keeps; null where the
// outcome says it (ok or failed).
internal sealed record JobEnding(string Name, EndedBy By, string? Result, EndingCount Counts, EndingWait Waits, EndingHold Holds)
{
    public static readonly JobEnding Done = new("done", EndedBy.Story, "ok", EndingCount.Own, EndingWait.Own, EndingHold.Event);
    public static readonly JobEnding Failed = new("failed", EndedBy.Story, "failed", EndingCount.Own, EndingWait.Own, EndingHold.Event);
    public static readonly JobEnding Broke = new("broke", EndedBy.Story, "broke", EndingCount.Break, EndingWait.Item, EndingHold.StalledAtSecond);

    public static readonly JobEnding WorkspaceNotPrepared = new("workspace not prepared", EndedBy.Machine, HarnessLoop.MachineResult, EndingCount.Nothing, EndingWait.Worker, EndingHold.None);
    public static readonly JobEnding SharedStepFailed = new("shared step failed", EndedBy.Machine, HarnessLoop.SharedResult, EndingCount.Nothing, EndingWait.Pause, EndingHold.None);
    public static readonly JobEnding Saturated = new("gate out of time, machine saturated", EndedBy.Machine, HarnessLoop.MachineResult, EndingCount.Nothing, EndingWait.Item, EndingHold.None);
    public static readonly JobEnding NoBuildTurn = new("no build turn for a voyage", EndedBy.Machine, HarnessLoop.MachineResult, EndingCount.Nothing, EndingWait.Turnless, EndingHold.None);
    public static readonly JobEnding MachineFailed = new("a disk read or write, or a git command, that failed", EndedBy.Machine, HarnessLoop.MachineResult, EndingCount.Nothing, EndingWait.Item, EndingHold.None);

    public static readonly JobEnding Limited = new("limit", EndedBy.Provider, HarnessLoop.ProviderResult, EndingCount.Nothing, EndingWait.Limit, EndingHold.None);
    public static readonly JobEnding ProviderFailed = new("failure, or a call nobody answered", EndedBy.Provider, HarnessLoop.ProviderResult, EndingCount.Nothing, EndingWait.Item, EndingHold.None);
    public static readonly JobEnding QuotaWall = new("the agent's quota wall", EndedBy.Provider, "quiet", EndingCount.Nothing, EndingWait.Quota, EndingHold.None);

    public static readonly JobEnding GateOutOfTime = new("a PR's gate", EndedBy.OutOfTime, null, EndingCount.Try, EndingWait.PassOrHand, EndingHold.HeldAtSecond);
    public static readonly JobEnding MainOutOfTime = new("main's gate", EndedBy.OutOfTime, null, EndingCount.Try, EndingWait.Lapse, EndingHold.None);
    public static readonly JobEnding VoyageOutOfTime = new("a voyage", EndedBy.OutOfTime, null, EndingCount.DeadVoyage, EndingWait.Board, EndingHold.StalledAtSecond);
    public static readonly JobEnding AnalysisOutOfTime = new("an analysis", EndedBy.OutOfTime, null, EndingCount.DeadAnalysis, EndingWait.Board, EndingHold.StalledAndRulingAtSecond);
    public static readonly JobEnding ReviewOutOfTime = new("a review", EndedBy.OutOfTime, null, EndingCount.Try, EndingWait.Analyst, EndingHold.Stalled);
    public static readonly JobEnding WalkOutOfTime = new("a QA walk", EndedBy.OutOfTime, null, EndingCount.Try, EndingWait.Cut, EndingHold.None);
    public static readonly JobEnding ReleaseOutOfTime = new("a release's suite", EndedBy.OutOfTime, null, EndingCount.Try, EndingWait.Head, EndingHold.None);

    public static readonly JobEnding NothingToDo = new("nothing to do", EndedBy.NothingToDo, "quiet", EndingCount.Nothing, EndingWait.Item, EndingHold.None);

    public static readonly JobEnding StoppedByPerson = new("stopped by a person", EndedBy.Person, HarnessLoop.StoppedResult, EndingCount.Nothing, EndingWait.Hand, EndingHold.Hand);

    public static readonly JobEnding StoppedWithHost = new("the host's stop", EndedBy.Host, HarnessLoop.StoppedResult, EndingCount.Nothing, EndingWait.Board, EndingHold.None);
    public static readonly JobEnding LockLost = new("its lock went to another harness", EndedBy.Host, HarnessLoop.StoppedResult, EndingCount.Nothing, EndingWait.OtherHarness, EndingHold.None);

    public static readonly IReadOnlyList<JobEnding> All =
    [
        Done, Failed, Broke,
        WorkspaceNotPrepared, SharedStepFailed, Saturated, NoBuildTurn, MachineFailed,
        Limited, ProviderFailed, QuotaWall,
        GateOutOfTime, MainOutOfTime, VoyageOutOfTime, AnalysisOutOfTime, ReviewOutOfTime, WalkOutOfTime, ReleaseOutOfTime,
        NothingToDo,
        StoppedByPerson,
        StoppedWithHost, LockLost,
    ];

    // The results no ending that counts records: a job that ended so is neither the story's try nor the crew's job.
    public static readonly IReadOnlySet<string> Uncounted = All.Where(e => !e.Counted).Select(e => e.Result!).ToHashSet(StringComparer.Ordinal);

    public bool Counted => Counts is not EndingCount.Nothing;

    // The metric's outcome: a job that ended on its own is `ok` there, whatever it came to.
    public string Metric => Result is null or "ok" or "failed" or "quiet" ? "ok" : Result;

    public string ResultOf(JobOutcome? outcome)
    {
        return Result ?? (outcome is { Failed: true } ? "failed" : "ok");
    }

    // The ending of a job that returned. One that met the quota wall with nothing to do had nothing to do; the wall stands all the same.
    public static JobEnding Of(JobOutcome outcome, WorkKind kind)
    {
        if (outcome.Idle) return NothingToDo;
        if (outcome.QuotaUntil is not null) return QuotaWall;
        if (kind is WorkKind.Dev && outcome.HeldUntil is not null) return NoBuildTurn;
        if (outcome.OutOfTime && OutOfTimeOf(kind) is { } late) return late;
        return outcome.Failed ? Failed : Done;
    }

    // The ending of a job that threw. `stopping` is its own token cancelled, by the host, a hand or a lost lock.
    public static JobEnding Of(Exception fault, bool stopping, bool lost, bool byHand)
    {
        return fault switch
        {
            ProviderException { RetryAfter: not null } => Limited,
            ProviderException when HarnessLoop.ProviderWait(fault) is not null => ProviderFailed,
            SharedStepException when !stopping => SharedStepFailed,
            SharedStepException or OperationCanceledException when stopping => lost ? LockLost : byHand ? StoppedByPerson : StoppedWithHost,
            WorkspaceFault => WorkspaceNotPrepared,
            GateJob.MachineSaturated => Saturated,
            _ when IsMachines(fault) => MachineFailed,
            _ => Broke,
        };
    }

    // Whether the machine failed the job: a git command that failed, or a disk that refused a read or a write. The exact
    // type alone: a file or folder that is not there derives from it, and so says nothing of the disk; a connection
    // that dropped is raised as it too, over its socket's.
    internal static bool IsMachines(Exception fault)
    {
        return fault is GitFault or UnauthorizedAccessException
            || fault.GetType() == typeof(IOException) && fault.InnerException is not System.Net.Sockets.SocketException;
    }

    // Null for a kind no clock of its own ends.
    static JobEnding? OutOfTimeOf(WorkKind kind)
    {
        return kind switch
        {
            WorkKind.Gate => GateOutOfTime,
            WorkKind.Main => MainOutOfTime,
            WorkKind.Dev => VoyageOutOfTime,
            WorkKind.Analyze => AnalysisOutOfTime,
            WorkKind.Review => ReviewOutOfTime,
            WorkKind.Qa => WalkOutOfTime,
            WorkKind.Release => ReleaseOutOfTime,
            _ => null,
        };
    }
}
