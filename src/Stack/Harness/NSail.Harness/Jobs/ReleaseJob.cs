// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NSail.Harness.Builds;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// A product's cut, on a release branch. The day's cut opens release/{product}/{stamp} at main's
// head and runs the release worker's browser suite there (its Suite on the repository's builder, or
// its command); on green its workflow is
// pressed with that sha — the cut itself runs on the code host. With no suite, the head is cut as
// it is. A worker that names its Image, on a machine that holds the registry's token, cuts by
// itself and presses nothing: the version is computed before anything is built (ReleaseVersion), the
// suite's build carries it, and on green the product is published once at that version, its image
// built from that output and pushed, the sha tagged and the release's page published — in that
// order, so nothing is tagged whose image did not push.
// A worker that names its Packages cuts by itself on main's head with no branch: the suite's build is
// packed at the version, the NuGet packages pushed to the feed, the sha tagged and the release's page
// published with every package attached; its red ships nothing. Its Repository is the repository it
// cuts, when another than the default, whose pin it then moves by a PR (OpenPin).
// A red suite still releases the last sha the suite passed, unless the product's last tag
// already holds it, and files the red as the product's one red-suite story, born with the red labels
// in Analyze. The job then goes on with it (Mend): the red is sorted, fixed and proved on main, merged, and
// carried to the newest release branch when that one holds the commit the red was found at, cherry-picked
// so main's newer work stays out of the cut; only the tests that failed run again there, and green cuts it.
// Another job's red, whatever step that job died at, is taken the same way by the product's next one.
// A worker that names its Rehearse also runs its suite on main's head at each of its firings and
// stops at the verdict (Rehearse): green ships nothing, and red is taken as any other. A cut on a head the
// suite already found green ships it as it is.
// Its verdicts live on the commits: the day's cut tried, a rehearsal tried and the suite's word, as commit statuses.
// A worker that names no Workflow is a check: its suite (the repository's integration tests, or a
// suite of its own) runs on main's head with no branch, and its red's fix closes the story on main's
// green, with nothing to carry or cut. A worker that Needs a check cuts where the check's newest verdict
// stands green, wherever main has moved to since, and waits while there is none; a red does not wait on it:
// its branch was opened where the check stood green and takes nothing of main but the fix.
public sealed partial class ReleaseJob(WorkItem item, JobContext ctx, JobHistory? history = null) : IJob
{
    // What the seats it runs as its steps read of the machine's jobs.
    JobHistory History => history ??= new JobHistory(Path.Combine(ctx.Options.WorkRoot, "history"));

    public WorkItem Item { get; } = item;

    // What a planned cut of the round says of itself: a hand's and a red fix's say otherwise.
    public const string DaysCut = "the day's cut";

    // What a planned rehearsal says of itself (Rehearse).
    public const string Rehearsal = WorkItem.Rehearsal;

    // How many release branches of a product are kept; older ones are deleted when a new one opens.
    const int BranchesKept = 3;

    // The job's one build turn, taken at its first suite and held to the end of a red (Mend).
    BuildLease? _turn;

    // How much longer than the longest step a red's turn may be held: its steps are several jobs' worth.
    static readonly TimeSpan TurnBeyond = TimeSpan.FromHours(24);

    // The repository the worker releases (WorkerOptions.Repository), its slots and its builder.
    IRepository Repo => ctx.StepOf(Item).Worker.Repository is { } named ? ctx.Repos.Of(named) : ctx.Repo;
    Workspace Workspace => ctx.WorkspaceOf(Repo);
    IBuilder? Builder => ctx.BuilderOf(Repo);

    static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromMinutes(10) };

    // The client the packages' feed is reached through.
    internal HttpClient Feeds { get; init; } = Shared;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        try
        {
            return await Turned(slot, logPath, ct);
        }
        finally
        {
            GiveTurn();
        }
    }

    async Task Turn(CancellationToken ct)
    {
        _turn ??= await ctx.Leases.Acquire(JobContext.HolderOf(Item), Planner.Rank(Item.Tier), BuildTurn.Suite, ct, beyond: TurnBeyond);
    }

    void GiveTurn()
    {
        if (_turn is { } held) ctx.Leases.Release(held.Id);
        _turn = null;
    }

    async Task<JobOutcome> Turned(int slot, string logPath, CancellationToken ct)
    {
        var p = Item.Product!;
        var step = ctx.StepOf(Item);
        var product = step.Worker.Product ?? char.ToUpperInvariant(p[0]) + p[1..];

        // A Packages cut has no workflow to press: a machine without the token leaves the day due for one that has it.
        if (step.Worker.Packages is not null && step.Worker.Workflow is null && ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry) is { } cannot)
        {
            return new JobOutcome($"{p}'s cut is not this machine's: {cannot}", Idle: true);
        }

        var dir = await Workspace.Prepare(slot);
        await using var w = new StreamWriter(logPath, append: true) { AutoFlush = true };
        await FetchCuts(p, step, dir);
        var head = await Shell.Git(ct, dir, "rev-parse", "HEAD");
        var rehearsal = Item.Why == Rehearsal;
        if (rehearsal && step.Worker.Rehearse is { } rehearse
            && Conditions.LastFiring(rehearse, DateTimeOffset.UtcNow) is { } due
            && StatusMark.LastAt(await Repo.Statuses(ct: ct), Markers.RehearsedContext(p)) is { } rehearsed && rehearsed >= due)
        {
            return new JobOutcome($"{p}'s rehearsal of this firing was already tried — nothing to do", Idle: true);
        }
        // The plan this cut came from may be older than another harness's cut of the same round, ended
        // since: under the lock, the round's cut is read again before anything is claimed.
        // A check a release asked for answers it, whatever its round already tried.
        if (Item.Story is null && Item.Why == DaysCut && step.Worker.When.Schedule is { } schedule
            && Conditions.LastFiring(schedule, DateTimeOffset.UtcNow) is { } fired
            && await Repo.Statuses(ct: ct) is var round
            && StatusMark.LastAt(round, Markers.CutContext(p)) is { } tried && tried >= fired && !ReleaseIssues.Asked(round, p))
        {
            return new JobOutcome($"{p}'s cut of this round was already tried — nothing to do", Idle: true);
        }
        if (ByIssue && await ReadAsked(p, dir, Item.Story!.Value, ct) is { } unasked) return unasked;
        // A red taken on from another job may be a release issue's: the cut that ends it is that release.
        if (Item.Story is { } hung && !ByIssue && await Rejoin(p, hung, dir, ct) is { } elsewhere) return elsewhere;
        if (_asked is not { Version: not null } && ctx.Options.Board.ReleaseLabel is { Length: > 0 }) _unasked = await Unasked(p, product, dir);
        // What the cut needs is read before anything is claimed or marked: a cut that only waited
        // leaves the day due.
        string? at = null;
        // A rehearsal ships nothing, and a red's carry goes to a branch opened where the check stood green: neither asks it.
        // Nor does a fix: main's verdict says nothing of its line's branch, and the check's suite runs there, in its cut.
        if (step.Worker.Needs is { } needs && !rehearsal && (Item.Story is null || ByIssue) && !Fix)
        {
            var check = needs.ToLowerInvariant();
            var statuses = await Repo.Statuses(ct: ct);
            var said = StatusMark.Newest(statuses, Markers.SuiteContext(check));
            if (_asked is { } release && await AskCheck(release, needs, said, statuses, head, dir, p, ct) is { } asks) return asks;
            if (said is not { Ok: true })
            {
                return new JobOutcome($"{needs}'s suite {(said is null ? "has no verdict yet" : $"is red at {said.Sha[..8]}")} — {p}'s cut waits for its green", Idle: true);
            }
            at = said.Sha;
        }
        if (_asked is { } opens && await Behind(opens, p, step.Worker.Needs, at ?? head, head, dir, ct) is { } behind) return behind;
        if (_asked is { Version: not null } named && !Fix && await AlreadyOut(named, p, step, at ?? head, head, dir, ct) is { } already) return already;
        // The claim keeps the fleet's other harnesses off the cut while this one works, renewed while
        // the job lives (a wait for a build turn has no bound); the cut mark, written once the cut
        // reached a verdict, keeps the day. A cut that threw lets go of the claim and leaves the day
        // due; one whose harness died is due again when its claim lapses.
        var held = Markers.HeldContext(p);
        await Repo.SetStatus(head, held, "failure", $"cut running on {ctx.Options.Machine}", ct);
        using var beating = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var beat = Beat(head, held, beating.Token);
        JobOutcome outcome;
        try
        {
            outcome = ByIssue ? await Cut(p, product, step, dir, at ?? head, slot, w, logPath, ct)
                : Item.Story is { } left ? await Mend(p, product, left, step, slot, w, logPath, null, ct)
                : rehearsal ? await Rehearse(p, product, step, dir, head, slot, w, logPath, ct)
                : await Cut(p, product, step, dir, at ?? head, slot, w, logPath, ct);
            if (_red is { } mended) await Mirror(mended, ct);
        }
        catch
        {
            await EndBeat(beat, beating);
            // A cut that lost its lock leaves the claim to the harness that holds the cut now.
            if (!ctx.Lost(Item)) await Repo.SetStatus(head, held, "success", $"cut let go on {ctx.Options.Machine}", CancellationToken.None);
            throw;
        }
        await EndBeat(beat, beating);
        // A rehearsal leaves the day's cut due, and so does a red's fix that cut nothing.
        if (rehearsal) await Repo.SetStatus(head, Markers.RehearsedContext(p), "success", $"rehearsal tried on {ctx.Options.Machine}", ct);
        else if (Item.Story is null || _cut) await Repo.SetStatus(head, Markers.CutContext(p), "success", $"cut tried on {ctx.Options.Machine}", ct);
        await Repo.SetStatus(head, held, "success", $"cut let go on {ctx.Options.Machine}", ct);
        return outcome;
    }

    async Task Beat(string head, string held, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Markers.ClaimBeat);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await Repo.SetStatus(head, held, "failure", $"cut running on {ctx.Options.Machine}", ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // A missed beat is covered by the lapse's slack.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    static async Task EndBeat(Task beat, CancellationTokenSource beating)
    {
        await beating.CancelAsync();
        await beat;
    }

    async Task<JobOutcome> Cut(string p, string product, JobStep step, string dir, string head, int slot, StreamWriter w, string logPath, CancellationToken ct)
    {
        // A fix is cut at the tip of its line's branch, whatever the default branch holds.
        if (Fix)
        {
            var line = await LineAt(ctx.Options, product, _asked!.Version!, dir, ct) ?? throw new InvalidOperationException($"{p} has no branch for the line of {_asked.Version}, and no tag to make it at");
            (_line, head, _lineThere) = line;
            if (_lineThere) ctx.Repos.Lines();
            if (await Astray(_asked, head, dir, ct) is { } astray) return await Refused(_asked, astray, await ctx.Board.Comments(_asked.Issue.Number, ct), await Repo.Login(ct));
            // A line's tip that still carries its earlier version holds nothing to publish: said now, not once its press brought nothing out.
            if (await AlreadyOut(_asked, p, step, head, head, dir, ct) is { } already) return already;
        }
        var marks = await Repo.Statuses(ct: ct);
        // The last release is the newest one published: a tag whose cut died before publishing holds
        // nothing that reached anyone, and read as released it would skip every later cut.
        var last = await LastRelease(p, step.Worker.TagPrefixOf(p), dir, head, ct);
        await w.WriteLineAsync($"== release {p} at {head[..8]} (last tag {last ?? "none"}) on {ctx.Options.Machine} slot {slot}");

        // A check presses nothing: no branch carries its fix, no paths make it worth running.
        var check = step.Worker.Workflow is null && !step.Worker.Ships;
        if ((step.Worker.Needs is not null || Fix) && await Shell.Git(ct, dir, "rev-parse", "HEAD") != head)
        {
            await Shell.Git(ct, dir, "checkout", "-q", "--detach", head);
            await w.WriteLineAsync(Fix ? $"cutting at {head[..8]}, the tip of {_line}" : $"cutting at {head[..8]}, where {step.Worker.Needs}'s suite is green: main has moved on");
        }

        if (!check)
        {
            var pathsFile = step.Worker.Paths ?? throw new InvalidOperationException($"release {p} names no Paths");
            if (!File.Exists(Path.Combine(dir, pathsFile))) return new JobOutcome($"no {pathsFile}", Idle: true);
            // A release issue that names its version is cut whatever reached the product since the last one.
            if (last is not null && _asked is not { Version: not null })
            {
                var news = await Shell.Git(ct, dir, ["log", "--format=%h", $"{last}..HEAD", "--", .. await Paths(dir, step, ct)]);
                if (news.Trim().Length == 0) return _asked is { } preview ? await NothingNew(preview, p, product, last, ct) : new JobOutcome($"nothing new for {p} since {last}", Idle: true);
            }
        }

        var unpublished = ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry);
        string? version = null;
        if (!check && _unasked is null)
        {
            (version, var numberless) = await VersionOf(p, dir, step, w, ct);
            if (numberless is not null)
            {
                return _asked is { } unnumbered ? await Refused(unnumbered, numberless, await ctx.Board.Comments(unnumbered.Issue.Number, ct), await Repo.Login(ct)) : new JobOutcome(numberless, Idle: true);
            }
        }
        await Started(head, dir, ct);

        var judged = false;
        // A fix's suite is run whole at each cut: a verdict of main's on the commit its line stands at is not the line's.
        var stood = HasSuite(step) && !Fix ? StatusMark.Newest(marks, Markers.SuiteContext(p)) : null;
        // A packages cut packs the build in this checkout: a green verdict from an earlier round does not
        // say this slot holds that build, so the suite runs again before anything is packed.
        if (stood is { } ran && ran.Sha == head && (!ran.Ok || step.Worker.Packages is null))
        {
            if (!ran.Ok) return new JobOutcome($"the suite is already red at {head[..8]} — waits for a new head", Idle: true);
            judged = true;
            // A check's green is said again at each firing: the cuts that need it read a verdict of the day.
            if (check) await Repo.SetStatus(head, Markers.SuiteContext(p), "success", $"{product}'s suite still green on {ctx.Options.Machine}", ct);
        }
        else if (HasSuite(step))
        {
            // A fix opens no day's branch: its line's is where it is cut. Its verdict is the line's, and no mark of main's.
            var where = Fix ? $"`{_line}`'s tip" : check || step.Worker.Packages is not null ? "main's head" : $"main's head, on `{await OpenBranch(p, dir, w, ct)}`";
            var result = await Suite(product, null, dir, step, w, ct, version, keep: !Fix);
            var why = result.ExitCode == 0 ? "green" : result.TimedOut ? $"passed {step.Minutes} min" : "red";
            if (Fix && result.ExitCode != 0) return await RedOnLine(product, product, head, why, result, logPath, dir, ct);
            // The red's story before its mark: a job that dies between the two leaves a head with no verdict, whose
            // suite the next job runs and reports again — never a red mark no story answers for.
            int? reported = result.ExitCode != 0 ? await ReportRed(product, head, where, why, result.Output, logPath, dir: dir, timedOut: result.TimedOut) : null;
            // The issue names its red before anything else is written: the job that takes the red on finds its release by that word.
            if (reported is { } hung) await Hang(hung, head, ct);
            if (!Fix) await Repo.SetStatus(head, Markers.SuiteContext(p), result.ExitCode == 0 ? "success" : "failure", $"{product}'s suite {why} on {ctx.Options.Machine}", ct);
            if (reported is { } red)
            {
                var said = $"suite {why} at {head[..8]}";
                // A cut no workflow takes up has no last green to send: what it ships next is a green head.
                // Nor has a release issue's: what it publishes is its scope, on a green head.
                if (!check && step.Worker.Workflow is not null && _asked is null && _unasked is null) said = (await CutLastGreen(p, dir, last, StatusMark.Newest(marks, Markers.SuiteContext(p), ok: true)?.Sha, said, ct)).Summary;
                return await Mend(p, product, red, step, slot, w, logPath, said, ct);
            }
            if (check && step.Worker.Publish is { } publish && await PublishOutput(publish, dir, head, w, ct) is { } notPublished)
            {
                await Unpublished("its output", notPublished);
                return new JobOutcome($"suite green at {head[..8]}, its output not published: {notPublished}", Failed: true);
            }
        }

        if (Fix && step.Worker.Needs is { } on && await CheckOnLine(product, on, head, dir, version, w, logPath, ct) is { } held) return held;
        // The line's branch is made only now, with nothing left that refuses the fix: a product that has one
        // publishes by its release issues alone from then on.
        if (Fix && !_lineThere)
        {
            await OpenLine(Workspace, _line!, head, dir, ct);
            ctx.Repos.Lines();
        }
        if (check)
        {
            // A head already found green has nothing new to say: a red story it still cannot close
            // (its PR open, no merge the head holds) is left alone for a while, not run in a loop.
            var open = await CloseFixedRed(product, head, dir, null, ct);
            return new JobOutcome($"suite green at {head[..8]}{(judged ? " already" : "")}{(open is { } n ? $"; could not close #{n}" : "")}", Idle: judged && open is null, Failed: open is not null);
        }
        if (_unasked is not null)
        {
            await w.WriteLineAsync(_unasked);
            return new JobOutcome($"suite green at {head[..8]} — {_unasked}");
        }
        if (await Overtaken(head, dir, ct) is { } overtaken) return overtaken;
        if (version is not null) return await Publish(p, product, version, head, dir, step, w, $"suite green at {head[..8]}", ct);
        if (step.Worker.Workflow is null) return new JobOutcome($"suite green at {head[..8]} — this machine cannot ship it and no workflow does: {unpublished}", Failed: true);
        await w.WriteLineAsync($"{Item.Workflow} cuts it, not this machine: {unpublished}");
        await Press(head, ct);
        return new JobOutcome($"suite green at {head[..8]} — {Item.Workflow} dispatched");
    }

    // The check a product's cut needs, run on the tip of the line a fix is cut from: its verdict on main says
    // nothing of that branch. Null on green.
    async Task<JobOutcome?> CheckOnLine(string product, string needs, string head, string dir, string? version, TextWriter w, string logPath, CancellationToken ct)
    {
        var release = _asked!;
        var check = ctx.Options.Workers.FirstOrDefault(c => string.Equals(c.Value.Type, "Release", StringComparison.OrdinalIgnoreCase) && string.Equals(c.Value.Product, needs, StringComparison.OrdinalIgnoreCase));
        if (check.Value is null)
        {
            return await Refused(release, $"its cut needs {needs}'s suite on `{_line}`, and no worker of this machine's configuration runs that suite", await ctx.Board.Comments(release.Issue.Number, ct), await Repo.Login(ct));
        }
        var step = ctx.StepOf(Item with { Worker = check.Key });
        await w.WriteLineAsync($"{needs}'s suite at {head[..8]}, the tip of {_line}");
        var result = await Suite(check.Value.Product!, null, dir, step, w, ct, version, keep: false);
        if (result.ExitCode == 0) return null;
        return await RedOnLine(product, check.Value.Product!, head, result.TimedOut ? $"passed {step.Minutes} min" : "red", result, logPath, dir, ct);
    }

    // A fix's cut that went red on its line: the red is a story of the release (LineRed), and nothing is cut.
    async Task<JobOutcome> RedOnLine(string product, string suite, string head, string why, ShellResult result, string logPath, string dir, CancellationToken ct)
    {
        var release = _asked!;
        var (red, stands) = await LineRed(release, product, suite, head, _line!, why, result, logPath, dir, ct);
        if (stands)
        {
            return await Refused(release, $"{suite}'s suite is red again at `{head[..8]}`, the tip of `{_line}`: #{red}, filed for that red, is resolved and nothing moved the branch", await ctx.Board.Comments(release.Issue.Number, ct), await Repo.Login(ct));
        }
        return new JobOutcome($"{suite}'s suite {why} at {head[..8]}, the tip of {_line}: #{red} fixes it there, and release #{release.Issue.Number} waits for it");
    }

    // A rehearsal: the suite on main's head as the cut would run it, stopping at the verdict — no branch,
    // version, image, tag, page, dispatch or cut mark. A head the suite already judged is not run again,
    // nor one where nothing under the product's Paths changed since the suite's newest verdict.
    async Task<JobOutcome> Rehearse(string p, string product, JobStep step, string dir, string head, int slot, StreamWriter w, string logPath, CancellationToken ct)
    {
        await w.WriteLineAsync($"== rehearsal {p} at {head[..8]} on {ctx.Options.Machine}");
        var said = StatusMark.Newest(await Repo.Statuses(ct: ct), Markers.SuiteContext(p));
        if (said is { } judged && judged.Sha == head) return new JobOutcome($"the suite already went {(judged.Ok ? "green" : "red")} at {head[..8]}", Idle: true);
        if (said is { } since && !await ChangedSince(since.Sha, dir, step, ct))
        {
            return new JobOutcome($"nothing under {step.Worker.Paths} changed since the suite's verdict at {since.Sha[..8]}", Idle: true);
        }
        var result = await Suite(product, null, dir, step, w, ct);
        var why = result.ExitCode == 0 ? "green" : result.TimedOut ? $"passed {step.Minutes} min" : "red";
        // The red's story before its mark, as in a cut.
        int? reported = result.ExitCode != 0 ? await ReportRed(product, head, "main's head, rehearsed", why, result.Output, logPath, dir: dir, timedOut: result.TimedOut) : null;
        await Repo.SetStatus(head, Markers.SuiteContext(p), result.ExitCode == 0 ? "success" : "failure", $"{product}'s suite {why} on main, rehearsed on {ctx.Options.Machine}", ct);
        if (reported is not { } red) return new JobOutcome($"rehearsal: suite green at {head[..8]}");
        return await Mend(p, product, red, step, slot, w, logPath, $"rehearsal: suite {why} at {head[..8]}", ct);
    }

    // Whether a commit since `sha` up to the checkout's head reaches the product; one the checkout does
    // not hold says nothing, and counts as changed.
    static async Task<bool> ChangedSince(string sha, string dir, JobStep step, CancellationToken ct)
    {
        var log = await Shell.Run("git", ["log", "--format=%h", $"{sha}..HEAD", "--", .. await Paths(dir, step, ct)], dir, new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(1), ct: ct, stdoutOnly: true);
        return log.ExitCode != 0 || log.Output.Trim().Length > 0;
    }

    internal const string NoMatch = "No test matches the given testcase filter";

    // The paths whose commits reach the product, from the worker's Paths file in the checkout; with
    // no file there, none, and every commit reaches it.
    static async Task<IReadOnlyList<string>> Paths(string dir, JobStep step, CancellationToken ct)
    {
        var file = Path.Combine(dir, step.Worker.Paths ?? "");
        if (!File.Exists(file)) return [];
        return (await File.ReadAllLinesAsync(file, ct)).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
    }

    // The version of a cut at the checkout's head, from the product's tags as the remote holds them
    // and the commits that reach the product since the newest one.
    internal async Task<string> NextVersion(string p, string dir, JobStep step, TextWriter w, CancellationToken ct)
    {
        return (await Numbered(p, dir, step, w, false, ct))!;
    }

    // The number an automatic cut was kept to under the version an open milestone asks for: the workflow that
    // publishes the cut is told, since on its own it would number it past that version.
    string? _under;

    // The version this machine publishes the cut as — the one its release issue names, else the next
    // automatic one — or none where the workflow publishes it. `Numberless`: why no automatic number is free.
    async Task<(string? Version, string? Numberless)> VersionOf(string p, string dir, JobStep step, TextWriter w, CancellationToken ct)
    {
        var ships = ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry) is null;
        if (_asked?.Version is { } named) return (ships ? named : null, null);
        // A workflow numbers its own cut: this machine reads the number only where a release issue may ask for one.
        if (!ships && ctx.Options.Board.ReleaseLabel is not { Length: > 0 }) return (null, null);
        if (await Numbered(p, dir, step, w, true, ct) is not { } next) return (null, _numberless);
        return (ships ? next : null, null);
    }

    string? _numberless;

    // `under`: the number stays under the lowest version an open milestone of the product asks for
    // (LowestAsked) — an automatic cut never takes that version nor passes it. Null: none is free under it.
    async Task<string?> Numbered(string p, string dir, JobStep step, TextWriter w, bool under, CancellationToken ct)
    {
        const StringSplitOptions lines = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        var prefix = step.Worker.TagPrefixOf(p);
        var tags = (await Shell.GitOut(ct, dir, "tag", "--list", $"{prefix}v*")).Split('\n', lines);
        var newest = ReleaseVersion.Last(prefix, tags);
        IReadOnlyList<string> subjects = newest is null ? []
            : (await Shell.GitOut(ct, dir, ["log", "--format=%s", $"{newest}..HEAD", "--", .. await Paths(dir, step, ct)])).Split('\n', lines);
        var patches = step.Worker.Packages is not null;
        var version = await ReleaseVersion.Next(prefix, tags, subjects, ctx.Names.Key, tag => ctx.Board.HasVersion(tag, ct), patches);
        var kept = "";
        if (under && await LowestAsked(p, step, prefix, newest, ct) is { } asked && ReleaseVersion.Compare(version, asked.Version) >= 0)
        {
            if (await ReleaseVersion.NextUnder(prefix, tags, subjects, ctx.Names.Key, tag => ctx.Board.HasVersion(tag, ct), asked.Version, patches) is not { } free)
            {
                _numberless = $"{asked.By} asks for {p} {asked.Version}, the next number after {newest ?? "no tag"}: no automatic cut of {p} is numbered until it publishes";
                await w.WriteLineAsync(_numberless);
                return null;
            }
            _under = version = free;
            kept = $", kept under {asked.Version}, which {asked.By} asks for";
        }
        await w.WriteLineAsync($"version {version} ({ReleaseVersion.TagOf(prefix, version)}): after {newest ?? "no tag"}, {subjects.Count} commit(s) reaching {p} since{kept}");
        return version;
    }

    // The lowest version an open milestone of the product asks for past its newest tag — one whose release
    // issue published aside, and this job's own — with who asks: its release issue, or the milestone while
    // none is filed.
    async Task<(string By, string Version)?> LowestAsked(string p, JobStep step, string prefix, string? newest, CancellationToken ct)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 } label || step.Worker.Repository is not null) return null;
        var last = newest is null ? null : ReleaseVersion.Read(newest[$"{prefix}v".Length..]);
        (string By, string Version)? lowest = null;
        var stories = await ctx.Board.Stories(ct);
        var open = stories.Where(i => i.Has(label) && i.Number != _asked?.Issue.Number).ToList();
        var published = await ReleaseBrief.PublishedOf(ctx, open, ct);
        foreach (var milestone in (await ctx.Board.Milestones(ct)).Concat(stories.Select(i => i.Milestone).OfType<Board.Milestone>().Where(m => m.Open)).DistinctBy(m => m.Number))
        {
            if (milestone.Number == _asked?.Issue.Milestone?.Number) continue;
            if (ReleaseVersion.Titled(prefix, milestone.Title) is not { } version || last is not null && ReleaseVersion.Compare(version, last) <= 0) continue;
            var release = open.Where(i => i.Milestone?.Number == milestone.Number).MinBy(i => i.Number);
            if (release is not null && published.Contains(release.Number)) continue;
            if (lowest is null || ReleaseVersion.Compare(version, lowest.Value.Version) < 0) lowest = (release is null ? $"the milestone `{milestone.Title}`" : $"release #{release.Number}", version);
        }
        return lowest;
    }

    // The cut, on this machine: the product published once at the version, each image built and
    // pushed, then the tag and the release's page. The first step that fails ends it and fails the
    // cut, naming the step.
    async Task<JobOutcome> Publish(string p, string product, string version, string sha, string dir, JobStep step, TextWriter w, string summary, CancellationToken ct)
    {
        var tag = ReleaseVersion.TagOf(step.Worker.TagPrefixOf(p), version);
        // A cut of the issue that stopped after its tag left it on this commit: nothing is shipped twice.
        if (_asked is { } release && await Standing(release.Prefix, release.Tag, sha, dir, ct) is { } stood)
        {
            await w.WriteLineAsync($"{stood} already stands on {sha[..8]}: its page and the issue's word are done");
            return await Finish(release, stood, sha, dir, ct);
        }
        if (await Ship(p, product, version, tag, sha, dir, step, w, ct) is { } failed)
        {
            await w.WriteLineAsync($"{tag} not published: {failed}");
            await Unpublished(tag, failed);
            return new JobOutcome($"{summary} — {tag} not published: {failed}", Failed: true);
        }
        await Published(tag, sha, dir, ct);
        return new JobOutcome($"{summary} — {tag} published");
    }

    // A red's cut green on its tests whose publication failed is said on the red, which wears `hand`:
    // its cut is not planned again until a hand lifts it (SnapshotReader.ReadRedFixes). The day's cut has no red.
    // A release issue's is said on the issue, which waits for a hand the same way.
    async Task Unpublished(string what, string step)
    {
        if (_asked is { } release)
        {
            await ctx.Board.Comment(release.Issue.Number, $"{HarnessTexts.Fill(ctx.Texts.ReleaseUnpublished, ("what", what), ("step", step))} {ctx.Texts.Signature}");
            await ctx.Board.AddLabels(release.Issue.Number, Labels.Hand);
        }
        if (_red is not { } red) return;
        await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.CutUnpublished, ("what", what), ("step", step))} {ctx.Texts.Signature}");
        await ctx.Board.AddLabels(red, Labels.Hand);
    }

    // Null when everything shipped; else what failed.
    async Task<string?> Ship(string p, string product, string version, string tag, string sha, string dir, JobStep step, TextWriter w, CancellationToken ct)
    {
        if (step.Worker.Packages is { } packages) return await ShipPackages(p, packages, version, tag, sha, dir, step, w, ct);
        var image = step.Worker.Image!;
        var until = DateTimeOffset.UtcNow.AddMinutes(step.Minutes);
        var project = image.Project!.Replace("{Product}", product, StringComparison.Ordinal);
        var root = Path.Combine(ctx.Options.WorkRoot, "publish");
        var output = Path.Combine(root, p);
        // The product's image is built from what was published; the others from the checkout, at the cut's sha.
        var builds = new List<(ImageBuildOptions Image, string Reference, string Context)> { (image, ReleaseImages.Reference(image.Name!, p, version), output) };
        builds.AddRange(image.Also.Select(a => (a, ReleaseImages.Reference(a.Name!, p, version), dir)));

        var secrets = new Dictionary<ImageBuildOptions, Dictionary<string, string>>();
        foreach (var (build, reference, _) in builds)
        {
            secrets[build] = new Dictionary<string, string> { ["DOCKER_BUILDKIT"] = "1" };
            foreach (var (id, value) in build.Secrets)
            {
                if (await ctx.Resolve(value, ct) is not { Length: > 0 } secret) return $"the secret {id} of {reference} resolves to nothing";
                secrets[build][id] = secret;
            }
        }

        await Turn(ct);
        try
        {
            var env = await ctx.LaneEnv(until, Item, step, ct, runsCode: true);
            env["HARNESS_LEASE_HELD"] = "1";
            await ctx.Remove(output, ct);
            Directory.CreateDirectory(root);
            var published = await Builder!.Publish(dir, project, version, output, env, Left(until), w, ct, ctx.Options.RunCodeAs);
            if (published.ExitCode != 0) return $"publishing {project} {(published.TimedOut ? "ran out of time" : $"exited {published.ExitCode}")}";
            foreach (var (build, reference, context) in builds)
            {
                var args = ReleaseImages.Build(build, Path.Combine(dir, build.Dockerfile!), reference, context, version, Path.GetFileNameWithoutExtension(project));
                if (await Docker($"the build of {reference}", args, dir, secrets[build], until, w, ct) is { } failed) return failed;
            }
        }
        finally
        {
            if (!_mending) GiveTurn();
        }

        // The login lives in a folder of this cut's own, gone when it ends: the token stays in no
        // configuration another process of this account reads.
        var config = Path.Combine(root, $"{p}.docker");
        await Shell.Remove(config, null, ct);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(config);
        else Directory.CreateDirectory(config, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var registry = ctx.Options.Registry;
            var account = new Dictionary<string, string> { ["DOCKER_CONFIG"] = config };
            string token;
            try
            {
                token = (await File.ReadAllTextAsync(registry.TokenFile!, ct)).Trim();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return $"the registry token at {registry.TokenFile} cannot be read";
            }
            if (token.Length == 0) return $"the registry token at {registry.TokenFile} is empty";
            if (await Docker($"the login to {registry.Host}", ReleaseImages.Login(registry), dir, account, until, w, ct, token) is { } refused) return refused;
            foreach (var (_, reference, _) in builds)
            {
                if (await Docker($"the push of {reference}", ReleaseImages.Push(reference), dir, account, until, w, ct) is { } failed) return failed;
            }
        }
        finally
        {
            await Shell.Remove(config, null, CancellationToken.None);
        }

        if (await Tagged(dir, Workspace.Guard, Workspace.Url, tag, sha, ctx.Options.CommitName, ctx.Options.CommitEmail, w, ct) is { } untagged) return untagged;
        try
        {
            await Repo.CreateRelease(tag, ct, Fix ? _before : null, await Highest(tag, version, dir, ct));
        }
        catch (ProviderException e)
        {
            return $"its images are pushed and the sha tagged, but the release's page was not published: {e.Message}";
        }
        await w.WriteLineAsync($"published {tag} at {sha[..8]}: {string.Join(", ", builds.Select(b => b.Reference))}");
        return null;
    }

    // Whether the tag, as the checkout holds it, is the product's highest version. The code host shows one release
    // of the repository as its latest: a fix of an older line published after a later version is not it.
    static async Task<bool> Highest(string tag, string version, string dir, CancellationToken ct)
    {
        // The tag is its prefix, `v` and the version (ReleaseVersion.TagOf).
        var prefix = tag[..^(version.Length + 1)];
        var tags = (await Shell.GitOut(ct, dir, "tag", "--list", $"{prefix}v*")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return ReleaseVersion.Last(prefix, [.. tags, tag]) == tag;
    }

    // The packages' cut: packed from the build the suite ran (the npm workspaces at the version too),
    // pushed to the feed, then the tag, the release's page with every package attached, and the PR
    // that moves the default repository's pin. Null when everything shipped; else what failed.
    async Task<string?> ShipPackages(string p, PackagesOptions packages, string version, string tag, string sha, string dir, JobStep step, TextWriter w, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow.AddMinutes(step.Minutes);
        var output = Path.Combine(ctx.Options.WorkRoot, "publish", p);
        var npm = Path.Combine(output, "npm");
        await Turn(ct);
        try
        {
            var env = await ctx.LaneEnv(until, Item, step, ct, runsCode: true);
            env["HARNESS_LEASE_HELD"] = "1";
            await ctx.Remove(output, ct);
            Directory.CreateDirectory(npm);
            var packed = await Builder!.Pack(dir, packages.Pack!, version, output, env, Left(until), w, ct, ctx.Options.RunCodeAs);
            if (packed.ExitCode != 0) return $"packing {packages.Pack} {(packed.TimedOut ? "ran out of time" : $"exited {packed.ExitCode}")}";
            if (packages.Npm.Count > 0 && Versioned(dir, packages.Npm, version) is { } unversioned) return unversioned;
            foreach (var args in NpmPack(packages.Npm, npm))
            {
                if (Left(until) == TimeSpan.Zero) return "npm had no time left";
                await w.WriteLineAsync($"> npm {string.Join(' ', args)}");
                var r = await Shell.Run("npm", args, dir, env, Left(until), w, ct: ct, lowPriority: true, runAs: ctx.Options.RunCodeAs);
                if (r.ExitCode != 0) return $"npm {args[0]} {(r.TimedOut ? "ran out of time" : $"exited {r.ExitCode}")}";
            }
        }
        finally
        {
            if (!_mending) GiveTurn();
        }
        return await Deliver(packages, output, version, tag, sha, dir, w, ct);
    }

    // The packed output delivered: the .nupkg files pushed to the feed, the sha tagged, the release's
    // page published with every package attached (the npm tarballs from output's npm folder), then the
    // pin's PR. Null when everything shipped; else what failed.
    internal async Task<string?> Deliver(PackagesOptions packages, string output, string version, string tag, string sha, string dir, TextWriter w, CancellationToken ct)
    {
        var npm = Path.Combine(output, "npm");
        var nupkgs = Directory.EnumerateFiles(output, "*.nupkg").Order(StringComparer.Ordinal).ToList();
        var symbols = Directory.EnumerateFiles(output, "*.snupkg").Order(StringComparer.Ordinal).ToList();
        if (nupkgs.Count == 0) return $"packing {packages.Pack} made no package";
        var registry = ctx.Options.Registry;
        string token;
        try
        {
            token = (await File.ReadAllTextAsync(registry.TokenFile!, ct)).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"the registry token at {registry.TokenFile} cannot be read";
        }
        if (token.Length == 0) return $"the registry token at {registry.TokenFile} is empty";
        var feed = new NuGetFeed(Feeds, packages.Feed!, registry.User ?? "", token);
        foreach (var nupkg in nupkgs)
        {
            if (await feed.Push(nupkg, ct) is { } refused) return refused;
        }
        await w.WriteLineAsync($"pushed {nupkgs.Count} package(s) to {packages.Feed}");

        if (await Tagged(dir, Workspace.Guard, Workspace.Url, tag, sha, ctx.Options.CommitName, ctx.Options.CommitEmail, w, ct) is { } untagged) return untagged;
        var attached = nupkgs.Concat(symbols).Concat((Directory.Exists(npm) ? Directory.EnumerateFiles(npm, "*.tgz") : []).Order(StringComparer.Ordinal)).ToList();
        try
        {
            await Repo.PublishRelease(tag, attached, ct, await Highest(tag, version, dir, ct));
        }
        catch (ProviderException e)
        {
            return $"its packages are pushed and the sha tagged, but the release's page was not published: {e.Message}";
        }
        await w.WriteLineAsync($"published {tag} at {sha[..8]}: {attached.Count} file(s) on its page");
        return await OpenPin(version, sha, dir, w, ct);
    }

    // The npm commands that pack the workspaces, in order: each one built, then all packed into the folder.
    internal static IReadOnlyList<string[]> NpmPack(IReadOnlyList<string> workspaces, string into)
    {
        if (workspaces.Count == 0) return [];
        var commands = workspaces.Select(s => new[] { "run", "build", $"--workspace={s}" }).ToList();
        commands.Add(["pack", .. workspaces.Select(s => $"--workspace={s}"), "--pack-destination", into]);
        return commands;
    }

    // Each workspace's package.json at the version, and every dependency one declares on another of
    // them moved to it; the checkout is the cut's own, so nothing here is a change. Null when written.
    internal static string? Versioned(string dir, IReadOnlyList<string> workspaces, string version)
    {
        var files = workspaces.Select(s => Path.Combine(dir, s, "package.json")).ToList();
        if (files.FirstOrDefault(f => !File.Exists(f)) is { } missing) return $"no npm package at {Path.GetRelativePath(dir, missing)}";
        var packages = files.Select(f => (File: f, Json: JsonNode.Parse(File.ReadAllText(f))!.AsObject())).ToList();
        var names = packages.Select(p => p.Json["name"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var (file, json) in packages)
        {
            json["version"] = version;
            foreach (var section in new[] { "dependencies", "peerDependencies", "devDependencies" })
            {
                if (json[section] is not JsonObject deps) continue;
                foreach (var name in deps.Select(d => d.Key).Where(names.Contains).ToList()) deps[name] = version;
            }
            File.WriteAllText(file, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        return null;
    }

    // The PR that moves the default repository's pin to this release (RepositoryOptions.Pin with a
    // Branch), opened once; an older one still open is closed in its favour. A pin already at or past
    // the version opens nothing. Its body names the story the released commit's subject names, the
    // one PinBumps sends a red pin's adaptation from. Null when it is open or nothing was due; else what failed.
    async Task<string?> OpenPin(string version, string sha, string dir, TextWriter w, CancellationToken ct)
    {
        if (ctx.Repos.IsDefault(Repo.Name) || ctx.Repos.OptionsOf(Repo).Pin is not { Branch: { } head } pin) return null;
        var home = ctx.Repo;
        var reference = pin.Ref.Replace("{version}", version, StringComparison.Ordinal);
        try
        {
            if (await home.FileAt(pin.File, home.DefaultBranch, ct) is not { } text) return $"the pin's file {pin.File} is not on {home.DefaultBranch}";
            if (Regex.Match(text, pin.Pattern) is not { Success: true } m) return $"{pin.File} holds no pin matching {pin.Pattern}";
            var at = m.Groups[1].Value;
            if (PinBumps.AtOrPast(at, version))
            {
                await w.WriteLineAsync($"the pin stands at {at}: no PR for {version}");
                return null;
            }
            var branch = head.Replace("{version}", version, StringComparison.Ordinal);
            var name = ctx.Repos.OptionsOf(Repo).BranchPrefix;
            var moved = text[..m.Groups[1].Index] + version + text[(m.Groups[1].Index + m.Groups[1].Length)..];
            await home.Commit(branch, pin.File, moved, $"{name}: {reference}", ct);
            var body = HarnessTexts.Fill(ctx.Texts.PinPr, ("repo", Repo.Name), ("ref", reference), ("from", at), ("version", version));
            var subject = await Shell.Run("git", ["log", "-1", "--format=%s", sha], dir, new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(1), ct: ct, stdoutOnly: true);
            if (subject.ExitCode == 0 && PinBumps.StoryOf(subject.Output, ctx.Names.Key) is { } story)
            {
                body += "\n\n" + HarnessTexts.Fill(ctx.Texts.PinStory, ("story", $"{ctx.Names.Key}#{story}"));
            }
            var pr = await home.CreatePr(branch, $"{name}: {reference}", $"{body}\n\n{ctx.Texts.Signature}", ct);
            await w.WriteLineAsync($"opened PR #{pr}: the pin from {at} to {version}");
            foreach (var older in await home.OpenPrs(ct))
            {
                if (older.Number == pr || ctx.Repos.BumpOf(older.Head) is not { } bump || bump.Repository != Repo.Name || PinBumps.AtOrPast(bump.Version, version)) continue;
                await home.ClosePr(older.Number, $"{HarnessTexts.Fill(ctx.Texts.PinSuperseded, ("ref", reference), ("pr", pr.ToString(CultureInfo.InvariantCulture)))} {ctx.Texts.Signature}", ct);
            }
            return null;
        }
        catch (ProviderException e)
        {
            return $"{version} is published, but the PR that moves the pin was not opened: {e.Message}";
        }
    }

    static TimeSpan Left(DateTimeOffset until)
    {
        var left = until - DateTimeOffset.UtcNow;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    // One docker command as the harness's own account, its output in the job's log. Null when it
    // exited zero; else what failed.
    static async Task<string?> Docker(string what, string[] args, string dir, IDictionary<string, string> env, DateTimeOffset until, TextWriter w, CancellationToken ct, string? stdin = null)
    {
        if (Left(until) == TimeSpan.Zero) return $"{what} had no time left";
        await w.WriteLineAsync($"> {ReleaseImages.Docker} {string.Join(' ', args)}");
        try
        {
            var r = await Shell.Run(ReleaseImages.Docker, args, dir, env, Left(until), w, stdin, ct, lowPriority: true);
            return r.ExitCode == 0 ? null : $"{what} {(r.TimedOut ? "ran out of time" : $"exited {r.ExitCode}")}";
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return $"{what} could not start {ReleaseImages.Docker}: {e.Message}";
        }
    }

    // The annotated tag at the sha, on the remote. One already there on the same sha stands; on
    // another, the cut fails: a tag never moves. Null when the remote holds it at the sha.
    internal static async Task<string?> Tagged(string dir, string[] guard, string url, string tag, string sha, string name, string email, TextWriter w, CancellationToken ct)
    {
        var env = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" };
        var listed = await Shell.Run("git", ReleaseImages.RemoteTag(guard, url, tag), dir, env, TimeSpan.FromMinutes(10), ct: ct, stdoutOnly: true);
        if (listed.ExitCode != 0) return $"the remote's {tag} could not be read: {listed.Error.Trim()}";
        if (ReleaseImages.TaggedAt(listed.Output, tag) is { } at)
        {
            if (at != sha) return $"{tag} already stands on {at[..Math.Min(8, at.Length)]}, not on {sha[..8]}";
            await w.WriteLineAsync($"{tag} already stands on {sha[..8]}");
            return null;
        }
        var made = await Shell.Run("git", ReleaseImages.Tag(tag, sha, name, email), dir, env, TimeSpan.FromMinutes(10), ct: ct);
        if (made.ExitCode != 0) return $"{tag} could not be made: {made.Output.Trim()}";
        var pushed = await Shell.Run("git", ReleaseImages.PushTag(guard, url, tag), dir, env, TimeSpan.FromMinutes(10), ct: ct);
        if (pushed.ExitCode != 0) return $"{tag} could not be pushed: {pushed.Output.Trim()}";
        await w.WriteLineAsync($"tagged {tag} at {sha[..8]}");
        return null;
    }

    // A suite to run: the worker's command, its Suite on the repository's builder, or the
    // repository's integration tests.
    static bool HasSuite(JobStep step)
    {
        return step.Command is not null || step.Worker.Suite is not null || step.Worker.Integration;
    }

    // A red story closes on its first green run at a head of main that holds the fix's merge (the one
    // given, else its landing), when no release carries it, as a red main's does on main's gate: no
    // release ships to say it is done, and left open its andon would stand for good. Only that evidence
    // closes (Landing.Fixed); a story with no merged fix is a hand's. The story it could not close comes
    // back, so the job fails loud.
    async Task<int?> CloseFixedRed(string product, string head, string dir, Merge? fix, CancellationToken ct)
    {
        if (await ctx.Board.FindOpen(HarnessTexts.Fill(ctx.Texts.SuiteRedTitle, ("product", product)), [], ct: ct) is not { } story) return null;
        try
        {
            var merge = fix ?? await ctx.LandingOf(story, ct);
            var holds = merge is not null && (await Shell.Run("git", ["merge-base", "--is-ancestor", merge.Sha, head], dir)).ExitCode == 0;
            if (Landing.Fixed(await ctx.Repos.PrsOf(story, "open", ct), merge, holds, head, $"{product}'s suite") is not { } evidence) return null;
            var said = (await ctx.Board.Comments(story, ct)).Any(c => c.At >= merge!.At && c.Body.Contains(Markers.RedFixed, StringComparison.Ordinal));
            if (!said) await ctx.Board.Comment(story, $"{HarnessTexts.Fill(ctx.Texts.MainRedFixed, ("evidence", evidence))} {ctx.Texts.Signature}\n{Markers.RedFixed}");
            if (await ctx.Board.StageOf(story, ct) != Stages.Closed) await ctx.Board.SetStage(story, Stages.Closed, ct);
            await ctx.Board.Close(story, ct);
            return null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            ctx.Logs.CreateLogger("release").LogError("#{Story}: {Product}'s red fixed but not closed: {Error}", story, product, e.Message);
            return story;
        }
    }

    public static bool IsBranch(string head)
    {
        return head.StartsWith("release/", StringComparison.Ordinal);
    }

    internal static string BranchPrefix(string product)
    {
        return $"release/{product}/";
    }

    // The branch of a version's line (`X.Y`): where its fixes are built and its patches are cut. It shares the
    // day branches' prefix and is never pruned.
    internal static string LineBranch(string product, string version)
    {
        return $"{BranchPrefix(product)}{ReleaseVersion.LineOf(version)}";
    }

    // The line's branch as the checkout's remote refs hold it. A line cut before it had one gets it at the
    // line's newest tag. Null: the line has neither, and nothing says where its branch would stand.
    internal static async Task<string?> LineOn(Workspace workspace, HarnessOptions options, string product, string version, string dir, CancellationToken ct)
    {
        if (await LineAt(options, product, version, dir, ct) is not { } line) return null;
        if (!line.There) await OpenLine(workspace, line.Branch, line.Sha, dir, ct);
        return line.Branch;
    }

    // Where the line's branch stands, or would: its tip as the checkout's remote refs hold it (`There`), else the
    // commit of the line's newest tag. Nothing is pushed. Null: the line has neither.
    internal static async Task<(string Branch, string Sha, bool There)?> LineAt(HarnessOptions options, string product, string version, string dir, CancellationToken ct)
    {
        var branch = LineBranch(product.ToLowerInvariant(), version);
        var tip = await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/remotes/origin/{branch}^{{commit}}"], dir, ct: ct, stdoutOnly: true);
        if (tip.ExitCode == 0) return (branch, tip.Output.Trim(), true);
        var prefix = TagPrefixOf(options, product);
        var tags = (await Shell.GitOut(ct, dir, "tag", "--list", $"{prefix}v{ReleaseVersion.LineOf(version)}.*")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ReleaseVersion.Last(prefix, tags) is not { } newest) return null;
        return (branch, (await Shell.GitOut(ct, dir, "rev-parse", $"refs/tags/{newest}^{{commit}}")).Trim(), false);
    }

    // The line's branch pushed at the commit where the remote has none; one already there stands where it is.
    // The checkout's remote ref follows: a push by address leaves none.
    internal static async Task OpenLine(Workspace workspace, string branch, string sha, string dir, CancellationToken ct)
    {
        var pushed = await Shell.Run("git", [.. workspace.Guard, "push", "-q", $"--force-with-lease=refs/heads/{branch}:", workspace.Url, $"{sha}:refs/heads/{branch}"], dir,
            new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(10), ct: ct);
        var at = pushed.ExitCode == 0 ? sha : await workspace.RemoteTip(dir, branch);
        await Shell.Git(ct, dir, "update-ref", $"refs/remotes/origin/{branch}", at);
    }

    // The prefix of the product's tags: its Release worker's, the product's own name with none.
    internal static string TagPrefixOf(HarnessOptions options, string product)
    {
        var cuts = options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)
            && string.Equals(w.Product, product, StringComparison.OrdinalIgnoreCase) && (w.Workflow is not null || w.Ships)).ToList();
        return (cuts.FirstOrDefault(w => w.Enabled) ?? cuts.FirstOrDefault())?.TagPrefix ?? $"{product.ToLowerInvariant()}/";
    }

    // Whether the release branch is a day's cut (`yyyyMMdd`, or its `-n`) and not a line's.
    internal static bool IsDayBranch(string branch)
    {
        return IsBranch(branch) && DayBranch().IsMatch(branch[(branch.LastIndexOf('/') + 1)..]);
    }

    [GeneratedRegex(@"^[0-9]{8}(-[0-9]+)?$")] private static partial Regex DayBranch();

    // Whether the release branch is a line's (`release/{product}/{X.Y}`).
    public static bool IsLineBranch(string branch)
    {
        return IsBranch(branch) && LineName().IsMatch(branch[(branch.LastIndexOf('/') + 1)..]);
    }

    [GeneratedRegex(@"^[0-9]+\.[0-9]+$")] private static partial Regex LineName();

    // Why a cut no release issue names a version for publishes nothing, once read: the product has a line's branch.
    // What the default branch holds is then one line among others: a number taken on its own may be a line's, and
    // waits for no fix of a line the default branch still lacks. The suite runs all the same, and its red is mended.
    string? _unasked;

    static async Task<string?> Unasked(string p, string product, string dir)
    {
        var refs = await Shell.GitOut(dir, "for-each-ref", "--format=%(refname:short)", $"refs/remotes/origin/{BranchPrefix(p)}");
        var line = refs.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(r => r["origin/".Length..]).FirstOrDefault(IsLineBranch);
        return line is null ? null : $"nothing is published: {product} has a line's branch (`{line}`), and what it publishes from then on is a release issue's, by the version the issue names";
    }

    // A line's branch among the remote's branches as a checkout holds them tells the repository has lines
    // (RepositorySet.Lined). Read from the checkout alone, and only until one was seen.
    internal static async Task Sight(RepositorySet repos, string dir)
    {
        if (repos.Lined) return;
        var refs = await Shell.GitOut(dir, "for-each-ref", "--format=%(refname:short)", "refs/remotes/origin/release/");
        if (refs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Any(r => IsLineBranch(r.Trim()["origin/".Length..]))) repos.Lines();
    }

    // The day's branch, at the cut's head; the oldest beyond the kept few go. A retried cut reuses it, unless
    // it holds a commit main does not (a carried fix): that one stands, and the retry opens the day's next.
    async Task<string> OpenBranch(string p, string dir, TextWriter w, CancellationToken ct)
    {
        var day = $"{BranchPrefix(p)}{DateTimeOffset.UtcNow:yyyyMMdd}";
        var branch = day;
        var held = "";
        for (var n = 2; await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/remotes/origin/{branch}"], dir) is { ExitCode: 0 } there; n++)
        {
            held = there.Output.Trim();
            if ((await Shell.GitOut(ct, dir, "rev-list", "--count", $"origin/{Repo.DefaultBranch}..{held}")).Trim() == "0") break;
            (branch, held) = ($"{day}-{n}", "");
        }
        await Shell.Git(ct, dir, [.. Workspace.Guard, "push", "-q", $"--force-with-lease=refs/heads/{branch}:{held}", Workspace.Url, $"HEAD:refs/heads/{branch}"]);
        await w.WriteLineAsync($"opened {branch}");
        // A push by address leaves no tracking ref, so the new branch joins the list here.
        var known = (await Branches(p, dir)).Append(branch).Distinct().OrderByDescending(b => b, StringComparer.Ordinal);
        foreach (var old in known.Skip(BranchesKept))
        {
            var gone = await Shell.Run("git", [.. Workspace.Guard, "push", "-q", Workspace.Url, "--delete", old], dir, new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(10), ct: ct);
            await w.WriteLineAsync(gone.ExitCode == 0 ? $"deleted {old}" : $"could not delete {old}: {gone.Output.Trim()}");
        }
        return branch;
    }

    // Whether the title is the red-suite story of a product a Release worker names.
    internal static bool IsSuiteRed(HarnessOptions options, string title)
    {
        var products = options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)).Select(w => w.Product).OfType<string>();
        return products.Any(p => title == HarnessTexts.Fill(options.Texts.SuiteRedTitle, ("product", p)));
    }

    // The repository a suite's red story is fixed in, when its product's worker names another than the default.
    internal static string? HomeOf(HarnessOptions options, string title)
    {
        return options.Workers.Values.FirstOrDefault(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase) && w.Product is { } p
            && title == HarnessTexts.Fill(options.Texts.SuiteRedTitle, ("product", p)))?.Repository;
    }

    // A green check's output, as the one commit of its branch: what the command wrote, in a repository
    // of its own so nothing of the checkout's history travels with it. Null once published, else why
    // not: the suite stays green, and its day is not run again for a publish that failed.
    async Task<string?> PublishOutput(PublishOptions publish, string dir, string head, TextWriter w, CancellationToken ct)
    {
        var from = Path.Combine(dir, publish.Path);
        if (!Directory.Exists(from) || !Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Any())
        {
            return $"nothing under {publish.Path}";
        }

        var stage = Directory.CreateTempSubdirectory("harness-publish-").FullName;
        try
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(stage, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }

            await Shell.Git(ct, stage, "init", "-q");
            await Shell.Git(ct, stage, "add", "-A");
            await Shell.Git(ct, stage, "-c", $"user.name={ctx.Options.CommitName}", "-c", $"user.email={ctx.Options.CommitEmail}", "commit", "-q", "-m", $"{publish.Branch} at {head}");
            await Shell.Git(ct, stage, [.. Workspace.Guard, "push", "-q", "--force", Workspace.Url, $"HEAD:refs/heads/{publish.Branch}"]);
            await w.WriteLineAsync($"published {publish.Path} on {publish.Branch} at {head[..8]}");
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await w.WriteLineAsync($"publishing {publish.Path} on {publish.Branch} failed: {e.Message}");
            return e.Message;
        }
        finally
        {
            Directory.Delete(stage, recursive: true);
        }
    }

    // The product's day branches on the remote, newest first: a line's branch is none of them.
    static async Task<IReadOnlyList<string>> Branches(string p, string dir)
    {
        var refs = await Shell.Git(dir, "for-each-ref", "--sort=-refname", "--format=%(refname:short)", $"refs/remotes/origin/{BranchPrefix(p)}");
        return refs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim()["origin/".Length..]).Where(IsDayBranch).ToList();
    }

    // The suite under the job's build turn, which a red keeps for its fix (Mend). Keep: whether a whole run
    // leaves its record for the gates; one off main's own commits does not.
    async Task<ShellResult> Suite(string product, string? filter, string dir, JobStep step, TextWriter w, CancellationToken ct, string? version = null, bool keep = true)
    {
        await Turn(ct);
        var red = true;
        try
        {
            var result = await RunSuite(product, filter, dir, step, w, ct, version, keep);
            red = result.ExitCode != 0;
            return result;
        }
        finally
        {
            if (!red && !_mending) GiveTurn();
        }
    }

    async Task<ShellResult> RunSuite(string product, string? filter, string dir, JobStep step, TextWriter w, CancellationToken ct, string? version, bool keep)
    {
        var env = await ctx.LaneEnv(DateTimeOffset.UtcNow.AddMinutes(step.Minutes), Item, step, ct, runsCode: true);
        env["HARNESS_LEASE_HELD"] = "1";
        // MSBuild reads both names from the environment: what the suite exercises carries the version that ships.
        if (version is not null)
        {
            env["Version"] = version;
            env["InformationalVersion"] = version;
        }
        if (step.Command is { } command)
        {
            string[] args = filter is null ? [product] : [product, filter];
            return await ctx.Run(command, args, dir, env, TimeSpan.FromMinutes(step.Minutes), w, ct, keep: GateJob.Keeper(GateJob.IsKeptLine), runsCode: true);
        }
        if (step.Worker.Integration)
        {
            var integration = await Builder!.Integration(dir, filter, env, TimeSpan.FromMinutes(step.Minutes), w, ct, ctx.Options.RunCodeAs);
            if (filter is null && keep) await Keep(dir, null, null, integration, w, ct);
            return integration;
        }
        var suite = step.Worker.Suite!.Replace("{Product}", product, StringComparison.Ordinal);
        // The map lands beside the suite's build, which its account writes and its next run clears.
        var map = Path.Combine(dir, Path.GetDirectoryName(suite) ?? "", "bin", "suite-map.json");
        if (filter is null) env["HARNESS_SUITE_MAP"] = map;
        var result = await Builder!.Suite(dir, suite, filter, env, TimeSpan.FromMinutes(step.Minutes), w, ct, ctx.Options.RunCodeAs);
        if (filter is null && keep) await Keep(dir, suite, map, result, w, ct);
        return result;
    }

    async Task Keep(string dir, string? suite, string? map, ShellResult result, TextWriter w, CancellationToken ct)
    {
        await Keep(dir, new Keeping(Item.Worker!, ctx.Options.WorkRoot, Repo.Name, Workspace.Url, Workspace.Guard, ctx.Options.CommitName, ctx.Options.CommitEmail), suite, map, result, w, ct);
    }

    // Where a whole run's record goes: its worker, this machine's records of the repository, the remote
    // by address and who commits.
    internal sealed record Keeping(string Worker, string WorkRoot, string Repo, string Url, IReadOnlyList<string> Guard, string Name, string Email);

    // A whole run's record for the gates after it (SuiteRecord), on this machine's disk and the fleet's
    // (FleetRecords): its reds, and the map the suite wrote. A run that ended before its tests wrote
    // nothing to judge by, and leaves the last record standing. A run with no map, or no times, carries the
    // newest ones the fleet or this disk knows of the suite. A record the fleet does not take leaves the
    // cut as it was, and its log says so. Null: nothing was kept.
    internal static async Task<SuiteRecord?> Keep(string dir, Keeping k, string? suite, string? map, ShellResult result, TextWriter w, CancellationToken ct)
    {
        var red = SuiteRecords.Reds(GateJob.FailureSet(result.Output, dir));
        IReadOnlyDictionary<string, SuiteClass>? classes = null;
        try
        {
            if (map is not null && File.Exists(map)) classes = SuiteRecords.ReadMap(map);
        }
        catch (JsonException e)
        {
            await w.WriteLineAsync($"the suite's map at {map} does not read ({e.Message}): the last one stands");
        }
        if (result.ExitCode != 0 && red.Count == 0 && classes is null) return null;
        var sha = (await Shell.Git(ct, dir, "rev-parse", "HEAD")).Trim();
        var took = SuiteRecords.Durations(result.Output);
        IReadOnlyList<SuiteRecord> fleet = [];
        if (classes is null || took.Count == 0)
        {
            (fleet, var unread) = await FleetRecords.Read(dir, k.Url, k.Guard, ct);
            if (unread is not null) await w.WriteLineAsync($"the fleet's suite records do not read ({unread}): the last map and times are this machine's");
        }
        var known = SuiteRecords.Load(k.WorkRoot, k.Repo).Concat(fleet).Where(r => r.Worker == k.Worker).OrderByDescending(r => r.At).ToList();
        var record = new SuiteRecord
        {
            Worker = k.Worker,
            Suite = suite,
            Sha = sha,
            At = DateTimeOffset.UtcNow,
            Red = red,
            Classes = classes ?? known.FirstOrDefault(r => r.Classes.Count > 0)?.Classes ?? new Dictionary<string, SuiteClass>(),
            Projects = took.Count > 0 ? took : known.FirstOrDefault(r => r.Projects.Count > 0)?.Projects ?? new Dictionary<string, double>(),
        };
        SuiteRecords.Save(k.WorkRoot, k.Repo, record);
        var unpublished = await FleetRecords.Publish(k.Url, k.Guard, record, k.Name, k.Email, ct);
        await w.WriteLineAsync(unpublished is null
            ? $"published {k.Worker}'s record at {sha[..Math.Min(8, sha.Length)]} for every machine's gates"
            : $"{k.Worker}'s record was not published ({unpublished}): the other machines' gates select by the last one published");
        return record;
    }

    // The last green is always the workflow's to cut, whoever cuts a head: its build is not on this machine.
    async Task<JobOutcome> CutLastGreen(string p, string dir, string? last, string? green, string summary, CancellationToken ct)
    {
        if (green is null) return new JobOutcome($"{summary}; no green sha to release", Failed: true);
        if (last is not null)
        {
            var held = await Shell.Run("git", ["merge-base", "--is-ancestor", green, last], dir);
            if (held.ExitCode == 0) return new JobOutcome($"{summary}; the last green ({green[..8]}) is already in {last}", Failed: true);
        }
        await Repo.Dispatch(Item.Workflow!, Inputs(green), ct);
        return new JobOutcome($"{summary}; {Item.Workflow} dispatched on the last green, {green[..8]}", Failed: true);
    }

    // One story per product: a new red comments on the open one (and sends it back to Analyze when it
    // had been judged fixed); with none open, a new one is born with the red labels in Analyze.
    // Either way the analyst sorts its failed tests (RedTriage) before any fix is built. Either wears the
    // area of the QA product of that name, so QA reads the red's product from it; a check no product names
    // wears none. The comment carries the failed tests' names, a theory's failed cases and the commit the
    // red was found at, which the fix's run reads back, and under them what each said (GateJob.Detail),
    // with `dir`, the run's checkout, taken out. That commit is `sha`, where the suite ran, unless `found`
    // names it: a fix still red on main is the red of the branch it was found on.
    // A run out of time with nothing red says so instead, naming the test projects it left unfinished.
    internal Task<int> ReportRed(string product, string sha, string where, string why, string output, string logPath, string dir = "", bool timedOut = false, string? found = null)
    {
        return ReportRed(ctx, product, sha, where, why, output, logPath, dir, timedOut, found);
    }

    internal static async Task<int> ReportRed(JobContext ctx, string product, string sha, string where, string why, string output, string logPath, string dir = "", bool timedOut = false, string? found = null)
    {
        var failed = GateJob.Failures(output);
        var title = HarnessTexts.Fill(ctx.Texts.SuiteRedTitle, ("product", product));
        var said = timedOut && !GateJob.AnyRed(output)
            ? HarnessTexts.Fill(ctx.Texts.SuiteOutOfTime, ("product", product), ("why", why), ("sha", sha), ("where", where), ("log", logPath), ("machine", ctx.Options.Machine),
                ("unfinished", GateJob.UnfinishedOf(output) is { Count: > 0 } left ? string.Join(", ", left) : ctx.Texts.SuiteNoneUnfinished),
                ("green", GateJob.GreenOf(output, ctx.Texts)), ("tail", failed))
            : HarnessTexts.Fill(ctx.Texts.SuiteRed, ("product", product), ("why", why), ("sha", sha), ("where", where), ("failed", failed), ("log", logPath), ("machine", ctx.Options.Machine),
                ("detail", GateJob.DetailOf(ctx.Texts, output, dir)));
        var body = $"{said}\n\n{ctx.Texts.Signature}";
        // Every red carries the marker, named tests or not: it dates the red (LitAt).
        body += $"\n{FailedMarker} {string.Join('|', FailedIn(failed))} -->\n{Markers.RedAt(found ?? sha)}";
        if (CasesIn(output, dir) is { Count: > 0 } cases) body += $"\n{Markers.RedCases(cases)}";
        var area = Labels.AreaOf(ctx.Options.Products.Values, product);
        if (await ctx.Board.FindOpen(title, []) is { } n)
        {
            await ctx.Board.Comment(n, body);
            if (area is not null && !(await ctx.Board.Labels(n)).Contains(area)) await ctx.Board.AddLabels(n, area);
            var stage = await ctx.Board.StageOf(n);
            if (Stages.Landed.Contains(stage)) await ctx.Board.SetStage(n, Stages.Analyze);
            return n;
        }
        var created = await ctx.Board.CreateStory(title, body, [.. ctx.Options.RedLabels, .. area is null ? [] : new[] { area }]);
        await ctx.Board.SetStage(created, Stages.Analyze);
        return created;
    }

    internal const string FailedMarker = "<!-- harness:failed";

    // The tests a red story's newest red failed: its newest comment that carries the marker, else its
    // body (the first red), whose names the analysis that rewrites it keeps on its comment. Null when none names any.
    internal static IReadOnlyList<string>? FailedOf(IEnumerable<Board.StoryComment> comments, string body)
    {
        return comments.Where(c => c.Body.Contains(FailedMarker, StringComparison.Ordinal))
            .OrderBy(c => c.At).Select(c => FailedIn(c.Body)).LastOrDefault(f => f.Count > 0)
            ?? comments.OrderByDescending(c => c.At).Select(c => Markers.RedTestsOf(c.Body)).FirstOrDefault(f => f.Count > 0)
            ?? (FailedIn(body) is { Count: > 0 } first ? first : null);
    }

    // When a red story's newest red was reported: its newest comment that carries the marker, else when
    // the story was filed (its first red). The andon's two hours run from it, and what was said before it
    // (a triage, the cap's acting) is of an older red.
    internal static DateTimeOffset? LitAt(IEnumerable<Board.StoryComment> comments, DateTimeOffset? filed, Func<Board.StoryComment, bool> trusted)
    {
        return comments.Where(c => trusted(c) && c.Body.Contains(FailedMarker, StringComparison.Ordinal)).Select(c => (DateTimeOffset?)c.At).Max() ?? filed;
    }

    // The failed tests a text names: the harness's own marker when it carries one, else the runner's
    // `Failed <name>` lines, quoted or not; a theory's arguments are dropped, its name runs every case.
    internal static IReadOnlyList<string> FailedIn(string text)
    {
        var marker = text.IndexOf(FailedMarker, StringComparison.Ordinal);
        if (marker >= 0)
        {
            var rest = text[(marker + FailedMarker.Length)..];
            var end = rest.IndexOf("-->", StringComparison.Ordinal);
            return (end < 0 ? rest : rest[..end]).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        }
        return FailedLine().Matches(text).Select(m => m.Groups[1].Value).Distinct().ToList();
    }

    // From `git log --format="%H %s"`, the commits whose subject ends naming one of these PRs and the
    // ones named by their sha, in the log's order.
    internal static IReadOnlyList<string> FixesIn(string log, IReadOnlyCollection<int> prs, IReadOnlyCollection<string>? named = null)
    {
        return log.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().Split(' ', 2))
            .Where(p => p.Length == 2 && (named?.Contains(p[0]) == true || Squashes(p[1], prs)))
            .Select(p => p[0]).ToList();
    }

    static bool Squashes(string subject, IReadOnlyCollection<int> prs)
    {
        return SquashOf().Match(subject) is { Success: true } m
            && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && prs.Contains(n);
    }

    // The runner's filter for these tests, and for these theory cases by display name, its operators escaped.
    internal static string Filter(IReadOnlyList<string> names, IReadOnlyList<string>? cases = null)
    {
        return string.Join('|', [.. names.Select(n => $"FullyQualifiedName~{n}"), .. (cases ?? []).Select(c => $"DisplayName={Operator().Replace(c, @"\$0")}")]);
    }

    [GeneratedRegex(@"[\\()&|=!~]")] private static partial Regex Operator();
    [GeneratedRegex(@"\b([0-9a-f]{40})\b")] private static partial Regex RedSha();

    [GeneratedRegex(@"^[\s>]*Failed ([\w.]+)", RegexOptions.Multiline)] private static partial Regex FailedLine();
    [GeneratedRegex(@"\(#(\d+)\)$")] private static partial Regex SquashOf();
}
