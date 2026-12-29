// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// A worker: one kind of work the harness takes, by its Type (Analyze, Develop, Review, Verify, Test,
// Release, Watch, Standup, Packages, UpdateBoard), over the stories its Filter matches, when its When holds. Workers live in a
// dictionary by name, so a machine's appsettings.Local.json changes one by its name; Priority orders
// them (lower first), because a configuration's keys come back sorted, not in the order written.
// What a Type does by default — its filter, its conditions, its events — is the type's own
// (WorkerTypes): a worker only says what it changes.
public sealed class WorkerOptions
{
    [MachineOwn("what kind of work it runs")]
    public string Type { get; set; } = "";
    [FromOps(0, int.MaxValue)]
    public int Priority { get; set; }

    // Off without deleting it: a machine turns a worker of the shared file off in its Local.
    [FromOps]
    public bool Enabled { get; set; } = true;

    // The seat (Harness:Seats) an agent worker runs in; none for a worker with no agent.
    [MachineOwn("what it runs, and how")]
    public string? Seat { get; set; }

    // Added after the seat's own prompt: the worker's narrower words.
    [MachineOwn("what it runs, and how")]
    public string? Prompt { get; set; }
    [MachineOwn("what it runs, and how")]
    public string? PromptFile { get; set; }

    // Verify: what it verifies — `pr` (a story PR's head merged with main) or `main` (main's head).
    [MachineOwn("what it works on")]
    public string? Target { get; set; }

    // A command (Verify, Release, Test): a process or a script by its extension, its arguments.
    [MachineOwn("what it runs, and how")]
    public string? Command { get; set; }
    [MachineOwn("what it runs, and how")]
    public List<string> Args { get; set; } = [];

    // Release: the product it cuts (the command's argument, `{product}` in texts), the workflow its
    // green presses on the code host, and the default repository's file listing the paths whose
    // change makes the product worth cutting.
    [MachineOwn("what it works on")]
    public string? Product { get; set; }
    [MachineOwn("where it reads, writes, publishes or sends")]
    public string? Workflow { get; set; }
    [MachineOwn("what it works on")]
    public string? Paths { get; set; }

    // A Release's browser suite, run by the repository's builder: a test project, `{Product}` the
    // product's name. A Command runs instead when the worker names one.
    [MachineOwn("what it runs, and how")]
    public string? Suite { get; set; }

    // A Release whose suite is the repository's integration test projects (its Build's Integration),
    // every one of them. Such a worker may name no Workflow: it cuts nothing, it is a check — its
    // verdict is its suite's status on main's head, its red files the red-suite story of its Product
    // (the check's name), and its green closes that story once the head holds the fix.
    [MachineOwn("what it runs, and how")]
    public bool Integration { get; set; }

    // A Release that cuts only what another Release worker's suite found green, by that worker's
    // Product: its day's cut is due once that suite's newest verdict is green and newer than the
    // schedule's firing, and it cuts at the sha that verdict stands on, wherever main has moved to.
    [MachineOwn("what a cut stands on")]
    public string? Needs { get; set; }

    // A Release's rehearsals, read like When.Schedule: at each firing its suite runs on main's head as
    // its cut's would and stops at the verdict (ReleaseJob.Rehearse). Only a Release that ships and is
    // no Packages worker rehearses.
    [FromOps]
    public ScheduleCondition? Rehearse { get; set; }

    // A Release that names its image cuts by itself where the machine may push (HarnessOptions.Registry):
    // version, build, suite, image, tag, release page. Elsewhere its Workflow cuts, as with no Image.
    [MachineOwn("where it reads, writes, publishes or sends")]
    public ImageOptions? Image { get; set; }

    // A Release that ships packages instead of an image, under the same conditions (PackagesOptions).
    [MachineOwn("where it reads, writes, publishes or sends")]
    public PackagesOptions? Packages { get; set; }

    // A Release of a repository other than the default one (`owner/name`, one of Harness:Repositories):
    // its checkout, its builder, its marks, its tags, its release pages and a check's Publish are that
    // repository's.
    [MachineOwn("where it reads, writes, publishes or sends")]
    public string? Repository { get; set; }

    // A Release whose Workflow cuts: the minutes a release issue waits for the version after the press
    // before it says nothing came out and takes `hand`; none, an hour.
    [FromOps(1, FromOpsAttribute.YearOfMinutes)]
    public int? PublishMinutes { get; set; }

    public TimeSpan PublishWait => TimeSpan.FromMinutes(PublishMinutes ?? 60);

    // What a Release's tags start with before `v{version}`; none, `{product}/` (the lowercase
    // product). Empty tags the version alone, as a repository that releases one thing does.
    [MachineOwn("where it reads, writes, publishes or sends")]
    public string? TagPrefix { get; set; }

    // Whether a Release ships from this machine (an Image or Packages) rather than pressing a Workflow
    // or being a check.
    public bool Ships => Image is not null || Packages is not null;

    // Whether a Release's cut carries a red's fix on its release branch: it runs a suite, it is no check
    // and it ships no packages. Any other Release's red closes on the default branch's green.
    public bool CarriesFixes => (Command is not null || Suite is not null || Integration) && (Workflow is not null || Ships) && Packages is null;

    // Whether a Release opens no browser: the integration check, or a cut with no suite and no command to run.
    public bool Browserless => Integration || (Suite is null && Command is null);

    // The prefix of this Release's tags, before `v{version}`.
    public string TagPrefixOf(string product)
    {
        return TagPrefix ?? $"{product.ToLowerInvariant()}/";
    }

    // A check's output, published on its green: the files its command left under Publish.Path,
    // committed alone as the whole of Publish.Branch.
    [MachineOwn("where it reads, writes, publishes or sends")]
    public PublishOptions? Publish { get; set; }

    // What a Release is known by among the cuts planned and running: its Workflow, or, for one that
    // presses nothing, a name of its own.
    public string? ReleaseKey => Workflow ?? (Product is null ? null : $"suite:{Product.ToLowerInvariant()}");

    // The MCP servers its agent runs with, by name, and the tools it may call beyond its access
    // (a Test's browser, a repository's own script).
    [MachineOwn("what it runs, and how")]
    public Dictionary<string, CommandOptions> Mcp { get; set; } = [];
    [MachineOwn("what it runs, and how")]
    public List<string> Tools { get; set; } = [];

    // A command run once when the harness starts, before its first pass: what the worker's jobs need
    // on the machine and no checkout carries (a Test's browser). It runs in WorkRoot as the harness's
    // own account. One that fails holds the worker as a When that does not hold, until the next start.
    [MachineOwn("what it runs, and how")]
    public CommandOptions? Setup { get; set; }

    // Review: whether a clean read merges the PR. Off, it marks the head with the reviewer's status
    // (Markers.ReviewContext, a check a branch rule can require) and ends Approved: a hand merges.
    [MachineOwn("whether its word merges")]
    public bool Merge { get; set; } = true;

    // Watch: the log source it reads (a provider's Name), every how many minutes (none, an hour),
    // how many hours its first pass reads back (none, a day), the most stories one pass opens (none,
    // five), the area label a service the source names takes when no product (Harness:Products) has
    // that name, and the suffixes of a cell's name that are not production (none: test, qa, canary).
    [MachineOwn("what it works on")]
    public string? Source { get; set; }
    [FromOps(1, FromOpsAttribute.YearOfMinutes)]
    public int? Every { get; set; }
    [FromOps(1, FromOpsAttribute.YearOfHours)]
    public int? Lookback { get; set; }
    [FromOps(1, FromOpsAttribute.Count)]
    public int? MaxStories { get; set; }
    [MachineOwn("what it writes on the board and in commits")]
    public Dictionary<string, string> Areas { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    [MachineOwn("what counts as production")]
    public List<string>? NotProd { get; set; }

    // Standup: who its mail goes to.
    [MachineOwn("where it reads, writes, publishes or sends")]
    public List<string> To { get; set; } = [];

    // Packages: the newest tagged versions each container package keeps, the tags kept whatever their age
    // by package name, and whether it only says what it would delete.
    [MachineOwn("what deletes packages")]
    public int Keep { get; set; } = 5;
    [MachineOwn("what deletes packages")]
    public Dictionary<string, List<string>> Pinned { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    [MachineOwn("what deletes packages")]
    public bool DryRun { get; set; } = true;

    // Watch: minutes the window's end trails now, for a line the source ingests late (none, five).
    [FromOps(0, FromOpsAttribute.YearOfMinutes)]
    public int? IngestLag { get; set; }

    // The job is cut at this age; none takes the type's.
    [FromOps(1, FromOpsAttribute.YearOfMinutes)]
    public int? Minutes { get; set; }

    // The most jobs of this worker at once on this machine, under the machine's own Capacity.
    [FromOps(0, FromOpsAttribute.Count)]
    public int? Max { get; set; }

    // The most jobs with an agent this machine runs over one story in a day, counted by the kind of
    // work (two workers of one Type share the count) since a hand last lifted a hold; none, no cap.
    // The next one is not started: the story takes `ruling` and one comment, and waits for a hand.
    // A red's story and a job sent by hand are never capped.
    [FromOps(1, FromOpsAttribute.Count)]
    public int? DailyCap { get; set; }

    // Added to the lane's variables for this worker's jobs.
    [MachineOwn("what it runs, and how")]
    public Dictionary<string, string> Variables { get; set; } = [];

    // Which stories it takes; unset fields keep the type's filter.
    [MachineOwn("which stories it takes")]
    public FilterOptions Filter { get; set; } = new();

    // When it may start; every condition set must hold. Unset keeps the type's.
    public WhenOptions When { get; set; } = new();

    // What happens on the board after each event of the job (WorkerTypes lists each type's events);
    // an event named here replaces the type's actions for it.
    [MachineOwn("what it writes on the board and in commits")]
    public Dictionary<string, List<ActionOptions>> On { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal WorkerOptions Copy()
    {
        var copy = (WorkerOptions)MemberwiseClone();
        copy.When = When.Copy();
        return copy;
    }
}

// Which stories a worker takes: every field set must hold. Lists of names take `a|b` for any of them;
// a label entry takes `!x` for "must not carry x".
public sealed class FilterOptions
{
    // The story's column: `Ready`, `Ready|In-Progress`, `!Closed`; `none` is a story with no column yet.
    public string? Status { get; set; }

    // Each entry must hold: `x` carries it, `!x` does not, `a|b` carries one of them. Set, it
    // replaces the type's list whole.
    public List<string>? Labels { get; set; }

    // `none`: no open PR; a keeper's over a story In-Progress also waits for no job on any harness and
    // the story quiet past PlannerOptions.OrphanGrace, and its move reads the PRs again before it is
    // written. `open`: an open PR, and the worker acts on it. `any`: either.
    public string? Pr { get; set; }

    // The open PR's state at its head, any of: ungated (no verdict of the harness's own Verify),
    // pending, red, conflict, unread (green, no reviewer's word), read (green, a reviewer's word),
    // approved (green, a clean word from a reviewer that does not merge: a hand merges it),
    // elsewhere (green in an ungated repository, whose own review reads it; unread past
    // PlannerOptions.UnreadElsewhere, a plan's note).
    public string? Checks { get; set; }

    // `0`: no sub-issues (a story). `>0`: an epic.
    public string? SubIssues { get; set; }

    // Blockers linked to it, closed ones too: `0` or `>0`.
    public string? Blockers { get; set; }

    // Every open blocker linked to it has landed (true too with none linked).
    public bool? Unblocked { get; set; }

    // An epic under way: some of it done, or a child In-Progress or past it.
    public bool? EpicStarted { get; set; }

    // An epic with every child closed.
    public bool? EpicDone { get; set; }

    // The board names the version it shipped in (on GitHub, a milestone).
    public bool? InVersion { get; set; }

    // A PR of it has merged. Read for the stories In-Progress with no open PR (the ones it decides:
    // a story left there by a job that died), false for every other.
    public bool? PrMerged { get; set; }

    // The story's title, as a regular expression.
    public string? Title { get; set; }
}

// When a worker may start: every condition set must hold; Use brings named ones (Harness:Conditions).
public sealed class WhenOptions
{
    [FromOps]
    public List<string> Use { get; set; } = [];
    [FromOps]
    public ScheduleCondition? Schedule { get; set; }
    [FromOps]
    public LoadCondition? Cpu { get; set; }
    [FromOps]
    public LoadCondition? Memory { get; set; }
    [FromOps]
    public UsageCondition? Usage { get; set; }

    // `host:port` endpoints that must answer (a test database a build needs).
    [MachineOwn("what must answer on the network")]
    public List<string> Reachable { get; set; } = [];

    public bool IsEmpty => Use.Count == 0 && Schedule is null && Cpu is null && Memory is null && Usage is null && Reachable.Count == 0;

    internal WhenOptions Copy()
    {
        return (WhenOptions)MemberwiseClone();
    }
}

// One action on the board after an event: exactly one of its fields set. Labels are one name or
// several, comma-separated (`"p1,triaged"`): a configuration value is a string.
public sealed class ActionOptions
{
    public string? MoveTo { get; set; }
    public string? AddLabel { get; set; }
    public string? RemoveLabel { get; set; }
    public string? Comment { get; set; }
    public bool? Close { get; set; }

    public int Count => new object?[] { MoveTo, AddLabel, RemoveLabel, Comment, Close }.Count(v => v is not null);

    public static IReadOnlyList<string> Names(string labels)
    {
        return labels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public override string ToString()
    {
        return MoveTo is not null ? $"MoveTo {MoveTo}"
            : AddLabel is not null ? $"AddLabel {AddLabel}"
            : RemoveLabel is not null ? $"RemoveLabel {RemoveLabel}"
            : Comment is not null ? "Comment"
            : Close is not null ? "Close"
            : "(empty)";
    }
}

// Where a check publishes its output (WorkerOptions.Publish): the branch its one commit is forced
// onto, and the checkout-relative folder the command writes.
public sealed class PublishOptions
{
    public string Branch { get; set; } = "";
    public string Path { get; set; } = "";
}
