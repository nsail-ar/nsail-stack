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
// in Analyze, where each failed test is sorted (RedTriage): the crew fixes it on the newest release
// branch (DevJob), and the fix goes back to main by
// the branch's merge-back PR (MergeBack). When that fix merges on the branch — or a fix of it lands on
// main (a pin's, or the commits its analysis names), and is carried to the branch cherry-picked, so
// main's newer work stays out of the cut — only the tests that failed run again: green cuts the branch,
// red sends the story back to Analyze with what still fails. A branch, a list or a pick that is not
// there falls back to the whole suite on main's head.
// A worker that names its Rehearse also runs its suite on main's head at each of its firings and
// stops at the verdict (Rehearse): its red files the product's red story wearing Labels.Rehearsal,
// fixed and judged on main (FixOnMain), and while that story is open a cut runs no suite and opens no
// branch: it ships the last green. A cut on a head the suite already found green ships it as it is.
// Its verdicts live on the commits: the day's cut tried, a rehearsal tried and the suite's word, as commit statuses.
// A worker that names no Workflow is a check: its suite (the repository's integration tests, or a
// suite of its own) runs on main's head with no branch, its red files the same story under the
// check's name, and its green — nothing ships to say so — closes that story once the head holds the
// fix. A worker that Needs a check cuts where the check's newest verdict stands green, wherever main
// has moved to since, and waits while there is none; a red fix's cut that green is no place for
// asks for the check on main's head, and the loop runs it (HarnessLoop.AwaitedChecks). A red fix cut
// on its release branch does not wait on the check's red: the branch was opened where the check stood
// green and carries only the fixes its PRs' gates passed, so main's red judges code it does not ship.
public sealed partial class ReleaseJob(WorkItem item, JobContext ctx) : IJob
{
    public WorkItem Item { get; } = item;

    // What a planned cut of the round says of itself: a hand's and a red fix's say otherwise.
    public const string DaysCut = "the day's cut";

    // What a planned rehearsal says of itself (Rehearse).
    public const string Rehearsal = WorkItem.Rehearsal;

    // How many release branches of a product are kept; older ones are deleted when a new one opens.
    const int BranchesKept = 3;

    // The check's red a red fix passed by for its release branch: said again if the fix goes on main's head.
    string? _checkRed;

    // The cut only waited: the round stays due.
    bool _waited;

    // The repository the worker releases (WorkerOptions.Repository), its slots and its builder.
    IRepository Repo => ctx.StepOf(Item).Worker.Repository is { } named ? ctx.Repos.Of(named) : ctx.Repo;
    Workspace Workspace => ctx.WorkspaceOf(Repo);
    IBuilder? Builder => ctx.BuilderOf(Repo);

    static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromMinutes(10) };

    // The client the packages' feed is reached through.
    internal HttpClient Feeds { get; init; } = Shared;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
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
        await Workspace.Fetch(dir, prune: true, $"+refs/tags/{step.Worker.TagPrefixOf(p)}v*:refs/tags/{step.Worker.TagPrefixOf(p)}v*", $"+refs/heads/{BranchPrefix(p)}*:refs/remotes/origin/{BranchPrefix(p)}*");
        var head = await Shell.Git(ct, dir, "rev-parse", "HEAD");
        var rehearsal = Item.Why == Rehearsal;
        // A rehearsal's red is fixed on main: its fix's run and its culprit's are judged there, and nothing is cut.
        var mainRed = Item.Story is { } fixing && await Rehearsed(fixing, ct);
        var onMain = mainRed && Item.Why is not (Halving or Capped);
        if (rehearsal && step.Worker.Rehearse is { } rehearse
            && Conditions.LastFiring(rehearse, DateTimeOffset.UtcNow) is { } due
            && StatusMark.LastAt(await Repo.Statuses(ct: ct), Markers.RehearsedContext(p)) is { } rehearsed && rehearsed >= due)
        {
            return new JobOutcome($"{p}'s rehearsal of this firing was already tried — nothing to do", Idle: true);
        }
        // The plan this cut came from may be older than another harness's cut of the same round, ended
        // since: under the lock, the round's cut is read again before anything is claimed.
        if (Item.Story is null && Item.Why == DaysCut && step.Worker.When.Schedule is { } schedule
            && Conditions.LastFiring(schedule, DateTimeOffset.UtcNow) is { } fired
            && StatusMark.LastAt(await Repo.Statuses(ct: ct), Markers.CutContext(p)) is { } tried && tried >= fired)
        {
            return new JobOutcome($"{p}'s cut of this round was already tried — nothing to do", Idle: true);
        }
        // What the cut needs is read before anything is claimed or marked: a cut that only waited
        // leaves the day due.
        string? at = null;
        // A rehearsal and a rehearsal red's fix judge main's head and ship nothing: no check is asked.
        if (step.Worker.Needs is { } needs && !rehearsal && !mainRed)
        {
            var said = StatusMark.Newest(await Repo.Statuses(ct: ct), Markers.SuiteContext(needs.ToLowerInvariant()));
            if (said is not { Ok: true })
            {
                var waits = $"{needs}'s suite {(said is null ? "has no verdict yet" : $"is red at {said.Sha[..8]}")} — {p}'s cut waits for its green";
                if (!await GoesOnBranch(p, step, dir)) return new JobOutcome(waits, Idle: true);
                _checkRed = waits;
            }
            else
            {
                at = said.Sha;
            }
        }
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
            outcome = rehearsal ? await Rehearse(p, product, step, dir, head, w, logPath, ct)
                : onMain ? await FixOnMain(p, product, Item.Story!.Value, step, dir, head, w, logPath, ct)
                : await Cut(p, product, step, dir, at ?? head, head, slot, w, logPath, ct);
        }
        catch
        {
            await EndBeat(beat, beating);
            // A cut that lost its lock leaves the claim to the harness that holds the cut now.
            if (!ctx.Lost(Item)) await Repo.SetStatus(head, held, "success", $"cut let go on {ctx.Options.Machine}", CancellationToken.None);
            throw;
        }
        await EndBeat(beat, beating);
        // A rehearsal, and its red's fix, leave the day's cut due.
        if (rehearsal) await Repo.SetStatus(head, Markers.RehearsedContext(p), "success", $"rehearsal tried on {ctx.Options.Machine}", ct);
        else if (!_waited && !mainRed) await Repo.SetStatus(head, Markers.CutContext(p), "success", $"cut tried on {ctx.Options.Machine}", ct);
        await Repo.SetStatus(head, held, "success", $"cut let go on {ctx.Options.Machine}", ct);
        return outcome;
    }

    // Whether this cut is a red fix's that goes on the product's release branch (FixOnBranch).
    async Task<bool> GoesOnBranch(string p, JobStep step, string dir)
    {
        return Item.Story is not null && step.Worker.CarriesFixes && (await Branches(p, dir)).Count > 0;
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

    async Task<JobOutcome> Cut(string p, string product, JobStep step, string dir, string head, string main, int slot, StreamWriter w, string logPath, CancellationToken ct)
    {
        var marks = await Repo.Statuses(ct: ct);
        // The last release is the newest one published: a tag whose cut died before publishing holds
        // nothing that reached anyone, and read as released it would skip every later cut.
        var last = (await Repo.LatestRelease($"{step.Worker.TagPrefixOf(p)}v", ct))?.Tag;
        await w.WriteLineAsync($"== release {p} at {head[..8]} (last tag {last ?? "none"}) on {ctx.Options.Machine} slot {slot}");

        // A check presses nothing: no branch carries its fix, no paths make it worth running.
        var check = step.Worker.Workflow is null && !step.Worker.Ships;
        var merged = Item.Sha;
        if (Item is { Story: { } culprit, Why: Halving or Capped } && step.Worker.CarriesFixes)
        {
            try
            {
                return await Culprit(p, product, culprit, last, step, dir, w, logPath, ct);
            }
            catch (FixOpened e)
            {
                return await Awaits(culprit, e.Pr, ct);
            }
            catch (FixMerged e)
            {
                merged = e.Fix.Sha;
                main = await TakeFix(culprit, e.Fix, dir, w, ct);
            }
            if (await Rehearsed(culprit, ct)) return await FixOnMain(p, product, culprit, step, dir, main, w, logPath, ct);
            // A cut that needs a check stays where the check stands green.
            if (step.Worker.Needs is null) head = main;
            marks = await Repo.Statuses(ct: ct);
        }
        if (Item.Story is { } red && step.Worker.CarriesFixes && await FixOnBranch(p, product, red, dir, step, w, logPath, ct) is { } carried) return carried;
        if (_checkRed is { } waits)
        {
            _waited = true;
            await w.WriteLineAsync(waits);
            return new JobOutcome(waits, Idle: true);
        }

        // A red fix that goes the whole way runs where the check stands green. A green older than the
        // fix would judge a commit without it, and one the suite already went red on has nothing new
        // to say: the cut asks for the check on main's head and waits for it.
        if (Item.Story is { } story && merged is { } fix && step.Worker.Needs is { } needs && head != main
            && (!await Repo.Holds(head, fix, ct) || StatusMark.Newest(marks, Markers.SuiteContext(p)) is { Ok: false } gone && gone.Sha == head))
        {
            await Repo.SetStatus(main, Markers.AskedContext(needs.ToLowerInvariant()), "success", $"asked by {p}'s cut of #{story}'s fix on {ctx.Options.Machine}", ct);
            return new JobOutcome($"{needs}'s green at {head[..8]} is no place to cut the fix of #{story} — asked for its verdict on main's head", Idle: true);
        }

        if (step.Worker.Needs is not null && await Shell.Git(ct, dir, "rev-parse", "HEAD") != head)
        {
            await Shell.Git(ct, dir, "checkout", "-q", "--detach", head);
            await w.WriteLineAsync($"cutting at {head[..8]}, where {step.Worker.Needs}'s suite is green: main has moved on");
        }

        // A rehearsal's red is main's, fixed there: the cut runs no suite and opens no branch, and ships
        // the newest sha the suite found green unless the last tag already holds it.
        if (!check && Item.Story is null && await RehearsalRed(product, ct) is { } rehearsed)
        {
            var said = $"{product}'s rehearsal red #{rehearsed} is open";
            await w.WriteLineAsync(said);
            if (step.Worker.Workflow is null) return new JobOutcome($"{said} — no workflow ships its last green from this machine", Failed: true);
            return await CutLastGreen(p, dir, last, StatusMark.Newest(marks, Markers.SuiteContext(p), ok: true)?.Sha, said, ct);
        }

        if (!check)
        {
            var pathsFile = step.Worker.Paths ?? throw new InvalidOperationException($"release {p} names no Paths");
            if (!File.Exists(Path.Combine(dir, pathsFile))) return new JobOutcome($"no {pathsFile}", Idle: true);
            if (last is not null)
            {
                var news = await Shell.Git(ct, dir, ["log", "--format=%h", $"{last}..HEAD", "--", .. await Paths(dir, step, ct)]);
                if (news.Trim().Length == 0) return new JobOutcome($"nothing new for {p} since {last}", Idle: true);
            }
        }

        var unpublished = ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry);
        var version = check || unpublished is not null ? null : await NextVersion(p, dir, step, w, ct);

        var judged = false;
        var stood = HasSuite(step) ? StatusMark.Newest(marks, Markers.SuiteContext(p)) : null;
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
            var where = check || step.Worker.Packages is not null ? "main's head" : $"main's head, on `{await OpenBranch(p, dir, w, ct)}`";
            var result = await Suite(product, null, dir, step, w, ct, version);
            var why = result.ExitCode == 0 ? "green" : result.TimedOut ? $"passed {step.Minutes} min" : "red";
            await Repo.SetStatus(head, Markers.SuiteContext(p), result.ExitCode == 0 ? "success" : "failure", $"{product}'s suite {why} on {ctx.Options.Machine}", ct);
            if (result.ExitCode != 0)
            {
                await ReportRed(product, head, where, why, result.Output, logPath, dir: dir, timedOut: result.TimedOut);
                // A cut no workflow takes up has no last green to send: what it ships next is a green head.
                if (check || step.Worker.Workflow is null) return new JobOutcome($"suite {why} at {head[..8]}", Failed: true);
                return await CutLastGreen(p, dir, last, StatusMark.Newest(marks, Markers.SuiteContext(p), ok: true)?.Sha, $"suite {why} at {head[..8]}", ct);
            }
            if (check && step.Worker.Publish is { } publish && await PublishOutput(publish, dir, head, w, ct) is { } notPublished)
            {
                await Unpublished("its output", notPublished);
                return new JobOutcome($"suite green at {head[..8]}, its output not published: {notPublished}", Failed: true);
            }
        }

        if (check)
        {
            // A head already found green has nothing new to say: a red story it still cannot close
            // (its PR open, no merge the head holds) is left alone for a while, not run in a loop.
            var open = await CloseFixedRed(product, head, dir, ct);
            return new JobOutcome($"suite green at {head[..8]}{(judged ? " already" : "")}{(open is { } n ? $"; could not close #{n}" : "")}", Idle: judged && open is null, Failed: open is not null);
        }
        if (version is not null) return await Publish(p, product, version, head, dir, step, w, $"suite green at {head[..8]}", ct);
        if (step.Worker.Workflow is null) return new JobOutcome($"suite green at {head[..8]} — this machine cannot ship it and no workflow does: {unpublished}", Failed: true);
        await w.WriteLineAsync($"{Item.Workflow} cuts it, not this machine: {unpublished}");
        await Repo.Dispatch(Item.Workflow!, new { tested_sha = head }, ct);
        return new JobOutcome($"suite green at {head[..8]} — {Item.Workflow} dispatched");
    }

    // A rehearsal: the suite on main's head as the cut would run it, stopping at the verdict — no branch,
    // version, image, tag, page, dispatch or cut mark. A head the suite already judged is not run again,
    // nor one where nothing under the product's Paths changed since the suite's newest verdict.
    async Task<JobOutcome> Rehearse(string p, string product, JobStep step, string dir, string head, StreamWriter w, string logPath, CancellationToken ct)
    {
        await w.WriteLineAsync($"== rehearsal {p} at {head[..8]} on {ctx.Options.Machine}");
        var said = StatusMark.Newest(await Repo.Statuses(ct: ct), Markers.SuiteContext(p));
        if (said is { } judged && judged.Sha == head) return new JobOutcome($"the suite already went {(judged.Ok ? "green" : "red")} at {head[..8]}", Idle: true);
        if (said is { } since && !await ChangedSince(since.Sha, dir, step, ct))
        {
            return new JobOutcome($"nothing under {step.Worker.Paths} changed since the suite's verdict at {since.Sha[..8]}", Idle: true);
        }
        return await Whole(p, product, null, step, dir, head, w, logPath, ct);
    }

    // Whether a commit since `sha` up to the checkout's head reaches the product; one the checkout does
    // not hold says nothing, and counts as changed.
    static async Task<bool> ChangedSince(string sha, string dir, JobStep step, CancellationToken ct)
    {
        var log = await Shell.Run("git", ["log", "--format=%h", $"{sha}..HEAD", "--", .. await Paths(dir, step, ct)], dir, new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(1), ct: ct, stdoutOnly: true);
        return log.ExitCode != 0 || log.Output.Trim().Length > 0;
    }

    // The whole suite on main's head, its verdict left there; red files or comments the product's red
    // story as a rehearsal's. Green, a rehearsal red's fix (fixOf) closes its story.
    async Task<JobOutcome> Whole(string p, string product, int? fixOf, JobStep step, string dir, string head, StreamWriter w, string logPath, CancellationToken ct)
    {
        var result = await Suite(product, null, dir, step, w, ct);
        var why = result.ExitCode == 0 ? "green" : result.TimedOut ? $"passed {step.Minutes} min" : "red";
        await Repo.SetStatus(head, Markers.SuiteContext(p), result.ExitCode == 0 ? "success" : "failure", $"{product}'s suite {why} on main, {(fixOf is null ? "rehearsed" : "with the fix")} on {ctx.Options.Machine}", ct);
        if (result.ExitCode != 0)
        {
            await ReportRed(product, head, fixOf is null ? "main's head, rehearsed" : "main's head, with the fix", why, result.Output, logPath, rehearsal: true, dir: dir, timedOut: result.TimedOut);
            return new JobOutcome(fixOf is { } still ? $"the fix of #{still}: suite {why} on main at {head[..8]}" : $"rehearsal: suite {why} at {head[..8]}", Failed: true);
        }
        if (fixOf is not { } red) return new JobOutcome($"rehearsal: suite green at {head[..8]}");
        var open = await CloseFixedRed(product, head, dir, ct);
        return new JobOutcome($"the fix of #{red}: suite green on main at {head[..8]}{(open is { } n ? $"; could not close #{n}" : $" — #{red} closed")}", Failed: open is not null);
    }

    // A rehearsal red's fix merged on main: only the tests that failed run again on main's head. Green
    // closes the story; red sends it back with what still fails, as a cut's re-run does. A red that names
    // no failed test, or tests gone by those names, runs the whole suite instead.
    async Task<JobOutcome> FixOnMain(string p, string product, int red, JobStep step, string dir, string head, StreamWriter w, string logPath, CancellationToken ct)
    {
        var failed = FailedOf(await ctx.Board.Comments(red, ct), (await ctx.Board.Story(red, ct)).Body);
        if (failed is null)
        {
            await w.WriteLineAsync($"#{red} names no failed tests — the whole suite on main's head");
            return await Whole(p, product, red, step, dir, head, w, logPath, ct);
        }
        await w.WriteLineAsync($"#{red}'s fix on main at {head[..8]}; again: {string.Join(", ", failed)}");
        var result = await Suite(product, Filter(failed), dir, step, w, ct);
        if (result.Output.Contains(NoMatch, StringComparison.Ordinal))
        {
            await w.WriteLineAsync("the failed tests are gone by those names — the whole suite on main's head");
            return await Whole(p, product, red, step, dir, head, w, logPath, ct);
        }
        if (result.ExitCode == 0)
        {
            var open = await CloseFixedRed(product, head, dir, ct);
            return new JobOutcome($"the fix of #{red} green on main at {head[..8]}{(open is { } n ? $"; could not close #{n}" : $" — #{red} closed")}", Failed: open is not null);
        }
        await Repo.SetStatus(head, Markers.SuiteContext(p), "failure", $"{product}'s failed tests red again on main, on {ctx.Options.Machine}", ct);
        await ReportRed(product, head, "main's head, with the fix", result.TimedOut ? $"passed {step.Minutes} min" : "red", result.Output, logPath, rehearsal: true, dir: dir, timedOut: result.TimedOut);
        return new JobOutcome($"the fix of #{red} is still red on main at {head[..8]}", Failed: true);
    }

    // Whether a red story is a rehearsal's (Labels.Rehearsal): its fix is built and judged on main.
    async Task<bool> Rehearsed(int story, CancellationToken ct)
    {
        return (await ctx.Board.Labels(story, ct)).Contains(Labels.Rehearsal);
    }

    // The product's open red story when a rehearsal filed it and it has not shipped.
    async Task<int?> RehearsalRed(string product, CancellationToken ct)
    {
        if (await ctx.Board.FindOpen(HarnessTexts.Fill(ctx.Texts.SuiteRedTitle, ("product", product)), [], ct: ct) is not { } n || !await Rehearsed(n, ct)) return null;
        return await ctx.Board.StageOf(n, ct) is Stages.Released or Stages.Qa ? null : n;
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
        const StringSplitOptions lines = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        var prefix = step.Worker.TagPrefixOf(p);
        var tags = (await Shell.GitOut(ct, dir, "tag", "--list", $"{prefix}v*")).Split('\n', lines);
        var newest = ReleaseVersion.Last(prefix, tags);
        IReadOnlyList<string> subjects = newest is null ? []
            : (await Shell.GitOut(ct, dir, ["log", "--format=%s", $"{newest}..HEAD", "--", .. await Paths(dir, step, ct)])).Split('\n', lines);
        var version = await ReleaseVersion.Next(prefix, tags, subjects, ctx.Names.Key, tag => ctx.Board.HasVersion(tag, ct), patches: step.Worker.Packages is not null);
        await w.WriteLineAsync($"version {version} ({ReleaseVersion.TagOf(prefix, version)}): after {newest ?? "no tag"}, {subjects.Count} commit(s) reaching {p} since");
        return version;
    }

    // The cut, on this machine: the product published once at the version, each image built and
    // pushed, then the tag and the release's page. The first step that fails ends it and fails the
    // cut, naming the step.
    async Task<JobOutcome> Publish(string p, string product, string version, string sha, string dir, JobStep step, TextWriter w, string summary, CancellationToken ct)
    {
        var tag = ReleaseVersion.TagOf(step.Worker.TagPrefixOf(p), version);
        if (await Ship(p, product, version, tag, sha, dir, step, w, ct) is { } failed)
        {
            await w.WriteLineAsync($"{tag} not published: {failed}");
            await Unpublished(tag, failed);
            return new JobOutcome($"{summary} — {tag} not published: {failed}", Failed: true);
        }
        return new JobOutcome($"{summary} — {tag} published");
    }

    // A red's cut green on its tests whose publication failed is said on the red, which wears `hand`:
    // its cut is not planned again until a hand lifts it (SnapshotReader.ReadRedFixes). The day's cut has no red.
    async Task Unpublished(string what, string step)
    {
        if (Item.Story is not { } red) return;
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

        var lease = await ctx.Leases.Acquire(JobContext.HolderOf(Item), Planner.Rank(Item.Tier), BuildTurn.Suite, ct);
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
            ctx.Leases.Release(lease.Id);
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
            await Repo.CreateRelease(tag, ct);
        }
        catch (ProviderException e)
        {
            return $"its images are pushed and the sha tagged, but the release's page was not published: {e.Message}";
        }
        await w.WriteLineAsync($"published {tag} at {sha[..8]}: {string.Join(", ", builds.Select(b => b.Reference))}");
        return null;
    }

    // The packages' cut: packed from the build the suite ran (the npm workspaces at the version too),
    // pushed to the feed, then the tag, the release's page with every package attached, and the PR
    // that moves the default repository's pin. Null when everything shipped; else what failed.
    async Task<string?> ShipPackages(string p, PackagesOptions packages, string version, string tag, string sha, string dir, JobStep step, TextWriter w, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow.AddMinutes(step.Minutes);
        var output = Path.Combine(ctx.Options.WorkRoot, "publish", p);
        var npm = Path.Combine(output, "npm");
        var lease = await ctx.Leases.Acquire(JobContext.HolderOf(Item), Planner.Rank(Item.Tier), BuildTurn.Suite, ct);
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
            ctx.Leases.Release(lease.Id);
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
            await Repo.PublishRelease(tag, attached, ct);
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

    // A check's red story closes on its first green run at a head that holds the fix's merge, as a
    // red main's does on main's gate: no release ships to say it is done, and left open its andon
    // would stand for good. Only that evidence closes (Landing.Fixed); a story with no merged fix
    // is a hand's. The story it could not close comes back, so the job fails loud.
    async Task<int?> CloseFixedRed(string product, string head, string dir, CancellationToken ct)
    {
        if (await ctx.Board.FindOpen(HarnessTexts.Fill(ctx.Texts.SuiteRedTitle, ("product", product)), [], ct: ct) is not { } story) return null;
        try
        {
            var merge = await ctx.LandingOf(story, ct);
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

    internal static string BranchPrefix(string product)
    {
        return $"release/{product}/";
    }

    // The day's branch, at main's head (a retried cut reuses it); the oldest beyond the kept few go.
    async Task<string> OpenBranch(string p, string dir, TextWriter w, CancellationToken ct)
    {
        var branch = $"{BranchPrefix(p)}{DateTimeOffset.UtcNow:yyyyMMdd}";
        await Shell.Git(ct, dir, [.. Workspace.Guard, "push", "-q", "--force", Workspace.Url, $"HEAD:refs/heads/{branch}"]);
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

    // Whether a head is a release branch: its PR is the branch's merge-back (MergeBack).
    public static bool IsBranch(string head)
    {
        return head.StartsWith("release/", StringComparison.Ordinal);
    }

    // The newest release branch of the product whose red story bears this title: the branch its fix is
    // built on (DevJob). Null for any other story, a rehearsal's red (Labels.Rehearsal: fixed on main),
    // or a product with no release branch yet.
    internal static async Task<string?> RedBranch(HarnessOptions options, string title, string dir, IReadOnlyCollection<string>? labels = null)
    {
        if (labels?.Contains(Labels.Rehearsal) == true) return null;
        foreach (var product in options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)).Select(w => w.Product).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (title == HarnessTexts.Fill(options.Texts.SuiteRedTitle, ("product", product))) return (await Branches(product.ToLowerInvariant(), dir)).FirstOrDefault();
        }
        return null;
    }

    // The branch a red's culprits are sorted against and reverted on: its release branch (RedBranch), or
    // main for a rehearsal's red. Null for any other story.
    internal static async Task<string?> CulpritBranch(HarnessOptions options, string title, string dir, IReadOnlyCollection<string> labels, string main)
    {
        if (!labels.Contains(Labels.Rehearsal)) return await RedBranch(options, title, dir);
        return IsSuiteRed(options, title) ? main : null;
    }

    // Whether the title is the red-suite story of a product a Release worker names.
    internal static bool IsSuiteRed(HarnessOptions options, string title)
    {
        var products = options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)).Select(w => w.Product).OfType<string>();
        return products.Any(p => title == HarnessTexts.Fill(options.Texts.SuiteRedTitle, ("product", p)));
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

    // The product's release branches on the remote, newest first.
    static async Task<IReadOnlyList<string>> Branches(string p, string dir)
    {
        var refs = await Shell.Git(dir, "for-each-ref", "--sort=-refname", "--format=%(refname:short)", $"refs/remotes/origin/{BranchPrefix(p)}");
        return refs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim()["origin/".Length..]).ToList();
    }

    async Task<ShellResult> Suite(string product, string? filter, string dir, JobStep step, TextWriter w, CancellationToken ct, string? version = null)
    {
        var lease = await ctx.Leases.Acquire(JobContext.HolderOf(Item), Planner.Rank(Item.Tier), BuildTurn.Suite, ct);
        try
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
                if (filter is null) await Keep(dir, null, null, integration, w, ct);
                return integration;
            }
            var suite = step.Worker.Suite!.Replace("{Product}", product, StringComparison.Ordinal);
            // The map lands beside the suite's build, which its account writes and its next run clears.
            var map = Path.Combine(dir, Path.GetDirectoryName(suite) ?? "", "bin", "suite-map.json");
            if (filter is null) env["HARNESS_SUITE_MAP"] = map;
            var result = await Builder!.Suite(dir, suite, filter, env, TimeSpan.FromMinutes(step.Minutes), w, ct, ctx.Options.RunCodeAs);
            if (filter is null) await Keep(dir, suite, map, result, w, ct);
            return result;
        }
        finally
        {
            ctx.Leases.Release(lease.Id);
        }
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

    // The red story's fix on the newest release branch, merged there by its own PR or carried there
    // from main, and the tests that failed run again. Null: something it needs is not there, and the
    // cut goes the whole way on main's head.
    async Task<JobOutcome?> FixOnBranch(string p, string product, int red, string dir, JobStep step, TextWriter w, string logPath, CancellationToken ct)
    {
        if ((await Branches(p, dir)).FirstOrDefault() is not { } branch)
        {
            await w.WriteLineAsync($"no {BranchPrefix(p)}* branch — the whole suite on main's head");
            return null;
        }
        // Only the harness's own reds name what a run here must pass: another runner's list is its own.
        // The first red is the story's body, which the analysis rewrites quoting it: its `Failed` lines
        // stand there when its marker is gone.
        var failed = FailedOf(await ctx.Board.Comments(red, ct), (await ctx.Board.Story(red, ct)).Body);
        if (failed is null)
        {
            await w.WriteLineAsync($"#{red} names no failed tests — the whole suite on main's head");
            return null;
        }

        await Shell.Git(ct, dir, "checkout", "-q", "--detach", $"origin/{branch}");
        var bas = await Shell.Git(ct, dir, "merge-base", "HEAD", "origin/main");
        var picked = await Shell.Git(ct, dir, "log", "--format=%B", $"{bas}..HEAD");
        // The story's fix on main past the branch: its own merges (a squash names its PR at the end of
        // its subject) and the commits its analysis named as already holding its work.
        var prs = (await Repo.PrsOf(red, "merged", ct)).Select(pr => pr.Number).ToList();
        // A fix merged in a pinned repository lands on main as the commit that moved the pin.
        var named = ctx.Markers.FixOf(await ctx.Board.Comments(red, ct), await Repo.Login(ct))?.Shas ?? [];
        if (await ctx.Repos.LandingOf(red, ct) is { } landing && !named.Contains(landing.Sha)) named = [.. named, landing.Sha];
        var fixes = FixesIn(await Shell.Git(ct, dir, "log", "--reverse", "--format=%H %s", $"{bas}..origin/main"), prs, named)
            .Where(s => !picked.Contains($"cherry picked from commit {s}", StringComparison.Ordinal)).ToList();
        var landed = await LandedOn(dir, bas, prs);
        if (fixes.Count == 0 && landed.Count == 0)
        {
            await w.WriteLineAsync($"no commit of #{red} on main past {branch}, nor on it — the whole suite on main's head");
            await Shell.Git(ct, dir, "checkout", "-q", "--detach", "origin/main");
            return null;
        }
        foreach (var fix in fixes)
        {
            var pick = await Shell.Run("git", ["-c", $"user.name={ctx.Options.CommitName}", "-c", $"user.email={ctx.Options.CommitEmail}", "cherry-pick", "-x", fix], dir);
            if (pick.ExitCode == 0) continue;
            await Shell.Run("git", ["cherry-pick", "--abort"], dir);
            await w.WriteLineAsync($"the fix {fix[..8]} does not apply on {branch}: {pick.Output.Trim()}");
            await Shell.Git(ct, dir, "checkout", "-q", "--detach", "origin/main");
            await w.WriteLineAsync("the whole suite on main's head instead");
            return null;
        }
        var tip = await Shell.Git(ct, dir, "rev-parse", "HEAD");
        if (fixes.Count > 0)
        {
            await Shell.Git(ct, dir, [.. Workspace.Guard, "push", "-q", Workspace.Url, $"HEAD:refs/heads/{branch}"]);
            await w.WriteLineAsync($"carried {string.Join(", ", fixes.Select(f => f[..8]))} to {branch} at {tip[..8]}; again: {string.Join(", ", failed)}");
        }
        else
        {
            await w.WriteLineAsync($"#{red}'s fix merged on {branch} ({string.Join(", ", landed.Select(f => f[..8]))}), at {tip[..8]}; again: {string.Join(", ", failed)}");
        }

        return await Again(p, product, branch, tip, failed, $"the fix of #{red}", $"`{branch}`, with the fix", dir, step, w, logPath, ct);
    }

    // The failed tests run again at the checked-out tip of the branch: green cuts it, red files the red
    // again. Null when the tests are gone by those names, and the cut goes the whole way on main's head.
    async Task<JobOutcome?> Again(string p, string product, string branch, string tip, IReadOnlyList<string> failed, string what, string where, string dir, JobStep step, TextWriter w, string logPath, CancellationToken ct)
    {
        var unpublished = ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry);
        var version = unpublished is null ? await NextVersion(p, dir, step, w, ct) : null;
        var result = await Suite(product, Filter(failed), dir, step, w, ct, version);
        // A filter that matches nothing (the tests were renamed or removed) passes on nothing.
        if (result.Output.Contains("No test matches the given testcase filter", StringComparison.Ordinal))
        {
            await w.WriteLineAsync("the failed tests are gone by those names — the whole suite on main's head");
            await Shell.Git(ct, dir, "checkout", "-q", "--detach", "origin/main");
            return null;
        }
        var green = result.ExitCode == 0;
        await Repo.SetStatus(tip, Markers.SuiteContext(p), green ? "success" : "failure", $"{product}'s failed tests {(green ? "green" : "red")} again on {branch}, on {ctx.Options.Machine}", ct);
        if (!green)
        {
            await ReportRed(product, tip, where, result.TimedOut ? $"passed {step.Minutes} min" : "red", result.Output, logPath, dir: dir, timedOut: result.TimedOut);
            return new JobOutcome($"{what} is still red on {branch}", Failed: true);
        }
        if (version is not null) return await Publish(p, product, version, tip, dir, step, w, $"{what} green on {branch} at {tip[..8]}", ct);
        await w.WriteLineAsync($"{Item.Workflow} cuts it, not this machine: {unpublished}");
        await Repo.Dispatch(Item.Workflow!, new { tested_sha = tip }, ct);
        return new JobOutcome($"{what} green on {branch} at {tip[..8]} — {Item.Workflow} dispatched");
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
        await Repo.Dispatch(Item.Workflow!, new { tested_sha = green }, ct);
        return new JobOutcome($"{summary}; {Item.Workflow} dispatched on the last green, {green[..8]}", Failed: true);
    }

    // One story per product: a new red comments on the open one (and sends it back to Analyze when it
    // had been judged fixed); with none open, a new one is born with the red labels in Analyze, and a
    // rehearsal's wears Labels.Rehearsal beside them. Either way the analyst sorts its failed tests
    // (RedTriage) before any fix is built. Either wears the area of the QA product of that name, so QA reads the red's product from it; a check
    // no product names wears none. The comment carries the failed tests' names, which the fix's run
    // reads back, and under them what each said (GateJob.Detail), with `dir`, the run's checkout, taken out.
    // A run out of time with nothing red says so instead, naming the test projects it left unfinished.
    internal Task ReportRed(string product, string sha, string where, string why, string output, string logPath, bool rehearsal = false, string dir = "", bool timedOut = false)
    {
        return ReportRed(ctx, product, sha, where, why, output, logPath, rehearsal, dir, timedOut);
    }

    internal static async Task ReportRed(JobContext ctx, string product, string sha, string where, string why, string output, string logPath, bool rehearsal = false, string dir = "", bool timedOut = false)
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
        body += $"\n{FailedMarker} {string.Join('|', FailedIn(failed))} -->";
        var area = Labels.AreaOf(ctx.Options.Products.Values, product);
        if (await ctx.Board.FindOpen(title, []) is { } n)
        {
            await ctx.Board.Comment(n, body);
            if (area is not null && !(await ctx.Board.Labels(n)).Contains(area)) await ctx.Board.AddLabels(n, area);
            var stage = await ctx.Board.StageOf(n);
            if (Stages.Landed.Contains(stage)) await ctx.Board.SetStage(n, Stages.Analyze);
            return;
        }
        var created = await ctx.Board.CreateStory(title, body, [.. ctx.Options.RedLabels, .. area is null ? [] : new[] { area }, .. rehearsal ? [Labels.Rehearsal] : Array.Empty<string>()]);
        await ctx.Board.SetStage(created, Stages.Analyze);
    }

    internal const string FailedMarker = "<!-- harness:failed";

    // The tests a red story's newest red failed: its newest comment that carries the marker, else its
    // body (the first red, which the analysis rewrites quoting it). Null when neither names any.
    internal static IReadOnlyList<string>? FailedOf(IEnumerable<Board.StoryComment> comments, string body)
    {
        return comments.Where(c => c.Body.Contains(FailedMarker, StringComparison.Ordinal))
            .OrderBy(c => c.At).Select(c => FailedIn(c.Body)).LastOrDefault(f => f.Count > 0)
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

    // A fix built on the branch itself (DevJob) is there already, as its PR's squash: the commits past
    // `bas` to the checked-out head that squash one of these PRs, the ones carried from main left out.
    internal static async Task<IReadOnlyList<string>> LandedOn(string dir, string bas, IReadOnlyCollection<int> prs)
    {
        return FixesIn(await Shell.Git(dir, "log", "--reverse", "--invert-grep", "--grep=cherry picked from commit", "--format=%H %s", $"{bas}..HEAD"), prs);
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

    internal static string Filter(IReadOnlyList<string> names)
    {
        return string.Join('|', names.Select(n => $"FullyQualifiedName~{n}"));
    }

    [GeneratedRegex(@"^[\s>]*Failed ([\w.]+)", RegexOptions.Multiline)] private static partial Regex FailedLine();
    [GeneratedRegex(@"\(#(\d+)\)$")] private static partial Regex SquashOf();
}
