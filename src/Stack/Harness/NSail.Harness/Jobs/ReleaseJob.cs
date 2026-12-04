// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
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
// A red suite still releases the last sha the suite passed, unless the product's last tag
// already holds it, and files the red as the product's one red-suite story, born with the red labels
// and Ready: the crew fixes it on the newest release branch (DevJob), and the fix goes back to main by
// the branch's merge-back PR (MergeBack). When that fix merges on the branch — or a fix of it lands on
// main (a pin's, or the commits its analysis names), and is carried to the branch cherry-picked, so
// main's newer work stays out of the cut — only the tests that failed run again: green cuts the branch,
// red sends the story back to Ready with what still fails. A branch, a list or a pick that is not
// there falls back to the whole suite on main's head.
// Its verdicts live on the commits: the day's cut tried and the suite's word, as commit statuses.
// A worker that names no Workflow is a check: its suite (the repository's integration tests, or a
// suite of its own) runs on main's head with no branch, its red files the same story under the
// check's name, and its green — nothing ships to say so — closes that story once the head holds the
// fix. A worker that Needs a check cuts where the check's newest verdict stands green, wherever main
// has moved to since, and waits while there is none; a red fix's cut that green is no place for
// asks for the check on main's head, and the loop runs it (HarnessLoop.AwaitedChecks).
public sealed partial class ReleaseJob(WorkItem item, JobContext ctx) : IJob
{
    public WorkItem Item { get; } = item;

    // What a planned cut of the round says of itself: a hand's and a red fix's say otherwise.
    public const string DaysCut = "the day's cut";

    // How many release branches of a product are kept; older ones are deleted when a new one opens.
    const int BranchesKept = 3;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var p = Item.Product!;
        var step = ctx.StepOf(Item);
        var product = step.Worker.Product ?? char.ToUpperInvariant(p[0]) + p[1..];

        var dir = await ctx.Workspace.Prepare(slot);
        await using var w = new StreamWriter(logPath, append: true) { AutoFlush = true };
        await ctx.Workspace.Fetch(dir, prune: true, $"+refs/tags/{p}/*:refs/tags/{p}/*", $"+refs/heads/{BranchPrefix(p)}*:refs/remotes/origin/{BranchPrefix(p)}*");
        var head = await Shell.Git(dir, "rev-parse", "HEAD");
        // The plan this cut came from may be older than another harness's cut of the same round, ended
        // since: under the lock, the round's cut is read again before anything is claimed.
        if (Item.Story is null && Item.Why == DaysCut && step.Worker.When.Schedule is { } schedule
            && Conditions.LastFiring(schedule, DateTimeOffset.UtcNow) is { } fired
            && StatusMark.LastAt(await ctx.Repo.Statuses(ct: ct), Markers.CutContext(p)) is { } tried && tried >= fired)
        {
            return new JobOutcome($"{p}'s cut of this round was already tried — nothing to do", Idle: true);
        }
        // What the cut needs is read before anything is claimed or marked: a cut that only waited
        // leaves the day due.
        string? at = null;
        if (step.Worker.Needs is { } needs)
        {
            var said = StatusMark.Newest(await ctx.Repo.Statuses(ct: ct), Markers.SuiteContext(needs.ToLowerInvariant()));
            if (said is not { Ok: true }) return new JobOutcome($"{needs}'s suite {(said is null ? "has no verdict yet" : $"is red at {said.Sha[..8]}")} — {p}'s cut waits for its green", Idle: true);
            at = said.Sha;
        }
        // The claim keeps the fleet's other harnesses off the cut while this one works, renewed while
        // the job lives (a wait for a build turn has no bound); the cut mark, written once the cut
        // reached a verdict, keeps the day. A cut that threw lets go of the claim and leaves the day
        // due; one whose harness died is due again when its claim lapses.
        var held = Markers.HeldContext(p);
        await ctx.Repo.SetStatus(head, held, "failure", $"cut running on {ctx.Options.Machine}", ct);
        using var beating = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var beat = Beat(head, held, beating.Token);
        JobOutcome outcome;
        try
        {
            outcome = await Cut(p, product, step, dir, at ?? head, head, slot, w, logPath, ct);
        }
        catch
        {
            await EndBeat(beat, beating);
            await ctx.Repo.SetStatus(head, held, "success", $"cut let go on {ctx.Options.Machine}", CancellationToken.None);
            throw;
        }
        await EndBeat(beat, beating);
        await ctx.Repo.SetStatus(head, Markers.CutContext(p), "success", $"cut tried on {ctx.Options.Machine}", ct);
        await ctx.Repo.SetStatus(head, held, "success", $"cut let go on {ctx.Options.Machine}", ct);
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
                    await ctx.Repo.SetStatus(head, held, "failure", $"cut running on {ctx.Options.Machine}", ct);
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
        var marks = await ctx.Repo.Statuses(ct: ct);
        // The last release is the newest one published: a tag whose cut died before publishing holds
        // nothing that reached anyone, and read as released it would skip every later cut.
        var last = (await ctx.Repo.Releases(ct)).FirstOrDefault(r => r.Tag.StartsWith($"{p}/v", StringComparison.Ordinal))?.Tag;
        await w.WriteLineAsync($"== release {p} at {head[..8]} (last tag {last ?? "none"}) on {ctx.Options.Machine} slot {slot}");

        // A check presses nothing: no branch carries its fix, no paths make it worth running.
        var check = step.Worker.Workflow is null;
        if (Item.Story is { } red && HasSuite(step) && !check && await FixOnBranch(p, product, red, dir, step, w, logPath, ct) is { } carried) return carried;

        // A red fix that goes the whole way runs where the check stands green. A green older than the
        // fix would judge a commit without it, and one the suite already went red on has nothing new
        // to say: the cut asks for the check on main's head and waits for it.
        if (Item is { Story: { } story, Sha: { } fix } && step.Worker.Needs is { } needs && head != main
            && (!await ctx.Repo.Holds(head, fix, ct) || StatusMark.Newest(marks, Markers.SuiteContext(p)) is { Ok: false } stood && stood.Sha == head))
        {
            await ctx.Repo.SetStatus(main, Markers.AskedContext(needs.ToLowerInvariant()), "success", $"asked by {p}'s cut of #{story}'s fix on {ctx.Options.Machine}", ct);
            return new JobOutcome($"{needs}'s green at {head[..8]} is no place to cut the fix of #{story} — asked for its verdict on main's head", Idle: true);
        }

        if (step.Worker.Needs is not null && await Shell.Git(dir, "rev-parse", "HEAD") != head)
        {
            await Shell.Git(dir, "checkout", "-q", "--detach", head);
            await w.WriteLineAsync($"cutting at {head[..8]}, where {step.Worker.Needs}'s suite is green: main has moved on");
        }

        if (!check)
        {
            var pathsFile = step.Worker.Paths ?? throw new InvalidOperationException($"release {p} names no Paths");
            if (!File.Exists(Path.Combine(dir, pathsFile))) return new JobOutcome($"no {pathsFile}", Idle: true);
            if (last is not null)
            {
                var news = await Shell.Git(dir, ["log", "--format=%h", $"{last}..HEAD", "--", .. await Paths(dir, step, ct)]);
                if (news.Trim().Length == 0) return new JobOutcome($"nothing new for {p} since {last}", Idle: true);
            }
        }

        var unpublished = ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry);
        var version = check || unpublished is not null ? null : await NextVersion(p, dir, step, w, ct);

        var judged = false;
        if (HasSuite(step) && StatusMark.Newest(marks, Markers.SuiteContext(p)) is { } ran && ran.Sha == head)
        {
            if (!ran.Ok) return new JobOutcome($"the suite is already red at {head[..8]} — waits for a new head", Idle: true);
            judged = true;
            // A check's green is said again at each firing: the cuts that need it read a verdict of the day.
            if (check) await ctx.Repo.SetStatus(head, Markers.SuiteContext(p), "success", $"{product}'s suite still green on {ctx.Options.Machine}", ct);
        }
        else if (HasSuite(step))
        {
            var where = check ? "main's head" : $"main's head, on `{await OpenBranch(p, dir, w)}`";
            var result = await Suite(product, null, dir, step, w, ct, version);
            var why = result.ExitCode == 0 ? "green" : result.TimedOut ? $"passed {step.Minutes} min" : "red";
            await ctx.Repo.SetStatus(head, Markers.SuiteContext(p), result.ExitCode == 0 ? "success" : "failure", $"{product}'s suite {why} on {ctx.Options.Machine}", ct);
            if (result.ExitCode != 0)
            {
                await ReportRed(product, head, where, why, result.Output, logPath);
                if (check) return new JobOutcome($"suite {why} at {head[..8]}", Failed: true);
                return await CutLastGreen(p, dir, last, StatusMark.Newest(marks, Markers.SuiteContext(p), ok: true)?.Sha, $"suite {why} at {head[..8]}", ct);
            }
            if (check && step.Worker.Publish is { } publish && await PublishOutput(publish, dir, head, w) is { } notPublished)
            {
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
        await w.WriteLineAsync($"{Item.Workflow} cuts it, not this machine: {unpublished}");
        await ctx.Repo.Dispatch(Item.Workflow!, new { tested_sha = head }, ct);
        return new JobOutcome($"suite green at {head[..8]} — {Item.Workflow} dispatched");
    }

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
    async Task<string> NextVersion(string p, string dir, JobStep step, TextWriter w, CancellationToken ct)
    {
        const StringSplitOptions lines = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        var tags = (await Shell.GitOut(dir, "tag", "--list", $"{p}/v*")).Split('\n', lines);
        var newest = ReleaseVersion.Last(p, tags);
        IReadOnlyList<string> subjects = newest is null ? []
            : (await Shell.GitOut(dir, ["log", "--format=%s", $"{newest}..HEAD", "--", .. await Paths(dir, step, ct)])).Split('\n', lines);
        var version = await ReleaseVersion.Next(p, tags, subjects, ctx.Names.Key, tag => ctx.Board.HasVersion(tag, ct));
        await w.WriteLineAsync($"version {version} ({ReleaseVersion.TagOf(p, version)}): after {newest ?? "no tag"}, {subjects.Count} commit(s) reaching {p} since");
        return version;
    }

    // The cut, on this machine: the product published once at the version, each image built and
    // pushed, then the tag and the release's page. The first step that fails ends it and fails the
    // cut, naming the step.
    async Task<JobOutcome> Publish(string p, string product, string version, string sha, string dir, JobStep step, TextWriter w, string summary, CancellationToken ct)
    {
        var tag = ReleaseVersion.TagOf(p, version);
        if (await Ship(p, product, version, tag, sha, dir, step, w, ct) is { } failed)
        {
            await w.WriteLineAsync($"{tag} not published: {failed}");
            return new JobOutcome($"{summary} — {tag} not published: {failed}", Failed: true);
        }
        return new JobOutcome($"{summary} — {tag} published");
    }

    // Null when everything shipped; else what failed.
    async Task<string?> Ship(string p, string product, string version, string tag, string sha, string dir, JobStep step, TextWriter w, CancellationToken ct)
    {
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
            var published = await ctx.Builder!.Publish(dir, project, version, output, env, Left(until), w, ct, ctx.Options.RunCodeAs);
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

        if (await Tagged(dir, ctx.Workspace.Guard, ctx.Workspace.Url, tag, sha, ctx.Options.CommitName, ctx.Options.CommitEmail, w, ct) is { } untagged) return untagged;
        try
        {
            await ctx.Repo.CreateRelease(tag, ct);
        }
        catch (ProviderException e)
        {
            return $"its images are pushed and the sha tagged, but the release's page was not published: {e.Message}";
        }
        await w.WriteLineAsync($"published {tag} at {sha[..8]}: {string.Join(", ", builds.Select(b => b.Reference))}");
        return null;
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
    async Task<string> OpenBranch(string p, string dir, TextWriter w)
    {
        var branch = $"{BranchPrefix(p)}{DateTimeOffset.UtcNow:yyyyMMdd}";
        await Shell.Git(dir, [.. ctx.Workspace.Guard, "push", "-q", "--force", ctx.Workspace.Url, $"HEAD:refs/heads/{branch}"]);
        await w.WriteLineAsync($"opened {branch}");
        // A push by address leaves no tracking ref, so the new branch joins the list here.
        var known = (await Branches(p, dir)).Append(branch).Distinct().OrderByDescending(b => b, StringComparer.Ordinal);
        foreach (var old in known.Skip(BranchesKept))
        {
            var gone = await Shell.Run("git", [.. ctx.Workspace.Guard, "push", "-q", ctx.Workspace.Url, "--delete", old], dir);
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
    // built on (DevJob). Null for any other story, or a product with no release branch yet.
    internal static async Task<string?> RedBranch(HarnessOptions options, string title, string dir)
    {
        foreach (var product in options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)).Select(w => w.Product).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (title == HarnessTexts.Fill(options.Texts.SuiteRedTitle, ("product", product))) return (await Branches(product.ToLowerInvariant(), dir)).FirstOrDefault();
        }
        return null;
    }

    // A green check's output, as the one commit of its branch: what the command wrote, in a repository
    // of its own so nothing of the checkout's history travels with it. Null once published, else why
    // not: the suite stays green, and its day is not run again for a publish that failed.
    async Task<string?> PublishOutput(PublishOptions publish, string dir, string head, TextWriter w)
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

            await Shell.Git(stage, "init", "-q");
            await Shell.Git(stage, "add", "-A");
            await Shell.Git(stage, "-c", $"user.name={ctx.Options.CommitName}", "-c", $"user.email={ctx.Options.CommitEmail}", "commit", "-q", "-m", $"{publish.Branch} at {head}");
            await Shell.Git(stage, [.. ctx.Workspace.Guard, "push", "-q", "--force", ctx.Workspace.Url, $"HEAD:refs/heads/{publish.Branch}"]);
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
                return await ctx.Run(command, args, dir, env, TimeSpan.FromMinutes(step.Minutes), w, ct, keep: GateJob.IsFailureLine, runsCode: true);
            }
            if (step.Worker.Integration) return await ctx.Builder!.Integration(dir, filter, env, TimeSpan.FromMinutes(step.Minutes), w, ct, ctx.Options.RunCodeAs);
            var suite = step.Worker.Suite!.Replace("{Product}", product, StringComparison.Ordinal);
            return await ctx.Builder!.Suite(dir, suite, filter, env, TimeSpan.FromMinutes(step.Minutes), w, ct, ctx.Options.RunCodeAs);
        }
        finally
        {
            ctx.Leases.Release(lease.Id);
        }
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
        var failed = (await ctx.Board.Comments(red, ct)).Where(c => c.Body.Contains(FailedMarker, StringComparison.Ordinal))
            .OrderBy(c => c.At).Select(c => FailedIn(c.Body)).LastOrDefault(f => f.Count > 0)
            ?? (FailedIn((await ctx.Board.Story(red, ct)).Body) is { Count: > 0 } first ? first : null);
        if (failed is null)
        {
            await w.WriteLineAsync($"#{red} names no failed tests — the whole suite on main's head");
            return null;
        }

        await Shell.Git(dir, "checkout", "-q", "--detach", $"origin/{branch}");
        var bas = await Shell.Git(dir, "merge-base", "HEAD", "origin/main");
        var picked = await Shell.Git(dir, "log", "--format=%B", $"{bas}..HEAD");
        // The story's fix on main past the branch: its own merges (a squash names its PR at the end of
        // its subject) and the commits its analysis named as already holding its work.
        var prs = (await ctx.Repo.PrsOf(red, "merged", ct)).Select(pr => pr.Number).ToList();
        // A fix merged in a pinned repository lands on main as the commit that moved the pin.
        var named = ctx.Markers.FixOf(await ctx.Board.Comments(red, ct), await ctx.Repo.Login(ct))?.Shas ?? [];
        if (await ctx.Repos.LandingOf(red, ct) is { } landing && !named.Contains(landing.Sha)) named = [.. named, landing.Sha];
        var fixes = FixesIn(await Shell.Git(dir, "log", "--reverse", "--format=%H %s", $"{bas}..origin/main"), prs, named)
            .Where(s => !picked.Contains($"cherry picked from commit {s}", StringComparison.Ordinal)).ToList();
        var landed = await LandedOn(dir, bas, prs);
        if (fixes.Count == 0 && landed.Count == 0)
        {
            await w.WriteLineAsync($"no commit of #{red} on main past {branch}, nor on it — the whole suite on main's head");
            await Shell.Git(dir, "checkout", "-q", "--detach", "origin/main");
            return null;
        }
        foreach (var fix in fixes)
        {
            var pick = await Shell.Run("git", ["-c", $"user.name={ctx.Options.CommitName}", "-c", $"user.email={ctx.Options.CommitEmail}", "cherry-pick", "-x", fix], dir);
            if (pick.ExitCode == 0) continue;
            await Shell.Run("git", ["cherry-pick", "--abort"], dir);
            await w.WriteLineAsync($"the fix {fix[..8]} does not apply on {branch}: {pick.Output.Trim()}");
            await Shell.Git(dir, "checkout", "-q", "--detach", "origin/main");
            await w.WriteLineAsync("the whole suite on main's head instead");
            return null;
        }
        var tip = await Shell.Git(dir, "rev-parse", "HEAD");
        if (fixes.Count > 0)
        {
            await Shell.Git(dir, [.. ctx.Workspace.Guard, "push", "-q", ctx.Workspace.Url, $"HEAD:refs/heads/{branch}"]);
            await w.WriteLineAsync($"carried {string.Join(", ", fixes.Select(f => f[..8]))} to {branch} at {tip[..8]}; again: {string.Join(", ", failed)}");
        }
        else
        {
            await w.WriteLineAsync($"#{red}'s fix merged on {branch} ({string.Join(", ", landed.Select(f => f[..8]))}), at {tip[..8]}; again: {string.Join(", ", failed)}");
        }

        var unpublished = ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry);
        var version = unpublished is null ? await NextVersion(p, dir, step, w, ct) : null;
        var result = await Suite(product, Filter(failed), dir, step, w, ct, version);
        // A filter that matches nothing (the tests were renamed or removed) passes on nothing.
        if (result.Output.Contains("No test matches the given testcase filter", StringComparison.Ordinal))
        {
            await w.WriteLineAsync("the failed tests are gone by those names — the whole suite on main's head");
            await Shell.Git(dir, "checkout", "-q", "--detach", "origin/main");
            return null;
        }
        var green = result.ExitCode == 0;
        await ctx.Repo.SetStatus(tip, Markers.SuiteContext(p), green ? "success" : "failure", $"{product}'s failed tests {(green ? "green" : "red")} again on {branch}, on {ctx.Options.Machine}", ct);
        if (!green)
        {
            await ReportRed(product, tip, $"`{branch}`, with the fix", result.TimedOut ? $"passed {step.Minutes} min" : "red", result.Output, logPath);
            return new JobOutcome($"the fix of #{red} is still red on {branch}", Failed: true);
        }
        if (version is not null) return await Publish(p, product, version, tip, dir, step, w, $"the fix of #{red} green on {branch} at {tip[..8]}", ct);
        await w.WriteLineAsync($"{Item.Workflow} cuts it, not this machine: {unpublished}");
        await ctx.Repo.Dispatch(Item.Workflow!, new { tested_sha = tip }, ct);
        return new JobOutcome($"the fix of #{red} green on {branch} at {tip[..8]} — {Item.Workflow} dispatched");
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
        await ctx.Repo.Dispatch(Item.Workflow!, new { tested_sha = green }, ct);
        return new JobOutcome($"{summary}; {Item.Workflow} dispatched on the last green, {green[..8]}", Failed: true);
    }

    // One story per product: a new red comments on the open one (and sends it back to Ready when it
    // had been judged fixed); with none open, a new one is born with the red labels and Ready. Either
    // wears the area of the QA product of that name, so QA reads the red's product from it; a check
    // no product names wears none. The comment carries the failed tests' names, which the fix's run
    // reads back.
    internal async Task ReportRed(string product, string sha, string where, string why, string output, string logPath)
    {
        var failed = GateJob.Failures(output);
        var title = HarnessTexts.Fill(ctx.Texts.SuiteRedTitle, ("product", product));
        var body = HarnessTexts.Fill(ctx.Texts.SuiteRed, ("product", product), ("why", why), ("sha", sha), ("where", where), ("failed", failed), ("log", logPath), ("machine", ctx.Options.Machine))
            + $"\n\n{ctx.Texts.Signature}";
        if (FailedIn(failed) is { Count: > 0 } names) body += $"\n{FailedMarker} {string.Join('|', names)} -->";
        var area = Labels.AreaOf(ctx.Options.Products.Values, product);
        if (await ctx.Board.FindOpen(title, []) is { } n)
        {
            await ctx.Board.Comment(n, body);
            if (area is not null && !(await ctx.Board.Labels(n)).Contains(area)) await ctx.Board.AddLabels(n, area);
            var stage = await ctx.Board.StageOf(n);
            if (Stages.Landed.Contains(stage)) await ctx.Board.SetStage(n, Stages.Ready);
            return;
        }
        var created = await ctx.Board.CreateStory(title, body, area is null ? [.. ctx.Options.RedLabels] : [.. ctx.Options.RedLabels, area]);
        await ctx.Board.SetStage(created, Stages.Ready);
    }

    internal const string FailedMarker = "<!-- harness:failed";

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
            && int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
            && prs.Contains(n);
    }

    internal static string Filter(IReadOnlyList<string> names)
    {
        return string.Join('|', names.Select(n => $"FullyQualifiedName~{n}"));
    }

    [GeneratedRegex(@"^[\s>]*Failed ([\w.]+)", RegexOptions.Multiline)] private static partial Regex FailedLine();
    [GeneratedRegex(@"\(#(\d+)\)$")] private static partial Regex SquashOf();
}
