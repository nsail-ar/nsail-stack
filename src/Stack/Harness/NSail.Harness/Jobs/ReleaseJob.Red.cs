// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// A product's red, taken to its cut in one turn: the job that finds it, or the next release job of the
// product when that one died, holds the red story's lock, its slot and one build turn to the end. Each step
// reads where the red stands off the board and the repository, never off this job's memory, so a red is
// taken from any point: its analysis (AnalyzeJob), its fix on a branch off the default one (DevJob), the
// fix's proof (GateJob with the red's named tests), its read (ReviewJob, when it must be) and merge, and the
// carry to the release branch that holds the red's commit, whose green cuts. The seats run as steps of this
// job (JobContext.Within), under its turn, and their events move the board as a planned job's do.
// It ends short of the cut four ways: the red closes on the default branch's green when no release branch
// holds its commit, or when the fix does not apply there; the fix is another repository's and waits for its
// pin; a screened path waits for a hand's word; or the job can go no further, and the red wears `hand`.
// The red wears `hand` too when a PR of it merged where no fix is read and none is open (Astray), and when
// the job still ends idle long after its fix merged (Waited).
public sealed partial class ReleaseJob
{
    // How many steps one job takes over a red: past it something moves the board back and forth.
    const int StepsMost = 60;

    // How many times one job lets the fix come back red before a hand reads why.
    const int RelitMost = 3;

    // The least a builder is given of what is left of the two hours: below it nothing builds and tests.
    const int VoyageLeast = 15;

    // Past this many failed cases a theory runs whole: a filter naming each says no more.
    const int CasesMost = 20;

    // How long after its fix merged a red's job may still end with nothing done: past it the wait is said
    // and a hand's.
    static readonly TimeSpan IdleMost = TimeSpan.FromMinutes(30);

    // The red this job works, once it has it.
    int? _red;
    // The fix this job landed on its own green: the default branch's proof is that one.
    bool _proved;
    // Whether the job shipped or dispatched a cut.
    bool _cut;
    int _steps;
    // Where this job last found the fix still red.
    string? _still;
    // Whether the red this job last found was its suite out of time.
    bool _late;
    // The fix the step at hand read on the default branch.
    Merge? _fix;

    // A red as the board says it: the tests and the theory cases its newest red failed, the commit that red
    // was found at, and when.
    sealed record Red(int Story, bool Open, string Stage, IReadOnlySet<string> Labels, IReadOnlyList<StoryComment> Comments, IReadOnlyList<string>? Failed, IReadOnlyList<string> Cases, string? At, DateTimeOffset Lit, string Login);

    async Task<Red> ReadRed(int story, CancellationToken ct)
    {
        var login = await Repo.Login(ct);
        var (_, body, open) = await ctx.Board.Story(story, ct);
        var comments = await ctx.Board.Comments(story, ct);
        var trusted = comments.Where(c => ctx.Markers.Wrote(c, login)).ToList();
        var failed = FailedOf(comments, body);
        return new Red(story, open, await ctx.Board.StageOf(story, ct), await ctx.Board.Labels(story, ct), comments, failed, CasesOf(trusted, body, failed ?? []),
            FoundAt(trusted, body), LitAt(comments, DateTimeOffset.MinValue, c => ctx.Markers.Wrote(c, login))!.Value, login);
    }

    // The red taken to its end. Found is what the job said of the suite that found it, null for a red an
    // earlier job left.
    async Task<JobOutcome> Mend(string p, string product, int red, JobStep step, int slot, TextWriter w, string logPath, string? found, CancellationToken ct)
    {
        if (!await ctx.Take(Item, red))
        {
            return found is null ? new JobOutcome($"#{red}'s lock is another job's", Idle: true) : new JobOutcome($"{found}; #{red}'s lock is another job's, which goes on with it", Failed: true, OutOfTime: _late);
        }
        _red = red;
        // A product another repository releases is fixed there.
        if (!ctx.Repos.IsDefault(Repo.Name) && ctx.Repos.OptionsOf(Repo).Label is { } route) await ctx.Board.AddLabels(red, route);
        // A first red is the story's body, which no comment dates: it is as old as the story.
        var filed = found is not null ? DateTimeOffset.UtcNow : (await ctx.Board.Stories(ct)).FirstOrDefault(i => i.Number == red)?.CreatedAt ?? DateTimeOffset.MinValue;
        JobOutcome? ended;
        try
        {
            ended = await Steps(p, product, red, filed, step, slot, w, logPath, ct);
        }
        finally
        {
            await Unlabel(red);
        }
        if (ended is null && _still is not null) return new JobOutcome(_still, Failed: true, OutOfTime: _late);
        if (ended is null) return found is null ? new JobOutcome($"#{red}: this harness runs no worker its next step needs", Idle: true) : new JobOutcome(found, Failed: true, OutOfTime: _late);
        return found is null ? await Waited(red, ended, ct) : ended with { Summary = $"{found}; {ended.Summary}", Idle = false };
    }

    // The labels a step's seat wears on the story come off however the job ends, but for a lost lock: they
    // are the other harness's then.
    async Task Unlabel(int red)
    {
        if (ctx.Lost(Item)) return;
        try
        {
            foreach (var label in (await ctx.Board.Labels(red)).Intersect([Labels.Claimed, Labels.Review, Labels.Analyzing, Labels.Halving]).ToList())
            {
                await ctx.Board.RemoveLabel(red, label);
            }
        }
        catch (ProviderException)
        {
            // The stale locks' sweep takes them off.
        }
    }

    // Null: the next step needs a worker this harness does not run.
    async Task<JobOutcome?> Steps(string p, string product, int red, DateTimeOffset filed, JobStep step, int slot, TextWriter w, string logPath, CancellationToken ct)
    {
        var tried = new List<string>();
        var sorted = false;
        var relit = 0;
        string? before = null;
        var said = "nothing moved it";
        for (var n = 0; n < StepsMost; n++)
        {
            ct.ThrowIfCancellationRequested();
            _fix = null;
            var r = await ReadRed(red, ct);
            if (r.Lit == DateTimeOffset.MinValue) r = r with { Lit = filed };
            if (!r.Open) return new JobOutcome($"#{red} is closed — nothing left of it", Idle: true);
            var landing = await RedLanding.Of(ctx.Repos, ctx.Board, ctx.Markers, red, r.Comments, r.Lit, r.Login, ct, Repo);
            _fix = landing.Fix;
            if (landing.Fix is { } fix)
            {
                if (await Carry(p, product, r, fix, step, slot, w, logPath, ct) is { } carried) return carried;
                tried.Add($"the fix `{fix.Sha[..8]}`, still red");
                (sorted, _proved, before) = (false, false, null);
                if (++relit >= RelitMost) return await Stopped(red, $"its fix came back red {relit} times", tried, ct);
                continue;
            }
            if (landing.Waits) return new JobOutcome($"#{red}'s fix is another repository's: it waits for the pin that carries it", Failed: true);
            if (r.Labels.Contains(Labels.Hand)) return new JobOutcome($"#{red} waits for a hand", Failed: true);
            if (r.Labels.Contains(Labels.Screened)) return new JobOutcome($"#{red} waits for a hand's `{Labels.AllowProtected}`", Failed: true);
            // The halving found the fix a pinned repository's, or the builder's ending asks the analysis: it answers first.
            var asked = r.Comments.Where(c => c.At >= r.Lit && ctx.Markers.Says(c, Markers.ElsewhereAsked, r.Login)).Select(c => c.At).DefaultIfEmpty().Max();
            var routed = r.Stage == Stages.Analyze && (PinCulprit(r) || asked != default);
            // The builder's `stalled` only routes the story, unless it was labeled again or held for a hand since.
            var routing = routed && r.Labels.Contains(Labels.Stalled) && (await ctx.Board.LabeledAt(red, [Labels.Stalled], ct)).GetValueOrDefault(Labels.Stalled) <= asked && !await ctx.Board.HeldForHand(red, ctx.Markers, r.Login, ct);
            if (new[] { Labels.Stalled, Labels.Ruling, Labels.Unwalkable, Labels.Blocked }.FirstOrDefault(l => r.Labels.Contains(l) && !(l == Labels.Stalled && routing)) is { } hold)
            {
                return await Stopped(red, $"its step ended with `{hold}` on it", tried, ct);
            }

            var capped = r.Lit > DateTimeOffset.MinValue && DateTimeOffset.UtcNow - r.Lit >= ReleaseAndon.Cap;
            var acted = r.Comments.Any(c => c.At >= r.Lit && ctx.Markers.Says(c, Markers.Capped, r.Login));
            var open = (await ctx.Repos.PrsOf(red, "open", ct)).ToList();
            var pr = open.FirstOrDefault(o => o.Repo == Repo.Name);
            // A PR of the red's still open may be the fix the default branch waits for.
            if (open.Count == 0 && landing.Astray is { } off && await Astray(r, off) is { } held) return held;
            if (pr is null && open.Count > 0) return new JobOutcome($"#{red}'s fix is another repository's PR #{open[0].Number}: it waits for the pin that carries it", Failed: true);

            JobOutcome? ran;
            // What the builder is sent to: its round's PR and head.
            (PrRef Pr, string Sha)? round = null;
            if (pr is not null && !routed)
            {
                var head = await Repo.Pr(pr.Number, ct);
                var bodies = ctx.Markers.Bodies(await Repo.Thread(pr.Number, ct), r.Login).ToList();
                var gate = Markers.GateAt(bodies, head.HeadSha, await Repo.Head(Repo.DefaultBranch, ct));
                var word = ctx.Markers.ReviewAt(bodies, head.HeadSha);
                var now = $"PR #{pr.Number} {head.HeadSha} {gate} {word} {bodies.Count} {r.Comments.Count} {r.Stage}";
                if (now == before) return new JobOutcome($"#{red}: PR #{pr.Number} stands — {said}", Idle: true);
                before = now;
                var reverts = r.Comments.Any(c => ctx.Markers.Says(c, Markers.Revert(head.HeadSha), r.Login));
                // A clean read whose merge was refused is back in Ready for a round; one still in Review lost its job before the merge.
                var bad = gate == CiState.Red || word is "findings" || word is "clean" && r.Stage != Stages.Review;
                if (gate is null)
                {
                    ran = await Prove(product, r, pr, head.HeadSha, step, slot, w, logPath, ct);
                    if (ran is null) return null;
                    tried.Add($"PR #{pr.Number} proved at `{head.HeadSha[..8]}`: {ran.Summary}");
                }
                else if (!bad && gate == CiState.Green)
                {
                    if (word == "approved" && ctx.WorkerOf(WorkKind.Review) is { } reader && !ctx.Options.Workers[reader].Merge)
                    {
                        return new JobOutcome($"#{red}: PR #{pr.Number} is approved and waits for a hand's merge", Idle: true);
                    }
                    ran = await Seat(WorkKind.Review, red, slot, w, logPath, i => new ReviewJob(i, ctx, History), ct, pr.Number, head.HeadSha);
                    if (ran is null) return null;
                    tried.Add($"PR #{pr.Number} read at `{head.HeadSha[..8]}`: {ran.Summary}");
                    _proved = ran.Event == "Clean";
                }
                else if (reverts)
                {
                    return await Stopped(red, $"the culprit's revert, PR #{pr.Number}, {(gate == CiState.Red ? "is red" : "does not land")}", tried, ct);
                }
                else if (capped)
                {
                    if (acted) return await Stopped(red, $"the two hours' revert did not land and PR #{pr.Number} is red", tried, ct);
                    if (await PastCap(p, product, r, step, slot, w, tried, ct) is { } over) return over;
                    continue;
                }
                else if (bad)
                {
                    round = (pr, head.HeadSha);
                    ran = null;
                }
                else
                {
                    return new JobOutcome($"#{red}: PR #{pr.Number} is red only where main is red — proved again once main moves", Idle: true);
                }
                if (round is null)
                {
                    if (ran!.QuotaUntil is not null) return ran;
                    said = ran.Summary;
                    continue;
                }
            }
            else
            {
                var now = $"{r.Stage} {r.Comments.Count} {string.Join(',', r.Labels.Order())}";
                if (now == before) return new JobOutcome($"#{red} stands in {r.Stage} — {said}", Idle: true);
                before = now;
                if (capped && !routed)
                {
                    if (acted) return await Stopped(red, "the two hours' revert did not land", tried, ct);
                    if (await PastCap(p, product, r, step, slot, w, tried, ct) is { } over) return over;
                    continue;
                }
                var triage = SortOf(r);
                if (r.Stage == Stages.Analyze || !sorted && r.Failed is not null && triage is null)
                {
                    if (r.Stage != Stages.Analyze) await ctx.Board.SetStage(red, Stages.Analyze, ct);
                    ran = await Seat(WorkKind.Analyze, red, slot, w, logPath, i => new AnalyzeJob(i, ctx, History), ct);
                    if (ran is null) return null;
                    tried.Add($"the analysis: {ran.Summary}");
                    sorted = true;
                    if (ran.QuotaUntil is not null) return ran;
                    said = ran.Summary;
                    continue;
                }
                if (triage?.Kind == RedTriage.None)
                {
                    if (PinCulprit(r))
                    {
                        return await Stopped(red, "its culprit moves a pin, and the analysis filed no part in the pinned repository", tried, ct);
                    }
                    if (await Halved(p, product, r, step, slot, w, tried, ct) is { } ended) return ended;
                    sorted = false;
                    continue;
                }
                if (triage?.Kind == RedTriage.Complex)
                {
                    if (await Reverted(r, triage, step, p, slot, tried, ct) is { } ended) return ended;
                    continue;
                }
            }

            if (r.Stage != Stages.Ready && round is null) await ctx.Board.SetStage(red, Stages.Ready, ct);
            var left = r.Lit == DateTimeOffset.MinValue ? int.MaxValue : (int)Math.Ceiling((r.Lit + ReleaseAndon.Cap - DateTimeOffset.UtcNow).TotalMinutes);
            ran = await Seat(WorkKind.Dev, red, slot, w, logPath, i => new DevJob(i, ctx, History), ct, round?.Pr.Number, round?.Sha, Math.Max(VoyageLeast, left));
            if (ran is null) return null;
            tried.Add($"a builder: {ran.Summary}");
            if (ran.QuotaUntil is not null) return ran;
            said = ran.Summary;
        }
        return await Stopped(red, $"{StepsMost} steps did not take it to its cut", tried, ct);
    }

    // Whether the halving found the red's culprit to move a pin: the analysis files the fix where it goes.
    bool PinCulprit(Red r)
    {
        return r.Comments.Any(c => c.At >= r.Lit && c.Body.Contains(Markers.PinCulpritPrefix, StringComparison.Ordinal) && ctx.Markers.Wrote(c, r.Login));
    }

    // The analysis's sort of the newest red, or none: an older one sorted another red.
    Triage? SortOf(Red r)
    {
        return r.Failed is { } failed && RedTriage.Of(r.Comments, c => ctx.Markers.Wrote(c, r.Login)) is { } triage && triage.At >= r.Lit
            && failed.All(f => triage.Tests.Any(t => t.Test == f)) ? triage : null;
    }

    // A worker's job run as a step of this one, and its events on the board as the loop would apply them.
    // Null when this harness runs no such worker.
    async Task<JobOutcome?> Seat(WorkKind kind, int red, int slot, TextWriter w, string logPath, Func<WorkItem, IJob> job, CancellationToken ct, int? pr = null, string? sha = null, int? minutes = null)
    {
        if (ctx.WorkerOf(kind) is not { } worker)
        {
            await w.WriteLineAsync($"== #{red}: no {kind} worker is enabled here");
            return null;
        }
        // The step's builds ask for no turn of their own (LaneEnv): this one is theirs.
        await Turn(ct);
        var item = new WorkItem(kind, red, pr, ReleaseAndon.Tier, "a step of its release job", Sha: sha, PrRepo: pr is null ? null : Repo.Name, Worker: worker);
        var word = kind.ToString().ToLowerInvariant();
        var log = $"{Path.ChangeExtension(logPath, null)}-{++_steps}-{word}.log";
        await w.WriteLineAsync($"== step {_steps} of #{red}: {word}, in {log}");
        using var within = ctx.Within(item, Item, minutes);
        var outcome = await job(item).Run(slot, log, ct);
        ctx.Seated(log, logPath);
        if (ctx.Lost(Item)) throw new OperationCanceledException(ct);
        var step = ctx.StepOf(item);
        var signature = step.Agent is { Signature.Length: > 0 } seat ? seat.Signature : ctx.Texts.Signature;
        foreach (var (evt, action) in JobEvents.Actions(Worker.ActionsOf(WorkerTypes.All[step.Worker.Type], step.Worker), outcome))
        {
            await JobEvents.Apply(ctx.Board, red, evt, action, signature, outcome.Report, ctx.Announced(item), ctx.Texts, ct);
        }
        if (ctx.Announced(item) is { Count: > 0 } unmade) await Lifts.Withdraw(ctx.Board, red, [.. unmade], ctx.Texts, ctx.Logs.CreateLogger("release"));
        await w.WriteLineAsync($"== step {_steps} of #{red}: {outcome.Summary}");
        return outcome;
    }

    // The fix's proof, as its PR's gate verdict: the red's tests on the default branch with the fix, then
    // what the gate would run for its diff.
    Task<JobOutcome?> Prove(string product, Red r, PrRef pr, string sha, JobStep step, int slot, TextWriter w, string logPath, CancellationToken ct)
    {
        return Seat(WorkKind.Gate, r.Story, slot, w, logPath, i => new GateJob(i, ctx) { Proof = Named }, ct, pr.Number, sha);

        async Task<(ShellResult, string, bool)> Named(string dir, TextWriter log, CancellationToken stop)
        {
            if (r.Failed is not { } failed) return (await Suite(product, null, dir, step, log, stop, keep: false), "", false);
            var (result, gone) = await RunFailed(product, r, dir, step, log, stop);
            if (result.ExitCode != 0 && !RanAny(result.Output)) return (result, HarnessTexts.Fill(ctx.Texts.NamedNone, ("tests", Tests(failed))), false);
            var there = failed.Except(gone).ToList();
            var said = new List<string>();
            if (there.Count > 0) said.Add(HarnessTexts.Fill(ctx.Texts.NamedRan, ("tests", Tests(there))));
            if (gone.Count > 0) said.Add(HarnessTexts.Fill(ctx.Texts.NamedGone, ("tests", Tests(gone))));
            return (result, string.Join(' ', said), gone.Count > 0);
        }
    }

    static string Tests(IEnumerable<string> names)
    {
        return string.Join(", ", names.Select(n => $"`{n}`"));
    }

    // The red's failed tests, a theory's failed cases alone where the suite runs them so, and the ones no
    // test runs by the name of. A Command's own runner is not asked for a case: only the repository's
    // builder is known to filter by display name, and a case it does not find runs with its whole theory.
    async Task<(ShellResult Result, IReadOnlyList<string> Gone)> RunFailed(string product, Red r, string dir, JobStep step, TextWriter w, CancellationToken ct, string? version = null)
    {
        var failed = r.Failed!;
        var cases = step.Command is null ? r.Cases : [];
        if (r.Cases.Count > cases.Count) await w.WriteLineAsync($"the suite runs no case of a theory alone: whole, {string.Join(", ", r.Cases.Select(TheoryOf).Distinct())}");
        var whole = failed.Except(cases.Select(TheoryOf)).ToList();
        var result = await Suite(product, Filter(whole, cases), dir, step, w, ct, version);
        var missing = cases.Where(c => !RanIn(result.Output, c)).Select(TheoryOf).Distinct().ToList();
        if (missing.Count > 0 && !result.TimedOut && (result.ExitCode == 0 || GateJob.AnyRed(result.Output) && RanAny(result.Output)))
        {
            await w.WriteLineAsync($"no case of it runs alone by its name: whole, {string.Join(", ", missing)}");
            var again = await Suite(product, Filter(missing), dir, step, w, ct, version);
            result = new ShellResult(result.ExitCode != 0 ? result.ExitCode : again.ExitCode, $"{result.Output}\n{again.Output}", again.TimedOut);
        }
        var gone = result.ExitCode != 0 && !RanAny(result.Output) ? []
            : RanAny(result.Output) ? failed.Where(f => !RanIn(result.Output, f)).ToList()
            : result.Output.Contains(NoMatch, StringComparison.Ordinal) ? failed : [];
        if (gone.Count > 0) await w.WriteLineAsync($"no test runs by the name of {string.Join(", ", gone)}");
        return (result, gone);
    }

    static readonly string[] Ends = ["Passed ", "Failed ", "Skipped "];

    // Whether a run's output names a test's end, whatever its color: the test itself or, by a theory's name, a case of it.
    internal static bool RanIn(string output, string test)
    {
        return output.Split('\n').Select(l => l.Trim()).Any(l => Ends.Any(e => l.StartsWith(e, StringComparison.Ordinal)
            && l.AsSpan(e.Length).StartsWith(test, StringComparison.Ordinal)
            && (l.Length == e.Length + test.Length || l[e.Length + test.Length] is ' ' or '(')));
    }

    static bool RanAny(string output)
    {
        return output.Split('\n').Select(l => l.Trim()).Any(l => Ends.Any(e => l.StartsWith(e, StringComparison.Ordinal) && l.Contains('.', StringComparison.Ordinal)));
    }

    internal static string TheoryOf(string @case)
    {
        var at = @case.IndexOf('(', StringComparison.Ordinal);
        return at < 0 ? @case : @case[..at];
    }

    // The failed cases of theories a run's output names, by display name; a theory with more than CasesMost runs whole.
    internal static IReadOnlyList<string> CasesIn(string output, string dir)
    {
        return GateJob.FailureSet(output, dir).Where(f => f.StartsWith("Failed ", StringComparison.Ordinal) && f.Contains('(', StringComparison.Ordinal) && f.EndsWith(')'))
            .Select(f => f["Failed ".Length..]).GroupBy(TheoryOf).Where(g => g.Count() <= CasesMost).SelectMany(g => g).ToList();
    }

    // The newest red's word where it left one: its own comment, else what the analysis kept of the first
    // red (AnalyzeJob.FoundAt), else the story's body.
    static T? Newest<T>(IReadOnlyList<StoryComment> comments, string body, Func<string, T?> read)
    {
        if (comments.Where(c => c.Body.Contains(FailedMarker, StringComparison.Ordinal)).OrderBy(c => c.At).LastOrDefault() is { } red) return read(red.Body);
        return comments.OrderByDescending(c => c.At).Select(c => read(c.Body)).FirstOrDefault(x => x is not null) ?? read(body);
    }

    static IReadOnlyList<string> CasesOf(IReadOnlyList<StoryComment> comments, string body, IReadOnlyList<string> failed)
    {
        var cases = Newest(comments, body, b => Markers.RedCasesOf(b) is { Count: > 0 } said ? said : null) ?? [];
        return cases.Where(c => failed.Contains(TheoryOf(c))).ToList();
    }

    // The commit a red was found at. A red that carries no marker says it in its words.
    internal static string? FoundAt(IReadOnlyList<StoryComment> comments, string body)
    {
        return Newest(comments, body, b => Markers.RedAtOf(b)
            ?? (b.Contains(FailedMarker, StringComparison.Ordinal) && RedSha().Match(b) is { Success: true } m ? m.Groups[1].Value : null));
    }

    // The slot at the default branch's tip, with the product's release branches and tags as the remote holds them.
    async Task<string> Fresh(string p, JobStep step, int slot)
    {
        var dir = await Workspace.Prepare(slot);
        await FetchCuts(p, step, dir);
        return dir;
    }

    Task FetchCuts(string p, JobStep step, string dir)
    {
        return Workspace.Fetch(dir, prune: true, $"+refs/tags/{step.Worker.TagPrefixOf(p)}v*:refs/tags/{step.Worker.TagPrefixOf(p)}v*", $"+refs/heads/{BranchPrefix(p)}*:refs/remotes/origin/{BranchPrefix(p)}*");
    }

    static async Task<bool> Holds(string dir, string head, string sha)
    {
        return (await Shell.Run("git", ["merge-base", "--is-ancestor", sha, head], dir)).ExitCode == 0;
    }

    // The product's newest release branch when it holds the red's commit: the one its fix is carried to.
    async Task<string?> HoldingBranch(string p, Red r, JobStep step, string dir)
    {
        return step.Worker.CarriesFixes && r.At is { } at && (await Branches(p, dir)).FirstOrDefault() is { } branch && await Holds(dir, $"origin/{branch}", at) ? branch : null;
    }

    // The fix on the default branch: proved there unless this job landed it on its own proof, then carried
    // to the release branch that holds the red's commit, whose failed tests' green cuts it. With no such
    // branch, or one it does not apply on, the red closes on the default branch's green. Null: red again.
    async Task<JobOutcome?> Carry(string p, string product, Red r, Merge fix, JobStep step, int slot, TextWriter w, string logPath, CancellationToken ct)
    {
        var red = r.Story;
        var dir = await Fresh(p, step, slot);
        var head = (await Shell.Git(ct, dir, "rev-parse", "HEAD")).Trim();
        if (!await Holds(dir, head, fix.Sha)) return new JobOutcome($"the default branch does not hold #{red}'s fix `{fix.Sha[..Math.Min(8, fix.Sha.Length)]}` yet", Idle: true);
        foreach (var label in new[] { Labels.Halving, Labels.Blocked }.Where(r.Labels.Contains)) await ctx.Board.RemoveLabel(red, label);
        if (!Stages.Landed.Contains(r.Stage)) await ctx.Board.SetStage(red, Stages.Merged, ct);

        // A check's output is what its command writes on main's own head: its proof on the fix's branch publishes none.
        var output = step.Worker.Workflow is null && !step.Worker.Ships ? step.Worker.Publish : null;
        if (!_proved || output is not null)
        {
            await w.WriteLineAsync($"#{red}'s fix on main at {head[..8]}; again: {(r.Failed is { } names ? string.Join(", ", names) : "the whole suite, for the red names no failed test")}");
            var result = r.Failed is null ? null : await RunFailed(product, r, dir, step, w, ct) is var (ran, gone) && gone.Count < r.Failed.Count ? ran : null;
            if (result is null)
            {
                if (r.Failed is not null) await w.WriteLineAsync("the failed tests are gone by those names — the whole suite on main's head");
                result = await Suite(product, null, dir, step, w, ct);
                await Repo.SetStatus(head, Markers.SuiteContext(p), result.ExitCode == 0 ? "success" : "failure", $"{product}'s suite {(result.ExitCode == 0 ? "green" : "red")} on main, with the fix, on {ctx.Options.Machine}", ct);
            }
            else if (result.ExitCode != 0)
            {
                await Repo.SetStatus(head, Markers.SuiteContext(p), "failure", $"{product}'s failed tests red again on main, on {ctx.Options.Machine}", ct);
            }
            if (result.ExitCode != 0)
            {
                _still = $"the fix of #{red} is still red on main at {head[..8]}";
                await ReportRed(product, head, "main's head, with the fix", result.TimedOut ? $"passed {step.Minutes} min" : "red", result.Output, logPath, dir: dir, timedOut: result.TimedOut, found: r.At);
                return null;
            }
            if (output is not null && await PublishOutput(output, dir, head, w, ct) is { } failed)
            {
                await Unpublished("its output", failed);
                return new JobOutcome($"the fix of #{red} green on main at {head[..8]}, its output not published: {failed}", Failed: true);
            }
        }

        if (Withheld is { } withheld)
        {
            await w.WriteLineAsync(withheld);
            return await Closed($"; {withheld}");
        }
        if (await HoldingBranch(p, r, step, dir) is not { } branch)
        {
            await w.WriteLineAsync($"no release branch of {p} holds the red's commit: nothing is carried or cut");
            return await Closed("");
        }
        // A day branch opened before the carry of an earlier line's fix landed does not hold it, and never will:
        // the red closes on the default branch's green, and the release is cut there by its own job.
        if (_asked is { } opens && await Lacks(opens, $"origin/{branch}", dir, ct) is { } lacks)
        {
            await w.WriteLineAsync($"{branch} does not hold the fix #{lacks.Story} merged into {lacks.Line}: nothing is carried to it or cut from it");
            return await Closed($"; {branch} does not hold the fix #{lacks.Story} merged into {lacks.Line}, and release #{opens.Issue.Number} is cut from {Repo.DefaultBranch}");
        }

        await Shell.Git(ct, dir, "checkout", "-q", "--detach", "-f", $"origin/{branch}");
        var bas = (await Shell.Git(ct, dir, "merge-base", "HEAD", $"origin/{Repo.DefaultBranch}")).Trim();
        var picked = await Shell.Git(ct, dir, "log", "--format=%B", $"{bas}..HEAD");
        // The story's fix on main past the branch: its own merges (a squash names its PR at the end of its
        // subject), the commits its analysis named, and the one that moved the pin of a fix made elsewhere.
        var prs = (await Repo.PrsOf(red, "merged", ct)).Select(pr => pr.Number).ToList();
        IReadOnlyCollection<string> named = [.. ctx.Markers.FixOf(r.Comments, r.Login)?.Shas ?? [], fix.Sha];
        var fixes = FixesIn(await Shell.Git(ct, dir, "log", "--reverse", "--format=%H %s", $"{bas}..origin/{Repo.DefaultBranch}"), prs, named)
            .Where(s => !picked.Contains($"cherry picked from commit {s}", StringComparison.Ordinal)).ToList();
        foreach (var sha in fixes)
        {
            var pick = await Shell.Run("git", ["-c", $"user.name={ctx.Options.CommitName}", "-c", $"user.email={ctx.Options.CommitEmail}", "cherry-pick", "-x", sha], dir);
            if (pick.ExitCode == 0) continue;
            var unmerged = await Shell.GitOut(dir, "-c", "core.quotePath=false", "diff", "--name-only", "--diff-filter=U");
            // The branch holds the same change already: there is nothing of this commit to take.
            if (unmerged.Trim().Length == 0 && (await Shell.Git(ct, dir, "status", "--porcelain", "--untracked-files=no")).Trim().Length == 0
                && (await Shell.Run("git", ["cherry-pick", "--skip"], dir)).ExitCode == 0) continue;
            await Shell.Run("git", ["cherry-pick", "--abort"], dir);
            var why = $"`{sha[..8]}`: {CulpritRevert.Conflicts(unmerged, pick.Output)}";
            await w.WriteLineAsync($"the fix does not apply on {branch} ({why}): that release is skipped");
            await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.CarryRefused, ("branch", branch), ("why", why))} {ctx.Texts.Signature}");
            return await Closed($"; it does not apply on {branch}, whose release is skipped");
        }
        var tip = (await Shell.Git(ct, dir, "rev-parse", "HEAD")).Trim();
        if (fixes.Count > 0) await Shell.Git(ct, dir, [.. Workspace.Guard, "push", "-q", Workspace.Url, $"HEAD:refs/heads/{branch}"]);
        await w.WriteLineAsync($"{(fixes.Count > 0 ? $"carried {string.Join(", ", fixes.Select(f => f[..8]))} to" : $"#{red}'s fix is already on")} {branch}, at {tip[..8]}; again: {(r.Failed is { } on ? string.Join(", ", on) : "the whole suite")}");
        return await Again(p, product, r, branch, tip, dir, step, w, logPath, ct);

        async Task<JobOutcome> Closed(string rest)
        {
            var open = await CloseFixedRed(product, head, dir, fix, ct) ?? ((await ctx.Board.Story(red, ct)).Open ? red : null);
            return new JobOutcome($"the fix of #{red} green on main at {head[..8]}{rest}{(open is { } n ? $"; could not close #{n}" : $" — #{red} closed")}", Failed: open is not null);
        }
    }

    // The failed tests at the checked-out tip of the branch, the whole suite when it holds none by those
    // names: green cuts it; red is said on the story, and null.
    async Task<JobOutcome?> Again(string p, string product, Red r, string branch, string tip, string dir, JobStep step, TextWriter w, string logPath, CancellationToken ct)
    {
        var what = $"the fix of #{r.Story}";
        var (version, numberless) = await VersionOf(p, dir, step, w, ct);
        if (numberless is not null) return new JobOutcome($"{what} waits on {branch}: {numberless}", Idle: true);
        ShellResult? result = null;
        if (r.Failed is { } failed)
        {
            (result, var gone) = await RunFailed(product, r, dir, step, w, ct, version);
            if (gone.Count == failed.Count) result = null;
        }
        if (result is null)
        {
            await w.WriteLineAsync($"no failed test to run by its name on {branch}: its whole suite");
            result = await Suite(product, null, dir, step, w, ct, version, keep: false);
        }
        var green = result.ExitCode == 0;
        await Repo.SetStatus(tip, Markers.SuiteContext(p), green ? "success" : "failure", $"{product}'s failed tests {(green ? "green" : "red")} again on {branch}, on {ctx.Options.Machine}", ct);
        if (!green)
        {
            _still = $"the fix of #{r.Story} is still red on {branch} at {tip[..8]}";
            await ReportRed(product, tip, $"`{branch}`, with the fix", result.TimedOut ? $"passed {step.Minutes} min" : "red", result.Output, logPath, dir: dir, timedOut: result.TimedOut);
            return null;
        }
        return await CutBranch(p, product, version, tip, dir, step, w, $"{what} green on {branch} at {tip[..8]}", ct);
    }

    // The checked-out tip of a release branch, green: published from this machine at the version its suite
    // was built at, or dispatched when this machine ships nothing.
    async Task<JobOutcome> CutBranch(string p, string product, string? version, string tip, string dir, JobStep step, TextWriter w, string summary, CancellationToken ct)
    {
        if (await Overtaken(tip, dir, ct) is { } overtaken) return overtaken;
        _cut = true;
        if (version is not null) return await Publish(p, product, version, tip, dir, step, w, summary, ct);
        await w.WriteLineAsync($"{Item.Workflow} cuts it, not this machine: {ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry)}");
        await Press(tip, ct);
        return new JobOutcome($"{summary} — {Item.Workflow} dispatched");
    }

    // A PR of the red's merged into another branch than the default one, with no fix there and no PR of it
    // open: no merge is coming, so it is said once for that PR and the red waits for a hand. Null once said:
    // a hand lifted it, and the red goes on as one with no fix.
    async Task<JobOutcome?> Astray(Red r, PrRef off)
    {
        var marker = Markers.RedAstray(off.Number);
        if (r.Comments.Any(c => c.At >= r.Lit && ctx.Markers.Says(c, marker, r.Login))) return null;
        var said = HarnessTexts.Fill(ctx.Texts.RedAstray, ("pr", off.Number), ("base", off.Base), ("default", Repo.DefaultBranch), ("key", ctx.Names.Key), ("story", r.Story));
        // The label first: the marker with no `hand` beside it reads as a hand's lift.
        await ctx.Board.AddLabels(r.Story, Labels.Hand);
        await ctx.Board.Comment(r.Story, $"{said} {ctx.Texts.Signature}\n{marker}");
        return new JobOutcome($"#{r.Story}'s fix, PR #{off.Number}, merged into {off.Base} and not into {Repo.DefaultBranch} — a hand's", Failed: true);
    }

    // An idle ending with the fix merged for IdleMost waits for nothing the job knows will come: the red
    // wears `hand`, and the ending's own reason is said once on it.
    async Task<JobOutcome> Waited(int red, JobOutcome ended, CancellationToken ct)
    {
        if (!ended.Idle || _fix is not { } fix || DateTimeOffset.UtcNow - fix.At < IdleMost) return ended;
        var marker = Markers.RedIdle(ended.Summary);
        var login = await Repo.Login(ct);
        if (!(await ctx.Board.Comments(red, ct)).Any(c => ctx.Markers.Says(c, marker, login)))
        {
            var said = HarnessTexts.Fill(ctx.Texts.RedIdle, ("minutes", (int)(DateTimeOffset.UtcNow - fix.At).TotalMinutes), ("why", ended.Summary));
            await ctx.Board.Comment(red, $"{said} {ctx.Texts.Signature}\n{marker}");
        }
        await ctx.Board.AddLabels(red, Labels.Hand);
        return new JobOutcome($"{ended.Summary} — {(int)IdleMost.TotalMinutes} min past its merge: a hand's", Failed: true);
    }

    // The job can go no further: said once on the red, which waits for a hand.
    async Task<JobOutcome> Stopped(int red, string why, IReadOnlyList<string> tried, CancellationToken ct)
    {
        var list = tried.Count == 0 ? "nothing yet." : $"\n{string.Join('\n', tried.Select(t => $"- {t}"))}";
        await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.RedStopped, ("why", why), ("tried", list))} {ctx.Texts.Signature}");
        await ctx.Board.AddLabels(red, Labels.Hand);
        return new JobOutcome($"#{red}: {why} — a hand's", Failed: true);
    }
}
