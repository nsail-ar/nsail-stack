// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.Builds;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// One builder per story, up to an open PR: the story is named by the planner, the harness lays the
// round's branch and the story's dossier in the slot, the builder codes, builds and commits, and
// leaves its ending in .voyage/out/ — a PR's words, a ruling, a hand-off, a wall. The builder holds no
// token and pushes nothing: the harness pushes what it committed and acts on its ending, and the
// gate decides what follows. A pin's red story is built on the pin's branch (PinBumps.Hold); a release's, on
// the default branch, by the release job that holds it (ReleaseJob.Mend).
public sealed class DevJob(WorkItem item, JobContext ctx, JobHistory history) : IJob
{
    const string Voyage = ".voyage";

    // The turns a voyage's seat has, its returns included.
    const int SeatTurns = 300;

    // How often a voyage's seat is sent back to a red of its repository's guards; past it the push goes up red.
    const int GuardReturns = 2;

    // How long a machine that gave a voyage no build turn leaves its story to the others.
    internal static readonly TimeSpan TurnlessHold = TimeSpan.FromHours(2);

    // What a job stopped while its guards judged has to deliver the ending its seat left: within what the
    // host's stop gives its running jobs to end (HarnessLoop.StopAsync).
    static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(45);

    // The branch the story's PR merges into when it is not the default one: a red pin's, or the line's of the
    // fix release the story belongs to. A fix already merged there is carried to the default branch instead.
    string? _onto;

    // What a carry's PR says it is: the fix of which story, from which merge into which line.
    string? _carry;

    // The merges into the line that carry brings, as its PR's description names them (Markers.Carried).
    string _carried = "";
    // The story's open PRs when the voyage claimed it: one opened since is another job's (ParallelBuild).
    IReadOnlySet<(string Repo, int Number)> _openAtClaim = new HashSet<(string, int)>();
    // Whether this voyage's one `Markers.Sailed` comment is settled: said, or owed by no voyage.
    bool _sailed;
    // Whether the usage wall ended the voyage: its seat left no ending of its own.
    bool _walled;
    // Whether the voyage's push did not reach the remote as the push of the story's voyage before it did not.
    bool _undelivered;
    // Whether the job was stopped while the guards judged what its seat had ended on: no run of the seat was cut.
    bool _stoppedJudging;
    // Whether the usage wall ended a run the seat was sent back for: the ending delivered is an earlier run's.
    bool _returnWalled;

    public WorkItem Item { get; } = item;

    JobStep Step => ctx.StepOf(Item);

    AgentOptions Seat => Step.Agent!;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var n = Item.Story!.Value;
        var board = ctx.Board;
        var log = ctx.Logs.CreateLogger($"dev#{n}");

        var (title, body, open) = await board.Story(n, ct);
        if (!open) return new JobOutcome("closed — nothing to build", Idle: true);
        if (await board.Children(n, ct) > 0) return new JobOutcome("an epic — a spine is built through its children", Idle: true);

        // A name overrules holds, never the merge: a landed story out of Ready has nothing to build.
        var stage = await board.StageOf(n, ct);
        if (stage != Stages.Ready && await Landed(n, null, ct))
        {
            await board.RemoveLabel(n, Labels.Claimed);
            await ctx.Fire(Item, "Landed", n, log, ct);
            return new JobOutcome("already landed", Idle: true);
        }

        var labels = await board.Labels(n, ct);
        var model = ctx.ModelOf(labels, Seat);

        // A new voyage on a story no analysis shaped, whose body names a blocker in words, waits for it as if
        // the board linked it: the link is made, and the story held while the blocker is open. An analysis
        // files its own (`waits.txt`): what a hand takes off after it stays off.
        if (Item.Pr is null && (await RefineryComment(n, ct)).Length == 0)
        {
            var waiting = await WrittenBlockers.Link(board, n, body, ctx.Names.Key, ct, ctx.Repos);
            if (waiting.Count > 0)
            {
                await board.RemoveLabel(n, Labels.Claimed);
                return new JobOutcome($"waits on {string.Join(", ", waiting.Select(w => $"#{w}"))} — linked and blocked", Idle: true);
            }
        }

        // A story another harness stalled for these deaths is the analysis's. The labels are read again
        // after the thread: the stamp labels before it says, and the read above may predate both.
        var (tries, stamped) = await DeadVoyages(ctx, n, ct);
        if ((stamped || tries >= 2) && (await board.Labels(n, ct)).Contains(Labels.Stalled))
        {
            await board.RemoveLabel(n, Labels.Claimed);
            return new JobOutcome("already stalled — the analysis's", Idle: true);
        }
        if (tries >= 2)
        {
            await board.AddLabels(n, Labels.Stalled);
            await board.RemoveLabel(n, Labels.Claimed);
            await board.Comment(n, $"{Said(HarnessTexts.Fill(ctx.Texts.TwoDeadVoyages, ("machine", ctx.Options.Machine)))}\n{Markers.DeadStalled}");
            await ctx.Fire(Item, "Stalled", n, log, ct);
            return new JobOutcome("two dead voyages — stalled", Idle: true);
        }

        // `no-carry` put on a story whose merge into its line waited for its carry is honoured then: that merge is
        // its landing, settled as it is said, and no seat runs. A QA bug since the merge is new work, built as any.
        // An open carry is closed with it, as it stands: a round asked for its red or its conflict mends nothing.
        if (ctx.Repos.Lined && labels.Contains(Labels.NoCarry) && await Waived(n, log, ct) is { } waived) return waived;

        // The story came back to Ready for its carry, and the code host's list of merged PRs does not show yet the
        // merge into the line the review said: read so, nothing is owed and a builder would be seated on work
        // already merged. The next pass asks again.
        if (Item.Pr is null && ctx.Repos.Lined && await Unlisted(n, ct) is { } unlisted)
        {
            await board.RemoveLabel(n, Labels.Claimed);
            return new JobOutcome($"waits for the code host to list PR #{unlisted}, merged into its line: its carry is made then", Idle: true);
        }

        // A fix of a line is built on the line's branch, made at the line's newest tag where a line cut before
        // has none: with neither on the remote there is nowhere to build it.
        var patch = await PatchOf(n, labels, ct);
        if (patch is not null && await ReleaseJob.LineOn(ctx.Workspace, ctx.Options, patch.Product, patch.Version, await ctx.Workspace.Tags(), ct) is null)
        {
            await board.RemoveLabel(n, Labels.Claimed);
            var login = await ctx.Repo.Login(ct);
            if (!(await board.Comments(n, ct)).Any(c => ctx.Markers.Says(c, Markers.LineMissing, login)))
            {
                await board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.LineMissing, ("version", patch.Version), ("branch", patch.Branch))} {ctx.Texts.Signature}\n{Markers.LineMissing}\n{Markers.Uncounted}");
            }
            return new JobOutcome($"waits for {patch.Branch}: the line of {patch.Version} has no branch, and no tag to make it at", Idle: true);
        }

        // The stage first, the lock after: a board that guards moves refuses one under a lock.
        await board.RemoveLabel(n, Labels.Review);
        await ctx.Fire(Item, "Started", n, log, ct);
        if (!labels.Contains(Labels.Claimed)) await board.AddLabels(n, Labels.Claimed);
        var claimedAt = DateTimeOffset.UtcNow;
        ctx.Leases.ForgetUnanswered(JobContext.HolderOf(Item));
        _openAtClaim = (await ctx.Repos.PrsOf(n, "open", ct)).Select(p => (p.Repo, p.Number)).ToHashSet();
        var axe = claimedAt.AddMinutes(Step.Minutes - 5);

        // The default repository's slot carries the prompt and the plugins; the round builds in the
        // repository its story lives in, in that repository's own checkout.
        var dir = await ctx.Workspace.Prepare(slot);
        // The prompt and the doctrine are main's, never the story branch's: a branch cut before a change
        // to them would hand the seat words for a world that no longer exists.
        var doctrine = await ctx.Workspace.PrepareDoctrine(slot);
        var repo = await RepositoryOf(n, labels, ct);
        var home = repo == ctx.Repo;
        var work = home ? dir : await ctx.WorkspaceOf(repo).Prepare(slot);
        var pr = Item.Pr is { } round ? await repo.Pr(round, ct) : null;
        await ReleaseJob.Sight(ctx.Repos, dir);
        var owed = pr is null && home ? await CarryOwed(n, labels, ct) : [];
        var branch = pr?.HeadRef ?? (owed.Count > 0 ? ctx.Names.CarryBranch(ctx.Repos.OptionsOf(repo).BranchPrefix, n) : ctx.Names.Branch(ctx.Repos.OptionsOf(repo).BranchPrefix, n));
        _onto = pr is not null ? (pr.Base.Length == 0 || pr.Base == repo.DefaultBranch ? null : pr.Base)
            : home ? await PinBumps.RedBranch(ctx, title, ct) ?? patch?.Branch : null;
        var fresh = pr is null && (owed.Count > 0 ? await Leftover(work, branch, owed[^1])
            : _onto is not null && ReleaseJob.IsLineBranch(_onto) && await BornOffItsLine(n, repo, work, branch, _onto, log, ct));
        var (startedAt, from) = await Checkout(work, branch, _onto is null ? ctx.WorkspaceOf(repo).Tip : $"origin/{_onto}", fresh);
        await Exclude(work, Voyage);
        var voyage = Path.Combine(work, Voyage);
        await ctx.Remove(voyage, ct);
        Directory.CreateDirectory(Path.Combine(voyage, "out"));

        // What a carry's PR says of the merges it settles, whichever voyage delivers it: kept work goes up with it too.
        if (owed.Count > 0)
        {
            _carry = HarnessTexts.Fill(ctx.Texts.CarryOf, ("story", ctx.Names.Ref(n)), ("branch", owed[^1].Base), ("picked", string.Join(", ", owed.Select(p => $"`{p.MergeSha![..8]}`"))),
                ("prs", string.Join(", ", owed.Select(p => $"#{p.Number}"))), ("default", repo.DefaultBranch));
            _carried = Markers.Carried(owed.Select(p => p.Number));
        }

        // A voyage the screen refused left its work and its ending on this machine: once a hand lifts the
        // screen, that work goes up as its builder left it, while the branch is still where it was built from.
        if ((await ScreenOf(ctx.Options, board, n)).Count == 0 && await Unkeep(work, branch, startedAt, await MergedOf(repo, n, ct)))
        {
            await File.AppendAllTextAsync(logPath, $"== {ctx.Names.Ref(n)} {title} — the screen lifted: the kept work is delivered, no seat runs{Environment.NewLine}", ct);
            // The refused voyage that built this work already said its end.
            _sailed = true;
            var delivered = await Deliver(n, title, repo, work, branch, startedAt, from, claimedAt, new AgentResult(0, false, null, false, null), log, ct);
            return delivered.Outcome(null);
        }

        // A fix merged into its line's branch goes to the default one as it merged there: picked, it needs no
        // seat, and its PR is the harness's. One that does not apply is a builder's, told why, and so is one
        // that touches a file the repository always has a carry read for (BuildOptions.CarryRead): the builder
        // goes on from the pick, or from what an earlier voyage left on the branch. The pick is onto the
        // default branch's tip, whatever that branch holds.
        if (owed.Count > 0)
        {
            var line = owed[^1].Base;
            var picks = string.Join(", ", owed.Select(p => $"`{p.MergeSha![..8]}`"));
            if (await CarryShut(n, repo, line, log, ct) is { } shut) return shut;
            var listed = await Listed(work, owed, ctx.Repos.OptionsOf(repo).Build?.CarryRead ?? []);
            var unsure = await NotSquashed(work, owed);
            var main = (await Shell.GitOut(work, "rev-parse", $"{ctx.Workspace.Tip}^{{commit}}")).Trim();
            var (head, refused) = await Pick(work, main, from, owed, ct);
            if (head == main)
            {
                // Said with each merge it settles: owed no more, a later merge into the line is carried on its own.
                await board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.CarryHeld, ("default", repo.DefaultBranch), ("branch", line), ("picked", picks))} {ctx.Texts.Signature}\n{_carried}");
                await board.RemoveLabel(n, Labels.Claimed);
                await ctx.Fire(Item, "Landed", n, log, ct);
                return new JobOutcome($"nothing to carry: {repo.DefaultBranch} already holds {picks}");
            }
            if (head is not null && listed.Count == 0 && unsure.Count == 0)
            {
                await File.AppendAllTextAsync(logPath, $"== {ctx.Names.Ref(n)} {title} — {picks} of {line} picked onto {repo.DefaultBranch}: no seat runs{Environment.NewLine}", ct);
                await File.WriteAllTextAsync(Path.Combine(voyage, "out", "pr.md"), $"{ctx.Names.Untitled(owed[^1].Title)}\n\n{ctx.Texts.CarryBody}", ct);
                _sailed = true;
                var carried = await Deliver(n, title, repo, work, branch, startedAt, main, claimedAt, new AgentResult(0, false, null, false, null), log, ct);
                // Said once the pick is on the remote under its PR: a push or a PR the code host refused says nothing,
                // and a head never read as the harness's pick is read as any PR.
                if (carried.Event is "Opened" or "Pushed") await board.Comment(n, $"{_carry} {ctx.Texts.CarryBody} {ctx.Texts.Signature}\n{Markers.Carry(head)}");
                return carried.Outcome(null);
            }
            // The branch an earlier voyage pushed holds that builder's carry: the pick does not replace it.
            if (head is not null && startedAt is not null && !fresh) await Shell.Git(ct, work, "reset", "-q", "--hard", from);
            var newest = owed[^1].MergeSha!;
            var marker = head is null ? Markers.CarryConflict(newest) : Markers.CarryRead(newest);
            var login = await ctx.Repo.Login(ct);
            if (!(await board.Comments(n, ct)).Any(c => ctx.Markers.Says(c, marker, login)))
            {
                var why = head is null
                    ? HarnessTexts.Fill(ctx.Texts.CarryConflict, ("branch", line), ("default", repo.DefaultBranch), ("why", refused!), ("carry", branch))
                    : HarnessTexts.Fill(ctx.Texts.CarryRead, ("branch", line), ("default", repo.DefaultBranch), ("picked", picks), ("carry", branch));
                var whole = unsure.Count == 0 ? "" : $" {HarnessTexts.Fill(ctx.Texts.CarryNotSquashed, ("branch", line), ("prs", string.Join(", ", unsure.Select(p => $"#{p.Number}"))))}";
                var files = listed.Count == 0 ? "" : $" {HarnessTexts.Fill(ctx.Texts.CarryListed, ("branch", line), ("files", string.Join(", ", listed.Select(f => $"`{f}`"))), ("note", ctx.Texts.CarryListedNote.Length > 0 ? $" {ctx.Texts.CarryListedNote}" : ""))}";
                await board.Comment(n, $"{why}{whole}{files} {ctx.Texts.Signature}\n{marker}");
            }
        }

        var dossier = new StoryDossier(ctx, history);
        await dossier.WriteTurn(n, voyage, Seat.Signature, ct, await new StoryCounts(ctx, history).ForBuilder(Item, n, title, tries, ct));
        var env = await ctx.LaneEnv(axe, Item, Step, ct);
        env["HARNESS_BASE_BRANCH"] = _onto ?? repo.DefaultBranch;
        if (!home) Beside(env, dir, voyage);
        await using (var w = new StreamWriter(logPath, append: true) { AutoFlush = true })
        {
            await w.WriteLineAsync($"== {ctx.Names.Ref(n)} {title} — {model} on {ctx.Options.Machine} slot {slot}, voyage {tries + 1}");
            await ctx.Prepare(doctrine, env, w, ct);
            if (home) await ctx.Prepare(work, env, w, ct, scriptsFrom: doctrine);
        }

        var prompt = await SeatPrompt.Read(doctrine, Seat, new Dictionary<string, string>
        {
            ["ISSUE"] = n.ToString(CultureInfo.InvariantCulture),
            ["REPO"] = ctx.Repo.Name,
            ["AXE_AT"] = $"{axe:HH:mm} UTC",
            ["BRANCH"] = branch,
            ["BASE"] = _onto ?? repo.DefaultBranch,
        }, ct);

        AgentResult result;
        try
        {
            var seat = new AgentRun(
                prompt, work, model,
                Access: AgentAccess.Builder,
                MaxTurns: SeatTurns,
                Timeout: TimeSpan.FromMinutes(Step.Minutes),
                Env: ctx.SeatEnv(env),
                LogPath: logPath,
                Marketplace: doctrine);
            var until = DateTimeOffset.UtcNow + seat.Timeout;
            result = await ctx.RunSeat(seat, ct, n);
            result = await Guarded(n, title, repo, seat, result, from, axe, until, log, ct);
        }
        catch
        {
            // A cancelled or crashed run of the seat, its first or one it was sent back for, never reaches Deliver:
            // the slot's next Prepare resets it. One that lost its lock pushes nothing: the story is another harness's.
            if (ctx.Lost(Item)) throw;
            try
            {
                await Rescue(n, repo, work, from, log, await ScreenOf(ctx.Options, ctx.Board, n));
            }
            catch (Exception e)
            {
                log.LogError(e, "#{Story}: the rescue push failed", n);
            }
            throw;
        }

        // A stop that came while the guards judged cut no seat: the voyage had ended, and its ending is delivered
        // as it would have been with no guards to wait for, in the time a stopped job has left.
        using var grace = new CancellationTokenSource();
        if (_stoppedJudging)
        {
            grace.CancelAfter(StopGrace);
            ct = grace.Token;
        }

        // A story closed while the seat ran (a red main's fixed by its green gate, on any machine) has
        // nothing to deliver: its work, its ending and its stage are left as they are. The quota wall
        // the seat met still stands.
        var quotaUntil = result.QuotaRefused ? result.QuotaUntil ?? DateTimeOffset.UtcNow.AddHours(1) : (DateTimeOffset?)null;
        if (!(await board.Story(n, ct)).Open)
        {
            await board.RemoveLabel(n, Labels.Claimed);
            return new JobOutcome("closed while the lane sailed — nothing delivered", Idle: true, QuotaUntil: quotaUntil);
        }

        var ending = await Deliver(n, title, repo, work, branch, startedAt, from, claimedAt, result, log, ct);
        if (!_sailed) await board.Comment(n, $"{(result.TurnsSpent ? $"{ctx.Texts.TurnsSpentFirst} " : "")}{HarnessTexts.Fill(ctx.Texts.VoyageEnded, ("machine", ctx.Options.Machine), ("outcome", ending.Summary))} {ctx.Texts.Signature}\n{Markers.Sailed}\n{Markers.SailedOnly}");
        return ending.Outcome(_walled || _returnWalled ? quotaUntil : null);
    }

    // The analyst's last comment on the story: the one signed by a seat an Analyze worker sits.
    async Task<string> RefineryComment(int n, CancellationToken ct)
    {
        var signatures = StoryDossier.AnalystSignatures(ctx.Options);
        if (signatures.Count == 0) return "";
        return (await ctx.Board.Comments(n, ct)).LastOrDefault(c => signatures.Any(s => c.Body.Contains(s, StringComparison.Ordinal)))?.Body ?? "";
    }

    // What the harness says about a voyage on the story: marked, so the next voyage can count them, with
    // when it started when it sailed.
    string Said(string text, DateTimeOffset? from = null)
    {
        return $"{text} {ctx.Texts.Signature}\n{Markers.Voyage}{(from is { } at ? $"\n{Markers.VoyageFrom(at)}" : "")}";
    }

    // The fix release a new voyage builds the story for (ReleaseIssues.PatchOf), in the default repository: the
    // voyage starts from its line's branch and its PR merges into it. Null for any other story, while a
    // merge of the story into a line's branch is owed to the default branch (that voyage is the carry), and
    // with no line's work known in the repository (RepositorySet.Lined): the board is not read for it.
    async Task<PatchRelease?> PatchOf(int n, IReadOnlySet<string> labels, CancellationToken ct)
    {
        if (Item.Pr is not null || !ctx.Repos.Lined || await ReleaseIssues.PatchOf(ctx.Board, ctx.Repo, ctx.Options, n, ct) is not { } patch) return null;
        if (await RepositoryOf(n, labels, ct) != ctx.Repo) return null;
        return (await CarryOwed(n, labels, ct)).Count > 0 ? null : patch;
    }

    // The story's newest carry, closed by a hand with no merge: the harness does not open it again. The story takes
    // `hand`, said once per PR; a hand that lifts the label asks for the carry again.
    async Task<JobOutcome?> CarryShut(int n, IRepository repo, string line, ILogger log, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        var comments = (await ctx.Board.Comments(n, ct)).Where(c => ctx.Markers.Wrote(c, login)).ToList();
        if (comments.Select(c => Markers.CarryPrIn(c.Body)).LastOrDefault(pr => pr is not null) is not { } number) return null;
        if (comments.Any(c => c.Body.Contains(Markers.CarryShut(number), StringComparison.Ordinal))) return null;
        var carry = await repo.Pr(number, ct);
        if (carry.Open || carry.Merged) return null;
        await ctx.Board.AddLabels(n, Labels.Hand);
        await ctx.Board.RemoveLabel(n, Labels.Claimed);
        await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.CarryShut, ("default", repo.DefaultBranch), ("pr", number), ("branch", line))} {ctx.Texts.Signature}\n{Markers.CarryShut(number)}\n{Markers.Uncounted}");
        await ctx.Fire(Item, "Unfinished", n, log, ct);
        return new JobOutcome($"the carry, PR #{number}, was closed with no merge — held for a hand", Idle: true);
    }

    // The PR the harness said merged into the story's line (Markers.LineMerged) that the code host's merged PRs of
    // the story do not list yet; null where they list every one.
    async Task<int?> Unlisted(int n, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        var said = (await ctx.Board.Comments(n, ct)).Where(c => ctx.Markers.Wrote(c, login)).SelectMany(c => Markers.LineMergedIn(c.Body)).ToList();
        if (said.Count == 0) return null;
        var listed = (await ctx.Repo.PrsOf(n, "merged", ct)).Select(pr => pr.Number).ToHashSet();
        return said.Where(pr => !listed.Contains(pr)).Select(pr => (int?)pr).FirstOrDefault();
    }

    async Task<JobOutcome?> Waived(int n, ILogger log, CancellationToken ct)
    {
        // An open PR that is no carry is the story's own work, built as any.
        var open = await ctx.Repos.PrsOf(n, "open", ct);
        if (open.Any(pr => pr.Repo != ctx.Repo.Name || !ctx.Names.IsCarry(pr.Head) || !pr.OntoDefault(ctx.Repo.DefaultBranch))) return null;
        if (Item.Pr is { } round && open.All(pr => pr.Number != round)) return null;
        var owed = await Carries.Owed(ctx.Repos, ctx.Board, ctx.Markers, ctx.Names, n, ct);
        if (owed.Count == 0) return null;
        var login = await ctx.Repo.Login(ct);
        var comments = (await ctx.Board.Comments(n, ct)).Where(c => ctx.Markers.Says(c, WorkerTypes.QaBugMarker, login) || !c.Body.Contains(WorkerTypes.QaBugMarker, StringComparison.Ordinal)).ToList();
        if (Landing.Evidence([], [owed[^1]], 0, comments, WorkerTypes.QaBugMarker) is null || await Carries.Waived(ctx, n, ct) is not { } settled) return null;
        foreach (var carry in open)
        {
            await ctx.Repo.ClosePr(carry.Number, $"{HarnessTexts.Fill(ctx.Texts.CarryClosed, ("story", ctx.Names.Ref(n)), ("default", ctx.Repo.DefaultBranch))} {ctx.Texts.Signature}", ct);
        }
        await ctx.Board.Comment(n, settled);
        await ctx.Board.RemoveLabel(n, Labels.Claimed);
        await ctx.Fire(Item, "Landed", n, log, ct);
        return new JobOutcome($"{Labels.NoCarry}: its merge into {owed[^1].Base} is its landing");
    }

    // The story's merges into a line's branch that the default branch is still owed (Carries): what its next
    // voyage carries there. None for a story that wears `no-carry`.
    async Task<IReadOnlyList<PrRef>> CarryOwed(int n, IReadOnlySet<string> labels, CancellationToken ct)
    {
        return labels.Contains(Labels.NoCarry) ? [] : await Carries.Owed(ctx.Repos, ctx.Board, ctx.Markers, ctx.Names, n, ct);
    }

    // The files the merges change that match one of the globs, as the line holds them.
    static async Task<IReadOnlyList<string>> Listed(string work, IReadOnlyList<PrRef> owed, IReadOnlyList<string> globs)
    {
        if (globs.Count == 0) return [];
        var files = new List<string>();
        foreach (var sha in owed.Select(p => p.MergeSha!))
        {
            files.AddRange((await Shell.GitOut(work, "diff", "--name-only", "-z", "--no-renames", $"{sha}^", sha)).Split('\0'));
        }
        return [.. SeatOutput.Protected(files, globs).Distinct(StringComparer.Ordinal)];
    }

    // The merges picked onto `main` on the checkout: the head they leave — `main` itself when it already holds
    // every change — or why one does not apply, the checkout back at `left`, where it stood.
    static async Task<(string? Head, string? Refused)> Pick(string work, string main, string left, IReadOnlyList<PrRef> owed, CancellationToken ct)
    {
        await Shell.Git(ct, work, "reset", "-q", "--hard", main);
        foreach (var sha in owed.Select(p => p.MergeSha!))
        {
            var pick = await Shell.Run("git", ["cherry-pick", "-x", sha], work, ct: ct);
            if (pick.ExitCode == 0) continue;
            var unmerged = await Shell.GitOut(work, "-c", "core.quotePath=false", "diff", "--name-only", "--diff-filter=U");
            if (unmerged.Trim().Length == 0 && (await Shell.Git(ct, work, "status", "--porcelain", "--untracked-files=no")).Trim().Length == 0
                && (await Shell.Run("git", ["cherry-pick", "--skip"], work)).ExitCode == 0) continue;
            await Shell.Run("git", ["cherry-pick", "--abort"], work);
            await Shell.Git(ct, work, "reset", "-q", "--hard", left);
            return (null, $"`{sha[..8]}`: {CulpritRevert.Conflicts(unmerged, pick.Output)}");
        }
        return ((await Shell.Git(ct, work, "rev-parse", "HEAD")).Trim(), null);
    }

    // A round of a PR builds where the PR lives. A story with open PRs all in one repository builds
    // there; a new one where its area labels route it (RepositorySet.RoutedBy), a two-half story's
    // routed half first.
    async Task<IRepository> RepositoryOf(int n, IReadOnlySet<string> labels, CancellationToken ct)
    {
        if (Item.PrRepo is { } r) return ctx.Repos.Of(r);
        var open = (await ctx.Repos.PrsOf(n, "open", ct)).Select(p => p.Repo).Distinct().ToList();
        if (open.Count == 1) return ctx.Repos.Of(open[0]);
        return open.Count > 1 ? ctx.Repo : await ctx.Repos.RoutedBy(n, labels, ct);
    }

    // A voyage in another repository than the default gets the default's checkout of this slot, at its
    // main, and a folder for packages packed from its own tree: a change there is proved against the
    // default repository's own tests before it is offered. The next voyage's Prepare resets that
    // checkout, and nothing in it is delivered.
    internal static void Beside(IDictionary<string, string> env, string home, string voyage)
    {
        var feed = Path.Combine(voyage, "feed");
        Directory.CreateDirectory(feed);
        env["HARNESS_HOME_CHECKOUT"] = home;
        env["HARNESS_LOCAL_FEED"] = feed;
    }

    // The dossier never rides a commit: the clone's own exclude list hides it, in whatever repository.
    static async Task Exclude(string dir, string path)
    {
        var common = (await Shell.GitOut(dir, "rev-parse", "--git-common-dir")).Trim();
        var exclude = Path.Combine(Path.IsPathRooted(common) ? common : Path.Combine(dir, common), "info", "exclude");
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        var line = $"/{path}/";
        if (!File.Exists(exclude) || !File.ReadAllLines(exclude).Contains(line)) await File.AppendAllTextAsync(exclude, line + Environment.NewLine);
    }

    // The branch as the remote holds it, or a new one off the default branch. A slot an earlier job left on it does
    // not hold it: the story's lock already says only one job builds it at a time. Returns the remote head the
    // voyage starts from, null for a new branch: what its push expects to replace. `From` is the commit it starts
    // from, resolved before the seat runs: the seat can move the ref it was read from, never this.
    // `fresh`: the remote's branch is not continued — the voyage starts from `tip`, and its push replaces that branch.
    static async Task<(string? StartedAt, string From)> Checkout(string dir, string branch, string tip, bool fresh = false)
    {
        var remote = await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/remotes/origin/{branch}"], dir);
        var from = (await Shell.GitOut(dir, "rev-parse", $"{(remote.ExitCode == 0 && !fresh ? remote.Output.Trim() : tip)}^{{commit}}")).Trim();
        await Shell.Git(dir, "checkout", "-q", "--ignore-other-worktrees", "-B", branch, from);
        return (remote.ExitCode == 0 ? (await Shell.GitOut(dir, "rev-parse", $"{remote.Output.Trim()}^{{commit}}")).Trim() : null, from);
    }

    // Whether the carry's branch on the remote is what an earlier carry of the story left there: its head was
    // committed before the merge this carry is of, so it holds nothing of it. It is not gone on with; the push
    // replaces it.
    static async Task<bool> Leftover(string dir, string branch, PrRef newest)
    {
        var head = await Shell.Run("git", ["log", "-1", "--format=%ct", $"refs/remotes/origin/{branch}"], dir, stdoutOnly: true);
        return head.ExitCode == 0 && newest.MergedAt is { } merged && long.TryParse(head.Output.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var at)
            && DateTimeOffset.FromUnixTimeSeconds(at) < merged;
    }

    // The merges that are not the one squash commit a PR merges into its line as — a merge commit, or a commit
    // whose subject does not end with the PR's number, as the last of a rebase merge: picked, the carry would hold
    // that one commit and not the PR's whole change.
    static async Task<IReadOnlyList<PrRef>> NotSquashed(string work, IReadOnlyList<PrRef> owed)
    {
        var unsure = new List<PrRef>();
        foreach (var merge in owed)
        {
            var read = await Shell.Run("git", ["log", "-1", "--format=%P%n%s", merge.MergeSha!], work, stdoutOnly: true);
            var lines = read.Output.Split('\n');
            if (read.ExitCode != 0 || lines.Length < 2 || lines[0].Contains(' ') || !lines[1].TrimEnd().EndsWith($"(#{merge.Number.ToString(CultureInfo.InvariantCulture)})", StringComparison.Ordinal)) unsure.Add(merge);
        }
        return unsure;
    }

    // Whether the story's branch on the remote was born on the default branch and not on the line the story is now
    // built on: where it left the default branch is a commit the line does not hold, and continued, its PR would
    // bring into the line what that line never took. Its work is kept on a ref of its own (Rescue) and said once
    // on the story, for the builder to pick from. The work a refused voyage left on this machine (Keep) is judged
    // the same way once the screen is lifted, and is not delivered: it waits at that ref alone.
    async Task<bool> BornOffItsLine(int n, IRepository repo, string dir, string branch, string line, ILogger log, CancellationToken ct)
    {
        var local = (await KeptOf(dir, branch)).Ref;
        var lifted = (await ScreenOf(ctx.Options, ctx.Board, n)).Count == 0;
        var off = false;
        foreach (var at in lifted ? new[] { $"refs/remotes/origin/{branch}", local } : [$"refs/remotes/origin/{branch}"])
        {
            var work = await Shell.Run("git", ["rev-parse", "-q", "--verify", $"{at}^{{commit}}"], dir, ct: ct);
            if (work.ExitCode != 0) continue;
            var old = work.Output.Trim();
            var born = await Shell.Run("git", ["merge-base", old, ctx.WorkspaceOf(repo).Tip], dir, ct: ct);
            if (born.ExitCode != 0 || (await Shell.Run("git", ["merge-base", "--is-ancestor", born.Output.Trim(), $"origin/{line}"], dir, ct: ct)).ExitCode == 0) continue;
            off = true;
            var marker = Markers.BornOffItsLine(old);
            var login = await repo.Login(ct);
            if (!(await ctx.Board.Comments(n, ct)).Any(c => ctx.Markers.Says(c, marker, login)))
            {
                await Shell.Git(ct, dir, "checkout", "-q", "--detach", old);
                var kept = await RescueRef(repo, dir, $"origin/{line}", $"rescue/{ctx.Names.Key}-{n}", [], "");
                log.LogWarning("#{Story}: {Branch} was born off {Line}; its work is kept at {Ref}", n, branch, line, kept);
                // No voyage ended here: the notice carries no voyage marker.
                await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.BornOffItsLine, ("branch", branch), ("line", line), ("default", repo.DefaultBranch), ("kept", kept))} {ctx.Texts.Signature}\n{marker}");
            }
            if (at == local) await Shell.Run("git", ["update-ref", "-d", local], dir, ct: ct);
        }
        return off;
    }

    // Where a refused voyage's work waits: a ref and a folder in the machine's own git directory, never
    // on the remote. The folder holds the head the voyage started from, the story's PRs merged by then
    // and the builder's ending.
    static async Task<(string Ref, string Dir)> KeptOf(string work, string branch)
    {
        var common = (await Shell.GitOut(work, "rev-parse", "--git-common-dir")).Trim();
        var root = Path.IsPathRooted(common) ? common : Path.Combine(work, common);
        return ($"refs/harness-kept/{branch}", Path.Combine(root, "harness-kept", branch));
    }

    static async Task Keep(string work, string branch, string? startedAt, string merged)
    {
        var (name, dir) = await KeptOf(work, branch);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "base"), startedAt ?? "");
        await File.WriteAllTextAsync(Path.Combine(dir, "merged"), merged);
        Copy(Path.Combine(work, Voyage, "out"), Path.Combine(dir, "out"));
        await Shell.Git(work, "update-ref", name, "HEAD");
    }

    // The kept work back on the branch with its ending in .voyage/out, when the remote branch is still at
    // the head it was built from (still absent for a new one) and no PR of the story merged since: a branch
    // absent again after a merge is not the one the work was built for. Kept work that no longer applies is dropped.
    static async Task<bool> Unkeep(string work, string branch, string? startedAt, string merged)
    {
        var (name, dir) = await KeptOf(work, branch);
        var head = await Shell.Run("git", ["rev-parse", "-q", "--verify", $"{name}^{{commit}}"], work);
        if (head.ExitCode != 0) return false;
        var applies = await Kept(dir, "base") == (startedAt ?? "") && await Kept(dir, "merged") == merged;
        if (applies)
        {
            await Shell.Git(work, "checkout", "-q", "--ignore-other-worktrees", "-B", branch, head.Output.Trim());
            Copy(Path.Combine(dir, "out"), Path.Combine(work, Voyage, "out"));
        }
        await Shell.Run("git", ["update-ref", "-d", name], work);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        return applies;
    }

    static async Task<string?> Kept(string dir, string file)
    {
        var path = Path.Combine(dir, file);
        return File.Exists(path) ? (await File.ReadAllTextAsync(path)).Trim() : null;
    }

    static async Task<string> MergedOf(IRepository repo, int n, CancellationToken ct)
    {
        return string.Join(",", (await repo.PrsOf(n, "merged", ct)).Select(p => p.Number).Order());
    }

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.EnumerateFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
    }

    // Commits ahead of `since` go to a ref of their own, unleased and never the story's: a push that must
    // survive a cancelled job or a refused lease. Returns the ref, null when nothing was ahead or the screen held the push.
    async Task<string?> Rescue(int n, IRepository repo, string dir, string since, ILogger log, IReadOnlyList<string> screen)
    {
        var name = $"rescue/{ctx.Names.Key}-{n}";
        if (int.Parse((await Shell.GitOut(dir, "rev-list", "--count", $"{since}..HEAD")).Trim(), CultureInfo.InvariantCulture) == 0) return null;
        var main = screen.Count > 0 ? await ctx.WorkspaceOf(repo).RemoteTip(dir, _onto) : "";
        var rescued = await RescueRef(repo, dir, since, name, screen, main);
        if (rescued is not null)
        {
            log.LogWarning("#{Story}: unpushed work rescued to {Ref}", n, rescued);
        }
        else
        {
            log.LogWarning("#{Story}: commits touching a protected path were not pushed; they stay on the local branch until the story's next checkout resets it ({Label} lifts the screen)", n, Labels.AllowProtected);
        }
        return rescued;
    }

    // The protected paths a rescue push screens for: none when a hand lifted the screen.
    internal static async Task<IReadOnlyList<string>> ScreenOf(HarnessOptions options, IBoard board, int n)
    {
        if (options.AllowProtectedPaths) return [];
        try
        {
            return (await board.Labels(n, CancellationToken.None)).Contains(Labels.AllowProtected) ? [] : options.ProtectedPaths;
        }
        catch (Exception)
        {
            // The board may be down with the network; the strict screen needs no board.
            return options.ProtectedPaths;
        }
    }

    // A rescue is a push like any other: commits touching a protected path stay local. `main` is the
    // default branch's head as the remote holds it, read only when the screen is up.
    internal static async Task<string?> RescueRef(IRepository repo, string dir, string since, string name, IReadOnlyList<string> screen, string main)
    {
        var ahead = int.Parse((await Shell.GitOut(dir, "rev-list", "--count", $"{since}..HEAD")).Trim(), CultureInfo.InvariantCulture);
        if (ahead == 0) return null;
        if (screen.Count > 0 && SeatOutput.Protected(await SeatOutput.Changed(dir, since, main), screen).Count > 0) return null;
        for (var i = 0; ; i++)
        {
            var candidate = i == 0 ? name : $"{name}-{i + 1}";
            try
            {
                await repo.Push(dir, candidate, null, CancellationToken.None);
                return candidate;
            }
            catch (InvalidOperationException refused) when (i < 20 && refused.Message.Contains("stale info", StringComparison.Ordinal))
            {
                // Only a ref that already exists (the null lease says it must not) moves on to the next name.
            }
        }
    }

    // Another job's build of the story behind a refused push, as the story names it: a PR of the story
    // opened since this voyage claimed it; the branch this voyage found absent now on the remote; or the
    // branch moved while the story's lock is no longer this machine's: a sweep took it, and the move is
    // the job that took the story then, named by the story's PR it pushed to, or the branch. A branch that
    // moved under a lock still this machine's is a hand's, and no parallel build. Null when none, or when
    // the remote cannot say (a refusal the network caused).
    async Task<string?> ParallelBuild(int n, string dir, string branch, string? startedAt, ILogger log, CancellationToken ct)
    {
        try
        {
            var open = await ctx.Repos.PrsOf(n, "open", ct);
            if (open.FirstOrDefault(p => !_openAtClaim.Contains((p.Repo, p.Number))) is { } pr) return $"PR #{pr.Number}";
            if (startedAt is null)
            {
                if ((await Shell.GitOut(ct, dir, "ls-remote", "--heads", "origin", $"refs/heads/{branch}")).Trim().Length > 0) return $"`{branch}`";
            }
            else if (ctx.Locks is { } locks && (await locks.Holder(n, ct))?.Machine != ctx.Options.Machine)
            {
                return open.Count > 0 ? $"PR #{open[0].Number}" : $"`{branch}`";
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(e, "#{Story}: whether another job built it in parallel could not be read", n);
        }
        return null;
    }

    // How often a push that does not reach the remote is sent, and the wait between two.
    const int PushTries = 3;
    static readonly TimeSpan PushWait = TimeSpan.FromSeconds(30);

    // The voyage's push, sent again after a short wait while it does not reach the remote: an outage of
    // seconds does not end an hour's work. A refusal is the remote's answer, and is sent once.
    async Task Push(IRepository repo, string dir, string branch, string? startedAt, int n, ILogger log, CancellationToken ct)
    {
        for (var sent = 1; ; sent++)
        {
            try
            {
                await repo.Push(dir, branch, startedAt, ct);
                return;
            }
            catch (ProviderException e) when (sent < PushTries)
            {
                log.LogWarning("#{Story}: {Failed} — sent again in {Seconds}s ({Sent} of {Tries})", n, e.Message.Split('\n')[0], PushWait.TotalSeconds, sent, PushTries);
                await ctx.Delay(PushWait, ct);
            }
            catch (ProviderException e)
            {
                // Nobody refused the work: the job ends on the provider and counts no voyage. Nothing holds the commits
                // for a hand, so the story is told what its next voyage here does to them. The second such push in a
                // row is the story's: it ends as a refused one does.
                if (await ctx.ProviderEnded(n, Markers.UndeliveredPush, HarnessTexts.Fill(ctx.Texts.PushNotDelivered, ("branch", branch), ("tries", PushTries), ("machine", ctx.Options.Machine)), ct)) throw;
                _undelivered = true;
                throw new InvalidOperationException(e.Message, e);
            }
        }
    }

    // What the seat left in one of its out files, the story's marker taken out.
    static string Left(string dir, string file)
    {
        var path = Path.Combine(dir, Voyage, "out", file);
        return File.Exists(path) ? Markers.StripStory(File.ReadAllText(path)).Trim() : "";
    }

    // The endings Deliver reads before a PR's words.
    static readonly string[] BeforePr = ["hand.md", "wall.md", "elsewhere.md", "done.md", "ruling.md", "handoff.md"];

    // The protected paths the voyage's commits touch: none when a hand lifted the screen.
    async Task<IReadOnlyList<string>> Touched(int n, IRepository repo, string dir, string since)
    {
        var screen = await ScreenOf(ctx.Options, ctx.Board, n);
        return screen.Count == 0 ? [] : SeatOutput.Protected(await SeatOutput.Changed(dir, since, await ctx.WorkspaceOf(repo).RemoteTip(dir, _onto)), screen);
    }

    // The repository's guards (BuildOptions.Guards) judge the commits a seat offers as a PR before they are
    // pushed. A red is handed back to the same seat in the same voyage, within the voyage's own time and turns,
    // GuardReturns times at most: its session goes on where the driver keeps one, else, or where the session
    // could not be resumed (Unresumed), it is seated again on the same dossier with the order after its prompt.
    // Nothing else holds the push: a run that judged nothing, a red no return is left for, a return that
    // committed nothing and whatever breaks here leave it to the gate, and the log says which. The seat's ending
    // stays where it left it, so a return that dies delivers what the first ending offered, and one that ends on
    // anything but a PR's words is delivered as that ending. A stop of the job while they wait or run delivers
    // the ending too (_stoppedJudging). Returns the seat's last run.
    async Task<AgentResult> Guarded(int n, string title, IRepository repo, AgentRun seat, AgentResult result, string since, DateTimeOffset axe, DateTimeOffset until, ILogger log, CancellationToken ct)
    {
        var build = ctx.Repos.OptionsOf(repo).Build;
        if (build is not { Guards.Count: > 0 } || ctx.BuilderOf(repo) is not { } builder) return result;
        var dir = seat.WorkDir;
        var turns = SeatTurns - (result.Turns ?? 0);
        string? judged = null;
        var returning = false;
        try
        {
            for (var returns = 0; ; returns++)
            {
                if (Left(dir, "pr.md").Length == 0 || BeforePr.Any(f => Left(dir, f).Length > 0)) return result;
                if (int.Parse((await Shell.GitOut(dir, "rev-list", "--count", $"{since}..HEAD")).Trim(), CultureInfo.InvariantCulture) == 0) return result;
                if ((await Touched(n, repo, dir, since)).Count > 0) return result;
                var head = (await Shell.GitOut(dir, "rev-parse", "HEAD")).Trim();
                if (head == judged) return await ToTheGate($"still red: the return committed nothing past {head[..8]}");
                if (Spent() is { } before) return await ToTheGate($"not run: {before}, so no return could follow a red");
                if (await GuardsRed(title, repo, builder, build, seat, head, until, ct) is not { } failures) return result;
                judged = head;
                if (returns == GuardReturns) return await ToTheGate($"still red after {GuardReturns} returns");
                if (Spent() is { } after) return await ToTheGate($"red, and {after}: no return follows");

                log.LogInformation("#{Story}: the guards are red at {Head} — back to its seat, return {Return} of {Returns}", n, head[..8], returns + 1, GuardReturns);
                await File.AppendAllTextAsync(seat.LogPath, $"== guards: red at {head[..8]} — back to the seat, return {returns + 1} of {GuardReturns}{Environment.NewLine}", ct);
                var order = HarnessTexts.Fill(ctx.Texts.GuardsRed, ("projects", string.Join(", ", build.Guards.Select(g => $"`{g}`"))), ("failures", failures));
                ct.ThrowIfCancellationRequested();
                returning = true;
                var afresh = seat with { Prompt = $"{seat.Prompt.TrimEnd()}\n\n{order}", MaxTurns = turns, Timeout = until - DateTimeOffset.UtcNow };
                var back = result.Session is { } session ? afresh with { Prompt = order, Continues = session } : afresh;
                result = await ctx.RunSeat(back, ct, n);
                if (Unresumed(back, result))
                {
                    // The same return, seated as a driver that keeps no session is: once, and no return is counted for it.
                    log.LogWarning("#{Story}: the session could not be resumed — its seat is seated again on its dossier and the order", n);
                    await File.AppendAllTextAsync(seat.LogPath, $"== guards: the session could not be resumed — the seat is seated again on its dossier and the order{Environment.NewLine}", ct);
                    result = await ctx.RunSeat(afresh with { Timeout = until - DateTimeOffset.UtcNow }, ct, n);
                }
                returning = false;
                _returnWalled = result.QuotaRefused;
                turns -= result.Turns ?? 0;
            }
        }
        catch (Exception) when (ct.IsCancellationRequested && !returning && !ctx.Lost(Item))
        {
            // The stop cut the judging, not a run of the seat: what the seat left is the voyage's ending. A stop
            // that cuts a seat sent back is the rescue's, as one that cuts its first run is.
            _stoppedJudging = true;
            log.LogInformation("#{Story}: stopped while its guards judged — the ending its seat left is delivered", n);
            await File.AppendAllTextAsync(seat.LogPath, $"== guards: stopped while they judged — the ending the seat left is delivered{Environment.NewLine}", CancellationToken.None);
            return result;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Whatever broke here broke the judging, not the voyage: its last ending is delivered.
            log.LogWarning(e, "#{Story}: the guards broke", n);
            return await ToTheGate($"broke ({e.Message.Split('\n')[0]})");
        }

        // Why the voyage has no return left in it, if it has none.
        string? Spent()
        {
            if (result.QuotaRefused) return "the seat ended on the account's usage wall";
            if (result.ApiFailure is not null) return "the seat's agent ended it";
            if (result.TimedOut || DateTimeOffset.UtcNow >= axe) return "the voyage's time is up";
            return turns <= 0 ? "the voyage's turns are spent" : null;
        }

        async Task<AgentResult> ToTheGate(string why)
        {
            log.LogInformation("#{Story}: the guards — {Why}; the push is delivered and the gate judges it", n, why);
            await File.AppendAllTextAsync(seat.LogPath, $"== guards: {why} — the push is delivered and the gate judges it{Environment.NewLine}", ct);
            return result;
        }
    }

    // Whether a run that was to go on in a session never did: its driver ended in an error before any turn, as
    // one asked for a session it does not hold does, or its process ended with no result at all. A run the usage
    // wall, the clock or the agent's API ended is not one.
    static bool Unresumed(AgentRun run, AgentResult result)
    {
        return run.Continues is not null && result is { ExitCode: not 0, TimedOut: false, QuotaRefused: false } && (result.Turns ?? 0) == 0 && result.ApiFailure is null or { Exit: not null };
    }

    // One run of the guards over the checkout as the seat left it, what it left uncommitted included and said, in
    // the seat's environment and account, under a build turn of the job's own as a build its seat starts takes
    // one, or under the turn its job already holds. What the failed tests said, or null when the seat has no red
    // of its own to answer: green, a red that is all main's (MainsOwn), or a run that judged nothing (no turn or
    // no end within GuardMinutes or what is left of the voyage's time, a build that broke, a test host that
    // died), which the log says.
    async Task<string?> GuardsRed(string title, IRepository repo, IBuilder builder, BuildOptions build, AgentRun seat, string head, DateTimeOffset until, CancellationToken ct)
    {
        TimeSpan Clock()
        {
            var left = until - DateTimeOffset.UtcNow;
            var most = TimeSpan.FromMinutes(build.GuardMinutes);
            return left >= most ? most : left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        await using var w = new StreamWriter(seat.LogPath, append: true) { AutoFlush = true };
        await w.WriteLineAsync($"== guards: {string.Join(", ", build.Guards)} at {head[..8]}, before its push");

        Task<string?> Unjudged(string why)
        {
            return Said($"== guards: not judged — {why}; the push is delivered and the gate judges it");
        }

        async Task<string?> Said(string line)
        {
            await w.WriteLineAsync(line);
            return null;
        }

        // A builder run as a step of a job that holds the build turn (JobContext.Within) builds under that turn, as
        // what its seat builds does: its guards queue for none of their own.
        BuildLease? lease = null;
        if (!seat.Env.ContainsKey("HARNESS_LEASE_HELD"))
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var line = Clock();
            wait.CancelAfter(line);
            try
            {
                lease = await ctx.Leases.Acquire(JobContext.HolderOf(Item), Planner.Rank(Item.Tier), BuildTurn.Lane, wait.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return await Unjudged($"no build turn came in {line.TotalMinutes:0.#} min");
            }
        }

        GuardRun run;
        IReadOnlyList<string> uncommitted = [];
        var clock = Clock();
        try
        {
            uncommitted = await Uncommitted(seat.WorkDir);
            await w.WriteLineAsync(lease is null ? "== under the build turn its job holds" : "== build turn taken");
            run = await builder.Guards(seat.WorkDir, new Dictionary<string, string>(seat.Env) { ["HARNESS_LEASE_HELD"] = "1" }, clock, w, ct, ctx.Options.RunCodeAs);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return await Unjudged($"the run broke ({e.Message.Split('\n')[0]})");
        }
        finally
        {
            if (lease is not null) ctx.Leases.Release(lease.Id);
            // The guards are the branch's code, run as the seat's account in its checkout: the push that follows runs git there.
            await ctx.Restore();
        }

        var result = run.Result;
        if (result is { ExitCode: 0, TimedOut: false })
        {
            return await Said(uncommitted.Count == 0 ? "== guards: green" : $"== guards: green — over a checkout with {uncommitted.Count} uncommitted file(s), which the push does not carry: {string.Join(", ", uncommitted.Take(UncommittedNamed))}");
        }
        // A run out of its time on a machine the kernel reports saturated is the machine's, as the gate reads one
        // (GateJob.Judge): whatever it named, it judged nothing. On any other, a test a cut run named as failed
        // failed, and is its red as it is the gate's.
        if (result.TimedOut && ctx.Options.Pressure.Saturated(ctx.Pressure.Read()) is { } reading) return await Unjudged($"out of its {clock.TotalMinutes:0.#} min, the machine under pressure ({reading})");
        var said = run.Tested ? GateJob.Detail(result.Output, seat.WorkDir) : "";
        if (said.Length > 0)
        {
            if (await MainsOwn(title, repo, seat.WorkDir, GateJob.FailureSet(result.Output, seat.WorkDir), w, ct) is { } main) return await Said($"== guards: red only where main is red at {main[..8]} — the push is delivered and the gate judges it");
            // A test's name carries its data: each is cut as a line of its entry is, so one name cannot take the order.
            var names = GateJob.Failures(result.Output).Split('\n').Select(l => l.Length > GateJob.DetailLineChars ? $"{l[..GateJob.DetailLineChars]}…" : l);
            var red = $"```\n{string.Join('\n', names)}\n```\n\n{HarnessTexts.Fill(ctx.Texts.RedDetail, ("entries", said))}";
            if (uncommitted.Count == 0) return red;
            var files = uncommitted.Take(UncommittedNamed).Select(f => $"- `{f}`").ToList();
            if (uncommitted.Count > UncommittedNamed) files.Add($"- … and {uncommitted.Count - UncommittedNamed} more");
            return $"{red}\n\n{HarnessTexts.Fill(ctx.Texts.GuardsUncommitted, ("files", string.Join('\n', files)))}";
        }
        if (!result.TimedOut) return await Unjudged($"{(run.Tested ? "its tests ended with none named as failed" : "it broke before its tests")} ({result.Failure(3, GateJob.IsFailureLine)})");
        return await Unjudged($"out of its {clock.TotalMinutes:0.#} min");
    }

    // How many uncommitted files a guards' run names one by one.
    const int UncommittedNamed = 30;

    // What the checkout holds that no commit does, as git's status lists it past the clone's excludes: the guards
    // judge the tree, and the push carries the commits alone.
    static async Task<IReadOnlyList<string>> Uncommitted(string dir)
    {
        return (await Shell.GitOut(dir, "status", "--porcelain")).Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Contains(' ', StringComparison.Ordinal))
            .Select(l => l[l.IndexOf(' ', StringComparison.Ordinal)..].Trim())
            .ToList();
    }

    // The main a red of the guards is all of, when it is: every failed test is one main's gate found red at the
    // commit of its base branch the voyage's branch stands on, as the gate reads a PR's red (GateJob.AllMains).
    // The red-main story's own red is its work, and so is a red whose main no gate is known to have found red, and
    // one on a line's branch: that base moves by no fix of main's, though it may stand on a commit main's gate found red.
    async Task<string?> MainsOwn(string title, IRepository repo, string dir, IReadOnlySet<string> failed, TextWriter w, CancellationToken ct)
    {
        if (failed.Count == 0 || !ctx.Repos.IsDefault(repo.Name) || title.StartsWith(ctx.Texts.MainRedTitle, StringComparison.Ordinal) || ReleaseJob.IsLineBranch(_onto ?? "")) return null;
        try
        {
            var main = (await Shell.GitOut(dir, "merge-base", "HEAD", await ctx.WorkspaceOf(repo).RemoteTip(dir, _onto))).Trim();
            return await MainGateJob.RedAt(ctx, main, ct) is { } mains && failed.IsSubsetOf(mains) ? main : null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            await w.WriteLineAsync($"== guards: main's red could not be read ({e.Message.Split('\n')[0]}): the red is taken as the branch's");
            return null;
        }
    }

    // What the builder committed goes up first, unless it touches a protected path: work is never lost to the axe.
    // Then its ending, exactly one: a PR's words, a hand asked for, a wall, a change that lands elsewhere first,
    // work already on main, a ruling, a hand-off; none is a dead voyage. Commits the screen refuses are kept on
    // this machine and the story held for a hand's word.
    async Task<Ending> Deliver(int n, string title, IRepository repo, string dir, string branch, string? startedAt, string since, DateTimeOffset claimedAt, AgentResult result, ILogger log, CancellationToken ct)
    {
        var board = ctx.Board;
        // The voyage's first comment on the story carries its end (Markers.Sailed).
        Task Say(string text)
        {
            if (_sailed) return board.Comment(n, text);
            _sailed = true;
            return board.Comment(n, $"{text}\n{Markers.Sailed}");
        }

        string Out(string file)
        {
            return Left(dir, file);
        }

        var remote = await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/remotes/origin/{branch}"], dir);
        var ahead = int.Parse((await Shell.GitOut(dir, "rev-list", "--count", $"{since}..HEAD")).Trim(), CultureInfo.InvariantCulture);
        var pushed = false;
        if (ahead > 0)
        {
            var touched = await Touched(n, repo, dir, since);
            if (touched.Count > 0)
            {
                var kept = true;
                try
                {
                    await Keep(dir, branch, startedAt, await MergedOf(repo, n, ct));
                }
                catch (Exception e)
                {
                    kept = false;
                    log.LogError(e, "#{Story}: the refused work could not be kept", n);
                }
                // Held where it stands for a hand's word, never built again meanwhile; a refusal is no dead voyage, so its comment carries no voyage marker.
                await board.AddLabels(n, Labels.Ruling, Labels.Screened);
                await board.RemoveLabel(n, Labels.Claimed);
                var paths = string.Join(", ", touched.Select(f => $"`{f}`"));
                var said = kept
                    ? HarnessTexts.Fill(ctx.Texts.ProtectedPaths, ("paths", paths), ("label", Labels.AllowProtected))
                    : HarnessTexts.Fill(ctx.Texts.ProtectedPathsLost, ("paths", paths), ("label", Labels.AllowProtected));
                await Say($"{said} {ctx.Texts.Signature}");
                if ((await ctx.Repos.PrsOf(n, "open", ct)).Count == 0) await ctx.Fire(Item, "Unfinished", n, log, ct);
                return kept
                    ? new Ending("push refused — protected paths touched, held for a hand", Failed: true)
                    : new Ending("push refused — protected paths touched, the work could not be kept", Failed: true);
            }
            try
            {
                await Push(repo, dir, branch, startedAt, n, log, ct);
                pushed = true;
            }
            catch (InvalidOperationException refused)
            {
                log.LogWarning("#{Story}: {Refused}", n, refused.Message);
                string? rescue = null;
                try
                {
                    rescue = await Rescue(n, repo, dir, since, log, []);
                }
                catch (Exception e)
                {
                    log.LogError(e, "#{Story}: the rescue push failed", n);
                }
                var other = await ParallelBuild(n, dir, branch, startedAt, log, ct);
                await board.RemoveLabel(n, Labels.Claimed);
                await Say(Said((other, rescue) switch
                {
                    _ when _undelivered => HarnessTexts.Fill(rescue is null ? ctx.Texts.PushNotDeliveredTwiceKept : ctx.Texts.PushNotDeliveredTwice, ("branch", branch), ("tries", PushTries), ("machine", ctx.Options.Machine), ("rescue", rescue ?? "")),
                    (null, null) => HarnessTexts.Fill(ctx.Texts.PushRefusedKept, ("branch", branch)),
                    (null, _) => HarnessTexts.Fill(ctx.Texts.PushRefused, ("branch", branch), ("rescue", rescue)),
                    (_, null) => HarnessTexts.Fill(ctx.Texts.ParallelBuildKept, ("branch", branch), ("other", other)),
                    _ => HarnessTexts.Fill(ctx.Texts.ParallelBuild, ("branch", branch), ("other", other), ("rescue", rescue)),
                }, claimedAt) + (_undelivered ? $"\n{Markers.ProviderEnded(Markers.UndeliveredPush)}" : ""));
                if ((await ctx.Repos.PrsOf(n, "open", ct)).Count == 0) await ctx.Fire(Item, "Unfinished", n, log, ct);
                var built = other is null ? "" : $" — built in parallel by {other}";
                var push = _undelivered ? "push did not reach the remote twice in a row" : "push refused";
                return new Ending(rescue is null ? $"{push}{built} — work kept local" : $"{push}{built} — work on {rescue}", Failed: true);
            }
        }

        await board.RemoveLabel(n, Labels.Claimed);

        // The builder's words, signed, with when its turn started: the next turn's dossier is cut there.
        string Words(string text)
        {
            return $"{JobContext.Signed(text, Seat)}\n{Markers.TurnFrom(claimedAt)}";
        }

        if (Out("close-pr.md") is { Length: > 0 } close)
        {
            var lines = close.Split('\n', 2);
            if (int.TryParse(lines[0].Trim().TrimStart('#'), out var dead))
            {
                if (!(await repo.PrsOf(n, "open", ct)).Any(p => p.Number == dead))
                {
                    await board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.NotOwnPr, ("pr", dead))} {ctx.Texts.Signature}");
                }
                else await repo.ClosePr(dead, JobContext.Signed(lines.Length > 1 ? lines[1].Trim() : ctx.Texts.CannotContinue, Seat), ct);
            }
        }

        // A builder that adds nothing to a story whose merge is already on main has nothing to build, whatever
        // else it says: its words go up, the harness says what it read, and the story lands instead of
        // going round again (a hand-off sends it to Ready, a ruling to the analyst, who sends it back). A merge
        // into a line's branch still owed to the default one is no such merge.
        async Task<Ending?> NothingToBuild(string words)
        {
            if (pushed || ctx.Repos.Lined && (await CarryOwed(n, await board.Labels(n, ct), ct)).Count > 0) return null;
            var evidence = await Landing.NothingToBuild(ctx.Repos, board, n, await board.Labels(n, ct), WorkerTypes.QaBugMarker, ct, ctx.Markers, await ctx.Repo.Login(ct));
            if (evidence is null) return null;
            await Say(Words(words));
            await Say($"{HarnessTexts.Fill(ctx.Texts.LandedNothingToBuild, ("evidence", evidence))} {ctx.Texts.Signature}");
            log.LogInformation("#{Story}: nothing left to build — {Evidence}", n, evidence);
            return new Ending($"nothing left to build — {evidence}", "Landed");
        }

        // The analysis reads a story with a PR open only through `stalled`: the label routes it, and the marker the
        // builder's words then carry tells the analysis it is no stall. Labeled before the marker: a `stalled`
        // labeled after it is another stall (RoutedElsewhere). It counts no voyage.
        async Task<bool> Routed()
        {
            if ((await ctx.Repos.PrsOf(n, "open", ct)).Count == 0) return false;
            await board.AddLabels(n, Labels.Stalled);
            return true;
        }

        // A release red's question waits for no hand: it goes to the analyst, a PR open or not.
        async Task<Ending?> RedQuestion()
        {
            if (!ctx.Texts.IsRed(title)) return null;
            await Say($"{ctx.Texts.RedQuestion} {ctx.Texts.Signature}{(await Routed() ? $"\n{Markers.ElsewhereAsked}" : "")}");
            return new Ending("a release red's question — to the analyst", "Reanalyze");
        }

        // A round that pushed nothing on a PR whose head another hand moved past the one it was planned on
        // and the one it checked out did not stall: the gate judges the new head, and the round counts for nothing.
        async Task<(int Pr, string Head)?> MovedUnder(int? pr)
        {
            if (pushed) return null;
            var number = pr ?? (await repo.PrsOf(n, "open", ct)).FirstOrDefault(p => p.Head == branch)?.Number;
            if (number is not { } open) return null;
            var head = (await repo.Pr(open, ct)).HeadSha;
            return head.Length > 0 && head != since && head != Item.Sha ? (open, head) : null;
        }

        string HeadMoved((int Pr, string Head) moved)
        {
            return $"{HarnessTexts.Fill(ctx.Texts.HeadMoved, ("pr", moved.Pr), ("head", moved.Head[..Math.Min(8, moved.Head.Length)]))} {ctx.Texts.Signature}";
        }

        // A round that pushed nothing on a PR whose head's red is all main's own at the main its gate merged
        // (the gate judged it before main's red was known to it) is no voyage: the harness takes the red
        // back and the head waits for main to move, as one the gate found so. The red-main story's own red
        // is its work, never main's; nor is the red of a PR into a line's branch, which waits for no move of main.
        async Task<(int Pr, string Head, string Main)?> OnMainsRed(int? pr)
        {
            if (pushed || title.StartsWith(ctx.Texts.MainRedTitle, StringComparison.Ordinal) || ReleaseJob.IsLineBranch(_onto ?? "")) return null;
            var number = pr ?? (await repo.PrsOf(n, "open", ct)).FirstOrDefault(p => p.Head == branch)?.Number;
            if (number is not { } open) return null;
            var head = (await repo.Pr(open, ct)).HeadSha;
            var bodies = ctx.Markers.Bodies(await repo.Thread(open, ct), await repo.Login(ct)).ToList();
            if (Markers.VerdictAt(bodies, head) != CiState.Red || Markers.FailedAt(bodies, head) is not { } red) return null;
            return await MainGateJob.RedAt(ctx, red.Main, ct) is { } mains && red.Failed.IsSubsetOf(mains) ? (open, head, red.Main) : null;
        }

        async Task<Ending> WaitsOnMain((int Pr, string Head, string Main) on, string? words)
        {
            var said = HarnessTexts.Fill(ctx.Texts.RoundOnMainsRed, ("pr", on.Pr), ("head", on.Head[..Math.Min(8, on.Head.Length)]), ("main", on.Main[..Math.Min(8, on.Main.Length)]));
            await repo.Comment(on.Pr, $"{said} {ctx.Texts.Signature}\n{Markers.GateLapsed(on.Head, on.Main)}\n{Markers.GateWaits(on.Head, on.Main)}");
            try
            {
                await repo.SetStatus(on.Head, Markers.GateContext, "pending", $"red only where main is red at {on.Main[..Math.Min(8, on.Main.Length)]}", ct);
            }
            catch (ProviderException e)
            {
                log.LogDebug("no gate status on {Sha}: {Error}", on.Head[..Math.Min(8, on.Head.Length)], e.Message);
            }
            await Say(words is null ? $"{(result.TurnsSpent ? $"{ctx.Texts.TurnsSpentFirst} " : "")}{said} {ctx.Texts.Signature}" : $"{Words(words)}\n\n{said} {ctx.Texts.Signature}");
            log.LogInformation("#{Story}: nothing pushed on PR #{Pr}, red only where main is red at {Main}", n, on.Pr, on.Main);
            return new Ending($"PR #{on.Pr}: nothing pushed, red only where main is red at {on.Main[..Math.Min(8, on.Main.Length)]} — waits for main to move");
        }

        // A round that pushed nothing on a PR whose order was its reviewer's findings at the head, with no
        // red of the head's own at its gate, answered them in words: the head is read again with them on
        // the thread, and the review's cap counts that read (Markers.Findings). A red's round has a failure
        // to fix, which words do not.
        async Task<string?> Answers(int pr)
        {
            if (pushed) return null;
            var head = (await repo.Pr(pr, ct)).HeadSha;
            var bodies = ctx.Markers.Bodies(await repo.Thread(pr, ct), await repo.Login(ct)).ToList();
            return head.Length > 0 && ctx.Markers.ReviewAt(bodies, head) == "findings" && Markers.VerdictAt(bodies, head) != CiState.Red ? head : null;
        }

        // A round that pushed nothing on a red of the head's own and said why in words buys that head one more
        // gate, once: the harness takes the red back and the head is gated again on today's main, whose next
        // verdict is that gate's (GateJob.Verdict). A head already gated again so has a red no words answer.
        async Task<(int Pr, string Head, string Main)?> Rerun(int pr)
        {
            if (pushed) return null;
            var head = (await repo.Pr(pr, ct)).HeadSha;
            var bodies = ctx.Markers.Bodies(await repo.Thread(pr, ct), await repo.Login(ct)).ToList();
            if (head.Length == 0 || Markers.VerdictAt(bodies, head) != CiState.Red || Markers.RerunAt(bodies, head)) return null;
            return Markers.FailedAt(bodies, head) is { } red ? (pr, head, red.Main) : null;
        }

        async Task<Ending> GatesAgain((int Pr, string Head, string Main) on, string words)
        {
            var at = on.Head[..Math.Min(8, on.Head.Length)];
            var said = HarnessTexts.Fill(ctx.Texts.GatedOnceMore, ("pr", on.Pr), ("head", at));
            await repo.Comment(on.Pr, $"{Words(ctx.Markers.Strip(words))}\n\n{said} {ctx.Texts.Signature}\n{Markers.GateLapsed(on.Head, on.Main)}\n{Markers.GateRerun(on.Head)}");
            try
            {
                await repo.SetStatus(on.Head, Markers.GateContext, "pending", "its round's words bought one more gate: gated again", ct);
            }
            catch (ProviderException e)
            {
                log.LogDebug("no gate status on {Sha}: {Error}", at, e.Message);
            }
            await Say($"{Words(words)}\n\n{said} {ctx.Texts.Signature}");
            log.LogInformation("#{Story}: nothing pushed on PR #{Pr}'s own red, said why — gated once more at {Head}", n, on.Pr, at);
            return new Ending($"PR #{on.Pr}: nothing pushed on its own red, said why — gated once more at {at}");
        }

        // A round that pushed nothing on a red of its repository's own CI, which the harness does not gate, and
        // said why in words buys that head's failed jobs one more run, once (IRepository.RerunFailed): the CI's
        // next verdict is the head's, and a second red there buys none. A head that conflicts has no run to buy,
        // and a run the code host refuses buys none: the round counts as a voyage, as it did.
        async Task<Ending?> CiAgain(int? pr, string words)
        {
            if (pushed || (ctx.Options.Gate && ctx.Repos.Gates(repo.Name))) return null;
            if ((pr ?? (await repo.PrsOf(n, "open", ct)).FirstOrDefault(p => p.Head == branch)?.Number) is not { } number) return null;
            var read = await repo.Pr(number, ct);
            if (read.HeadSha.Length == 0 || read.Conflicting || await repo.Ci(read.HeadRef, read.HeadSha, ct) != CiState.Red) return null;
            try
            {
                if (await repo.RerunFailed(read.HeadSha, ct) == 0) return null;
            }
            catch (ProviderException e)
            {
                log.LogWarning("#{Story}: PR #{Pr}'s failed jobs not run again — {Error}", n, number, e.Message);
                return null;
            }
            var at = read.HeadSha[..Math.Min(8, read.HeadSha.Length)];
            var said = HarnessTexts.Fill(ctx.Texts.CiOnceMore, ("pr", number), ("head", at));
            await repo.Comment(number, $"{Words(ctx.Markers.Strip(words))}\n\n{said} {ctx.Texts.Signature}");
            await Say($"{Words(words)}\n\n{said} {ctx.Texts.Signature}");
            log.LogInformation("#{Story}: nothing pushed on PR #{Pr}'s CI red, said why — its failed jobs run once more at {Head}", n, number, at);
            return new Ending($"PR #{number}: nothing pushed on its CI's red, said why — its failed jobs run once more at {at}");
        }

        // What follows a dead voyage, as the count will read it once this one's comment is on the story.
        async Task<string> Next()
        {
            return (await DeadVoyages(ctx, n, ct, (claimedAt, DateTimeOffset.UtcNow))).Tries >= 2 ? ctx.Texts.ThisDeadStalls : ctx.Texts.NextDeadStalls;
        }

        // A voyage that pushed nothing and whose last request for a build turn was never granted could build nothing:
        // the machine's failure, and no voyage of the story's: said with neither a voyage's marker nor its end's. Null
        // when it was granted one or never asked.
        (string Said, int Minutes, DateTimeOffset Until)? Turnless()
        {
            if (pushed || ctx.Leases.UnansweredSince(JobContext.HolderOf(Item)) is not { } since) return null;
            var now = DateTimeOffset.UtcNow;
            var minutes = (int)(now - since).TotalMinutes;
            var text = HarnessTexts.Fill(ctx.Texts.NoBuildTurn, ("machine", ctx.Options.Machine), ("minutes", minutes), ("hours", (int)TurnlessHold.TotalHours));
            return ($"{text} {ctx.Texts.Signature}", minutes, now + TurnlessHold);
        }

        Task SayTurnless(string text)
        {
            _sailed = true;
            return board.Comment(n, $"{text}\n{Markers.Uncounted}");
        }

        // Held as the analyst's `hand` holds a story, a red too: no analysis or voyage takes it until a hand lifts it.
        async Task<Ending> Held(string words, string why)
        {
            await board.HoldForHand(n, Words(words), ct, Say);
            return new Ending($"{why} — held for a hand until one lifts `{Labels.Stalled}`", "Held");
        }

        if (Out("hand.md") is { Length: > 0 } act)
        {
            if (await NothingToBuild(act) is { } landed) return landed;
            return await Held(act, "asks for a hand");
        }

        if (Out("wall.md") is { Length: > 0 } wall)
        {
            if (await NothingToBuild(wall) is { } landed) return landed;
            if (ctx.Texts.IsRed(title))
            {
                await Say(Words(wall));
                if (await RedQuestion() is { } red) return red;
            }
            IReadOnlyList<int> linked;
            try
            {
                (linked, _) = await WrittenBlockers.Tie(board, n, WrittenBlockers.Named(wall, ctx.Names.Key), ct, ctx.Repos);
            }
            catch (ProviderException)
            {
                await Say(Words(wall));
                throw;
            }
            // Nothing would lift `blocked` off a story with no blocker linked.
            if (linked.Count == 0) return await Held(wall, "a wall that names no story");
            await Say(Words(wall));
            return new Ending("a wall — blocked until it is lifted", "Walled");
        }

        // A change that has to land in another repository first is the analysis's to split and block, never a hand's to rule.
        if (Out("elsewhere.md") is { Length: > 0 } elsewhere)
        {
            if (await NothingToBuild(elsewhere) is { } landed) return landed;
            var routed = await Routed();
            // A product's red carries it with no PR too: its release job reverts nothing past that word (ReleaseJob.Steps).
            await Say(Words(elsewhere) + (routed || ReleaseJob.IsSuiteRed(ctx.Options, title) ? $"\n{Markers.ElsewhereAsked}" : ""));
            return new Ending("needs a change in another repository first — to the analyst", "Reanalyze");
        }

        // A story whose work another story's merge already put on main is the builder's claim, which the analyst's
        // `done` checks against main: never a voyage, whatever was open when the round started.
        if (Out("done.md") is { Length: > 0 } done)
        {
            if (await NothingToBuild(done) is { } landed) return landed;
            await Say(Words(done) + (await Routed() ? $"\n{Markers.ElsewhereAsked}" : ""));
            return new Ending("its work is already on main — to the analyst", "Reanalyze");
        }

        if (Out("ruling.md") is { Length: > 0 } question)
        {
            if (await NothingToBuild(question) is { } landed) return landed;
            await Say($"{Words(question)}\n{Markers.Asked}");
            if (await RedQuestion() is { } red) return red;
            return new Ending("ruling", "Ruling");
        }

        if (Out("handoff.md") is { Length: > 0 } handoff)
        {
            if (await NothingToBuild(handoff) is { } landed) return landed;
            if (pushed)
            {
                await Say(Words(handoff));
                return new Ending("handed off, work pushed", "HandedOff");
            }
            // A hand-off that pushed nothing moved nothing: one that names what it waits for is a wall,
            // and any other counts as a voyage, so a second one in a row goes to the analyst instead
            // of a third builder reading the same note.
            if (!ctx.Texts.IsRed(title) && (await WrittenBlockers.Link(board, n, handoff, ctx.Names.Key, ct, ctx.Repos)).Count > 0)
            {
                await Say(Words(handoff));
                return new Ending("handed off with nothing pushed, waiting on a blocker — blocked until it lands", "Walled");
            }
            if (await MovedUnder(null) is { } movedOff)
            {
                await Say($"{Words(handoff)}\n\n{HeadMoved(movedOff)}");
                return new Ending($"handed off with nothing pushed, PR #{movedOff.Pr} moved under the round — the gate judges its new head");
            }
            if (await OnMainsRed(null) is { } mainsOff) return await WaitsOnMain(mainsOff, handoff);
            if (await CiAgain(null, handoff) is { } ranOff) return ranOff;
            if (Turnless() is { } idle)
            {
                await SayTurnless($"{Words(handoff)}\n\n{idle.Said}");
                return new Ending($"handed off, nothing pushed: no build turn in {idle.Minutes} min", "HandedOff", HeldUntil: idle.Until);
            }
            await Say($"{Words(handoff)}\n{Markers.Voyage}\n{Markers.VoyageFrom(claimedAt)}");
            return new Ending("handed off, nothing pushed", "HandedOff");
        }

        // A branch on the remote this voyage did not go on from is not its work: no PR is opened from it.
        if (Out("pr.md") is { Length: > 0 } words && (pushed || remote.ExitCode == 0 && (await Shell.Run("git", ["merge-base", "--is-ancestor", remote.Output.Trim(), "HEAD"], dir, ct: ct)).ExitCode == 0))
        {
            var open = (await repo.PrsOf(n, "open", ct)).FirstOrDefault(p => p.Head == branch);
            if (open is null)
            {
                var lines = ctx.Markers.Strip(words).Split('\n', 2);
                var prTitle = ctx.Names.Untitled(lines[0]);
                var story = HarnessTexts.Fill(ctx.Texts.PrStory, ("story", $"{ctx.Repo.Name}#{n}"));
                var number = await repo.CreatePr(branch, ctx.Names.PrTitle(n, prTitle.Length > 0 ? prTitle : title),
                    $"{(lines.Length > 1 ? lines[1].Trim() : "")}\n\n{(_carry is null ? "" : $"{_carry}\n{_carried}\n\n")}{story}\n{Markers.TurnFrom(claimedAt)}".TrimStart(), ct, _onto);
                if (_carry is not null) await board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.CarryOpened, ("default", repo.DefaultBranch), ("pr", number))} {ctx.Texts.Signature}\n{Markers.CarryPr(number)}");
                return new Ending($"PR #{number} opened; the gate decides", "Opened");
            }
            if (!pushed)
            {
                if (await MovedUnder(open.Number) is { } moved)
                {
                    await Say(HeadMoved(moved));
                    return new Ending($"PR #{moved.Pr} moved under the round, nothing pushed — the gate judges its new head");
                }
                if (await OnMainsRed(open.Number) is { } mains) return await WaitsOnMain(mains, null);
                if (await Answers(open.Number) is { } answered)
                {
                    var at = answered[..Math.Min(8, answered.Length)];
                    await repo.Comment(open.Number, $"{Words(ctx.Markers.Strip(words))}\n{ctx.Markers.Review("answered", answered)}");
                    await Say($"{HarnessTexts.Fill(ctx.Texts.AnsweredInWords, ("pr", open.Number), ("head", at))} {ctx.Texts.Signature}");
                    return new Ending($"PR #{open.Number} answered in words, nothing pushed — read again at {at}", "Answered");
                }
                if (await Rerun(open.Number) is { } again) return await GatesAgain(again, words);
                if (await CiAgain(open.Number, words) is { } ran) return ran;
                await Say(Said(HarnessTexts.Fill(ctx.Texts.NothingPushed, ("pr", open.Number), ("next", await Next())), claimedAt));
                return new Ending($"PR #{open.Number} open, nothing pushed — dead", Failed: true);
            }
            await repo.Comment(open.Number, Words(ctx.Markers.Strip(words)));
            return new Ending($"PR #{open.Number} updated; the gate decides", "Pushed");
        }

        // An ending the seat wrote before it met the usage wall is read above, as any other: the wall ended only a run that left none.
        if (result.QuotaRefused)
        {
            // The usage wall is no story's fault: it does not count as a dead voyage, nor as a voyage.
            _sailed = true;
            _walled = true;
            await board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.QuotaWall, ("until", HarnessLoop.WallClock((result.QuotaUntil ?? DateTimeOffset.UtcNow.AddHours(1)).ToUniversalTime(), DateTimeOffset.UtcNow)))} {ctx.Texts.Signature}\n{Markers.Uncounted}");
            if ((await ctx.Repos.PrsOf(n, "open", ct)).Count == 0) await ctx.Fire(Item, "Unfinished", n, log, ct);
            return "quota";
        }

        if (await Landed(n, claimedAt, ct))
        {
            return new Ending("landed while the lane sailed", "Landed");
        }

        // The agent's API ended the round, not the story: said with no voyage marker, so it counts toward no
        // `stalled`, and the loop ends the job on the provider, to be sent again after the backoff. The second seat
        // in a row that left no result is a dead voyage, said as one below.
        var silent = "";
        if (result.ApiFailure is { } failure)
        {
            var kind = failure.Exit is null ? Markers.FailedApi : Markers.SilentSeat;
            if (await ctx.ProviderEnded(n, kind, HarnessTexts.Fill(ctx.Texts.VoyageProviderEnded, ("machine", ctx.Options.Machine), ("why", failure.Said)), ct)) throw new AgentApiException(failure, result.Result);
            silent = $"\n{Markers.ProviderEnded(kind)}";
        }

        var why = result.TimedOut ? "timeout" : result.TurnsSpent ? ctx.Texts.TurnsSpent : $"exit {result.ExitCode}";
        // Where the words that follow name no cause.
        var spent = result.TurnsSpent ? $"{ctx.Texts.TurnsSpentFirst} " : "";
        if (await MovedUnder(null) is { } movedDead)
        {
            await Say($"{spent}{HeadMoved(movedDead)}");
            return new Ending($"voyage ended ({why}) with nothing pushed, PR #{movedDead.Pr} moved under the round — the gate judges its new head", OutOfTime: result.TimedOut);
        }
        if (await OnMainsRed(null) is { } mainsDead) return await WaitsOnMain(mainsDead, null) with { OutOfTime = result.TimedOut };
        // A seat that left a PR's words ended by them, and a second silent one in a row is the agent's failure.
        if (silent.Length == 0 && Out("pr.md").Length == 0 && Turnless() is { } cut)
        {
            await SayTurnless($"{spent}{cut.Said}");
            return new Ending($"voyage ended ({why}) with nothing pushed: no build turn in {cut.Minutes} min", "Unfinished", HeldUntil: cut.Until);
        }
        var next = silent.Length > 0 ? $"{ctx.Texts.SeatSilentTwice} {await Next()}" : await Next();
        await Say(Said(HarnessTexts.Fill(ctx.Texts.DeadVoyage, ("why", why), ("pushed", pushed ? ctx.Texts.WorkPushed : ""), ("next", next)), claimedAt) + silent);
        if ((await ctx.Repos.PrsOf(n, "open", ct)).Count == 0) await ctx.Fire(Item, "Unfinished", n, log, ct);
        return new Ending($"dead voyage ({why})", Failed: true, OutOfTime: result.TimedOut);
    }

    // The story rides main: nothing open on its branches and a merge (since `since`, if given) in the
    // repository it is built in — a Stack story's merge is the Stack's, not the default repository's.
    async Task<bool> Landed(int n, DateTimeOffset? since, CancellationToken ct)
    {
        if ((await ctx.Repos.PrsOf(n, "open", ct)).Count > 0) return false;
        // A merge into a line's branch is no landing while the default branch is owed it.
        if (ctx.Repos.Lined && (await CarryOwed(n, await ctx.Board.Labels(n, ct), ct)).Count > 0) return false;
        var repo = await ctx.Repos.RoutedBy(n, await ctx.Board.Labels(n, ct), ct);
        return (await repo.PrsOf(n, "merged", ct)).Any(p => since is null || p.MergedAt >= since);
    }

    // Dead voyages in a row since a hand last lifted a hold or the story was stalled, with `also` (a
    // voyage ending now) after them, and whether it was stalled for dead voyages since anyone's last lift. The stall
    // is read from its label and its comment, not from the lift: the events a lift is read from lag the
    // clear that follows the stall. A stall said before its comment carried `DeadStalled` is known by its
    // notice, which is no voyage: at or after the label, only that notice does not say when its voyage started.
    internal static async Task<(int Tries, bool Stamped)> DeadVoyages(JobContext ctx, int n, CancellationToken ct, (DateTimeOffset From, DateTimeOffset At)? also = null)
    {
        var lift = await ctx.LastLift(n, ct);
        var ended = await ctx.Board.LastLiftByAnyone(n, ct);
        var labeled = (await ctx.Board.LabeledAt(n, [Labels.Stalled], ct)).TryGetValue(Labels.Stalled, out var at) && (lift is null || at > lift) ? at : (DateTimeOffset?)null;
        var login = await ctx.Repo.Login(ct);
        var thread = (await ctx.Board.Comments(n, ct)).Where(c => lift is null || c.At > lift).OrderBy(c => c.At).ToList();
        var stall = thread.LastOrDefault(c => ctx.Markers.Says(c, Markers.DeadStalled, login))?.At;
        var voyages = thread.Where(c => ctx.Markers.Says(c, Markers.Voyage, login)).Select(c => (From: ctx.Markers.VoyageFromOf(c, login), c.At)).ToList();
        var notice = labeled is { } l && voyages.Any(v => v.From is null && v.At >= l);
        var since = new[] { lift, labeled, stall }.Max();
        var said = voyages.Where(v => (since is null || v.At > since) && (labeled is null || v.From is not null)).ToList();
        if (also is { } now) said.Add((now.From, now.At));
        var pushes = await ctx.PushTimes(n, ct);
        return (Count(said, pushes, since), stall is { } s && (ended is null || s > ended) || notice && (ended is null || labeled > ended));
    }

    // A voyage is dead unless a branch of the story moved while it ran (`From`, when its comment says,
    // to its comment): that is progress, and the count starts over. A move before it started, since the
    // last voyage's comment, breaks the run, so it is the first of a new one; a move before even that
    // forgives nothing. A comment that does not say when its voyage started spans from the last one.
    internal static int Count(IReadOnlyList<(DateTimeOffset? From, DateTimeOffset At)> said, IReadOnlyList<DateTimeOffset> pushes, DateTimeOffset? since)
    {
        var tries = 0;
        var prev = since ?? DateTimeOffset.MinValue;
        foreach (var (from, at) in said)
        {
            var start = from is { } f && f > prev ? f : prev;
            if (pushes.Any(p => p > start && p < at)) tries = 0;
            else if (pushes.Any(p => p > prev && p <= start)) tries = 1;
            else tries++;
            prev = at;
        }
        return tries;
    }
}
