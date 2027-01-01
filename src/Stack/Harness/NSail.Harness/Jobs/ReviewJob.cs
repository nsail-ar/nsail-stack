// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Harness.Agents;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// The reviewer, cold, bound to the PR and never to whoever built it. It reports; the rules decide:
//   clean + CI green + head unchanged -> land
//   findings -> another round, at most three; findings on the fourth read -> `stalled`
//   ruling   -> a crack in the story's logic: back to Analyze
//   no verdict -> `stalled`, loud, never a silent retry; none because the agent's API ended the seat
//                 is the provider's: said on the story, and read again after the backoff
// From the third read on a read is NARROW: the delta since the last read, whether the earlier
// findings closed, what the merge with main broke, and any defect in what the story delivers.
public sealed class ReviewJob(WorkItem item, JobContext ctx, JobHistory history) : IJob
{
    const string FindingsFile = ".review.md";

    // Where a prompt places a narrow read's words: filled with them, or with nothing on a read that is not
    // narrow. A prompt without it gets them after its last line.
    const string NarrowSlot = "__NARROW__";

    public WorkItem Item { get; } = item;

    JobStep Step => ctx.StepOf(Item);

    AgentOptions Seat => Step.Agent!;

    // The PR's repository (a gated one's, RepositoryOptions.Gated) and its slots.
    IRepository Repo => ctx.RepoOf(Item);

    Workspace Workspace => ctx.WorkspaceOf(Repo);

    // Its head is judged by the harness's gate, not by a CI of the code host's.
    bool Gated => ctx.Options.Gate && ctx.Repos.Gates(Repo.Name);

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var prNumber = Item.Pr!.Value;
        var board = ctx.Board;
        var log = ctx.Logs.CreateLogger($"review{ctx.Where(Repo)}#{prNumber}");

        var pr = await Repo.Pr(prNumber, ct);
        if (!pr.Open) return new JobOutcome($"PR #{prNumber} is not open", Idle: true);
        var head = pr.HeadRef;
        var sha = pr.HeadSha;
        var n = ctx.Names.StoryOf(pr.Title, head);

        // `no-carry` put on a story whose carry is open: the carry is closed, never landed, and the story's
        // merge into its line is its landing.
        if (n is { } waived && ctx.Names.IsCarry(head) && ctx.Repos.IsDefault(Repo.Name) && (pr.Base.Length == 0 || pr.Base == Repo.DefaultBranch)
            && (await board.Labels(waived, ct)).Contains(Labels.NoCarry))
        {
            await Repo.ClosePr(prNumber, JobContext.Signed(HarnessTexts.Fill(ctx.Texts.CarryClosed, ("story", ctx.Names.Ref(waived)), ("default", Repo.DefaultBranch)), Seat), ct);
            if (await Carries.Waived(ctx, waived, ct) is { } settled) await board.Comment(waived, settled);
            return new Ending($"PR #{prNumber} closed: {ctx.Names.Ref(waived)} wears {Labels.NoCarry}", "Clean").Outcome(null);
        }

        // The carry's PR is on its story for the day a hand closes it (DevJob.CarryShut): said here where the job that
        // opened it died before its word.
        if (n is { } carried && ctx.Names.IsCarry(head) && ctx.Repos.IsDefault(Repo.Name) && (pr.Base.Length == 0 || pr.Base == Repo.DefaultBranch))
        {
            var login = await Repo.Login(ct);
            if (!(await board.Comments(carried, ct)).Any(c => ctx.Markers.Wrote(c, login) && Markers.CarryPrIn(c.Body) == prNumber))
            {
                await board.Comment(carried, $"{HarnessTexts.Fill(ctx.Texts.CarryOpened, ("default", Repo.DefaultBranch), ("pr", prNumber))} {ctx.Texts.Signature}\n{Markers.CarryPr(prNumber)}");
            }
        }

        // A head already read clean, whose green lapsed under it: it lands with no second read once
        // gated again.
        if (Step.Worker.Merge && n is { } approved
            && ctx.Markers.ReviewAt(ctx.Markers.Bodies(await Repo.Thread(prNumber, ct), await Repo.Login(ct)), sha) == "approved"
            && await CiAt(head, sha, pr, ct) == CiState.Green)
        {
            if (await Selecting(prNumber, sha, ct) is { } running)
            {
                if (running.Story is { } lost)
                {
                    await Repo.SetStatus(sha, Markers.ReviewContext, "success", HarnessTexts.Fill(running.Status, ("pr", prNumber)), ct);
                    await board.Comment(approved, JobContext.Signed(HarnessTexts.Fill(lost, ("pr", prNumber)), Seat) + $"\n{Markers.Uncounted}");
                }
                return new JobOutcome($"approved — {running.Why}", Idle: true);
            }
            if (await Behind(prNumber, approved, ct) is { } ahead) return new JobOutcome($"approved — waits for #{ahead}, ahead in the merge queue", Idle: true);
            if (await Lapsed(prNumber, sha, () => Workspace.Prepare(slot, sha), log, ct) is { } moved) return new JobOutcome($"approved — main moved under its gate ({moved[..Math.Min(8, moved.Length)]}): gated again", Idle: true);
            return (await Land(prNumber, sha, approved, HarnessTexts.Fill(ctx.Texts.Merged, ("pr", prNumber), ("title", pr.Title)), log, ct, pr)).Outcome(null);
        }

        // A release red's fix whose every failed test the analysis found stale, or the harness's own revert
        // of a complex red's culprits, lands on its green with no read: an obvious fix's review is a story
        // of its own, filed after it.
        if (Step.Worker.Merge && n is { } red && await Unread(red, pr, log, ct) is { } said && await CiAt(head, sha, pr, ct) == CiState.Green)
        {
            if (await Selecting(prNumber, sha, ct) is { } running) return new JobOutcome($"unread — {running.Why}", Idle: true);
            if (await Lapsed(prNumber, sha, () => Workspace.Prepare(slot, sha), log, ct) is { } moved) return new JobOutcome($"unread — main moved under its gate ({moved[..Math.Min(8, moved.Length)]}): gated again", Idle: true);
            var landed = await Land(prNumber, sha, red, said.Merged, log, ct, pr);
            if (!landed.Failed && said.Obvious) await FileReview(red, prNumber, pr.Title, log, ct);
            return landed.Outcome(null);
        }

        if (n is { } s0) await board.AddLabels(s0, Labels.Review);

        var started = DateTimeOffset.UtcNow;
        var doctrine = await ctx.Workspace.PrepareDoctrine(slot);
        var dir = await Workspace.Prepare(slot);
        await Shell.Git(ct, dir, "checkout", "-q", "--detach", "-f", sha);

        var (reads, last) = await PriorReads(prNumber, dir, ct);

        // No review on a red or unsettled head: the story goes back to the queue.
        var ci = await CiAt(head, sha, pr, ct);
        if (ci != CiState.Green)
        {
            if (n is { } s1)
            {
                await board.RemoveLabel(s1, Labels.Review);
                await board.Comment(s1, JobContext.Signed(HarnessTexts.Fill(ctx.Texts.ReviewNotGreen, ("pr", prNumber), ("ci", ci)), Seat) + $"\n{Markers.Uncounted}");
            }
            return new JobOutcome($"CI {ci} — not reviewed", Idle: true);
        }

        var env = await ctx.LaneEnv(started.AddMinutes(Step.Minutes), Item, Step, ct);
        await using (var w = new StreamWriter(logPath, append: true) { AutoFlush = true })
        {
            await w.WriteLineAsync($"== review{ctx.Where(Repo)} PR #{prNumber} at {sha[..8]} (story {n?.ToString(CultureInfo.InvariantCulture) ?? "-"}, reads {reads}) on {ctx.Options.Machine} slot {slot}");
            await ctx.Prepare(doctrine, env, w, ct);
        }
        File.Delete(Path.Combine(dir, FindingsFile));

        // What the board and the repository hold about the story and its PRs, on disk: the seat reads it
        // there and holds no token.
        var voyage = Path.Combine(dir, ".voyage");
        await ctx.Remove(voyage, ct);
        Directory.CreateDirectory(voyage);
        var dossier = new StoryDossier(ctx, history);
        if (n is { } sd)
        {
            await dossier.WriteStory(sd, voyage, ct);
            await dossier.WritePrs(sd, voyage, ct);
        }

        var result = await ctx.RunSeat(new AgentRun(
            await Prompt(doctrine, prNumber, pr.Base, n, reads, last, ct, await CarryOf(pr, n, ct)),
            dir, Seat.Model,
            Access: AgentAccess.Reader,
            MaxTurns: 200,
            Timeout: TimeSpan.FromMinutes(Step.Minutes),
            Env: ctx.SeatEnv(env),
            LogPath: logPath,
            Marketplace: doctrine), ct, n);

        var ending = await Decide(prNumber, n, sha, head, Path.Combine(dir, FindingsFile), result, log, ct);
        return ending.Outcome(result.QuotaRefused ? result.QuotaUntil ?? DateTimeOffset.UtcNow.AddHours(1) : null);
    }

    // What a carry's reviewer reads it against besides its story: the story's newest merge into a line's branch,
    // whose change the PR brings to the default one. Empty for any other PR.
    async Task<string> CarryOf(PullRequest pr, int? story, CancellationToken ct)
    {
        if (story is not { } n || !ctx.Names.IsCarry(pr.HeadRef) || !ctx.Repos.IsDefault(Repo.Name)) return "";
        var merged = (await Repo.PrsOf(n, "merged", ct)).Where(p => p.MergeSha is not null && ReleaseJob.IsLineBranch(p.Base)).MaxBy(p => p.MergedAt);
        return merged is null ? "" : $", as the carry of what merged into `{merged.Base}` as `{merged.MergeSha}` (PR #{merged.Number}): the same change, on `origin/{Repo.DefaultBranch}`";
    }

    async Task<string> Prompt(string doctrine, int pr, string onto, int? story, int reads, string? last, CancellationToken ct, string carry = "")
    {
        // The branch the PR merges into: the slot's preparation fetched every branch of the remote, so the
        // seat reads it as `origin/<it>`.
        var onBase = onto.Length > 0 ? onto : Repo.DefaultBranch;
        var text = await SeatPrompt.Read(doctrine, Seat, new Dictionary<string, string>
        {
            ["PR"] = pr.ToString(CultureInfo.InvariantCulture),
            ["REPO"] = Repo.Name,
            ["BASE"] = onBase,
            ["FINDINGS"] = FindingsFile,
            ["AGAINST"] = story is { } s ? $"against its story, {ctx.Names.Ref(s)} (`.voyage/story.md`){carry}" : "against its own description",
        }, ct);
        string? narrow = null;
        if (reads >= 2 && (Seat.NarrowPrompt ?? Seat.NarrowPromptFile) is not null)
        {
            narrow = await SeatPrompt.Read(doctrine, Seat.NarrowPrompt, Seat.NarrowPromptFile, new Dictionary<string, string>
            {
                ["READS"] = reads.ToString(CultureInfo.InvariantCulture),
                ["LAST"] = last ?? "",
                ["BASE"] = onBase,
            }, ct);
        }
        if (text.Contains(NarrowSlot, StringComparison.Ordinal)) return text.Replace(NarrowSlot, narrow?.Trim() ?? "", StringComparison.Ordinal);
        return narrow is null ? text : $"{text.TrimEnd()}\n\n{narrow}";
    }

    // Reads with findings, or own reds at the gate (GateJob), a PR takes before its story is stalled.
    internal const int RoundsMost = 4;

    internal async Task<Ending> Decide(int prNumber, int? n, string sha, string head, string findings, AgentResult result, ILogger log, CancellationToken ct)
    {
        var board = ctx.Board;
        var text = File.Exists(findings) ? await File.ReadAllTextAsync(findings, ct) : "";
        var first = text.Split('\n').FirstOrDefault()?.Trim() ?? "";
        var kind = first switch
        {
            "VERDICT: clean" => "clean",
            "VERDICT: findings" => "findings",
            "VERDICT: ruling" => "ruling",
            _ => null,
        };

        if (kind is null)
        {
            if (result.QuotaRefused)
            {
                if (n is { } q) await board.RemoveLabel(q, Labels.Review);
                return "quota — no verdict, story back in the queue";
            }
            // The agent's API ended the read, not the PR: said as such, and the loop ends the job on the
            // provider, so the story is not stalled and is reviewed again after the backoff. A seat whose process
            // left no result is no such end here: nothing bounds a review sent again for it, so it is a read with no verdict.
            if (result.ApiFailure is { Exit: null } failure)
            {
                if (n is { } p) await ctx.ProviderEnded(p, Markers.FailedApi, HarnessTexts.Fill(ctx.Texts.ReviewProviderEnded, ("pr", prNumber), ("machine", ctx.Options.Machine), ("why", failure.Said)), ct);
                throw new AgentApiException(failure, result.Result);
            }
            if (n is { } s) await Stall(s, (result.TurnsSpent ? $"{ctx.Texts.TurnsSpentFirst} " : "") + HarnessTexts.Fill(ctx.Texts.ReviewNoVerdict, ("pr", prNumber)), log, ct);
            return new Ending("no verdict — stalled", Failed: true, OutOfTime: result.TimedOut);
        }

        // A green that lapsed stands as an approval: the head is gated again and lands with no second read.
        // One with an approved head still open before it waits for it the same way, gated on nothing new.
        var selecting = kind == "clean" && Step.Worker.Merge && n is not null ? await Selecting(prNumber, sha, ct) : null;
        var behind = selecting is null && kind == "clean" && Step.Worker.Merge && n is { } landing ? await Behind(prNumber, landing, ct) : null;
        var moved = selecting is null && behind is null && kind == "clean" && Step.Worker.Merge && n is not null ? await Lapsed(prNumber, sha, () => Task.FromResult(Path.GetDirectoryName(findings)!), log, ct) : null;
        moved ??= behind is { } b ? $"#{b}" : selecting?.Why;
        // The marker counts rounds; the body is what people read.
        var body = JobContext.Stamped(ctx.Markers.Strip(string.Join('\n', text.Split('\n').Skip(1))).TrimEnd(), Seat) + "\n\n" + ctx.Markers.Review(kind == "clean" && (!Step.Worker.Merge || moved is not null) ? "approved" : kind, sha);
        await Repo.Comment(prNumber, body);

        // What a narrow read saw out of its scope stays in that comment, on the record: it is not
        // filed as a story of its own, which bred follow-ups faster than the queue closed them.
        if (n is not { } story) return $"{kind} — PR is no story's, reviewed only";

        if (kind == "ruling")
        {
            await board.RemoveLabel(story, Labels.Review);
            if (ctx.Texts.IsRed((await board.Story(story, ct)).Title))
            {
                await board.Comment(story, $"{ctx.Texts.RedQuestion} {ctx.Texts.Signature}\n\n{body}");
                return new Ending("a release red's crack — back to its builder", "Findings");
            }
            await board.Comment(story, $"{HarnessTexts.Fill(ctx.Texts.ReviewStoryCrack, ("pr", prNumber), ("branch", head))}\n\n{body}");
            return new Ending("ruling — back to Analyze", "Ruling");
        }

        if (kind == "findings")
        {
            // Counted from the last time a hand lifted a hold. A story the analysis sent back gets no rounds
            // anew: a loop that renews its own allowance never stops, so its next findings stall it again.
            var since = await ctx.LastLift(story, ct);
            var rounds = ctx.Markers.Findings(ctx.Markers.Bodies((await Repo.Thread(prNumber, ct)).Where(b => since is null || b.At > since), await Repo.Login(ct))).Count;
            if (rounds >= RoundsMost)
            {
                await Stall(story, HarnessTexts.Fill(ctx.Texts.ReviewFourthRead, ("pr", prNumber)), log, ct);
                return new Ending("fourth read with findings — stalled", Failed: true);
            }
            await board.RemoveLabel(story, Labels.Review);
            // Ready with findings at this head (the Findings event): the planner sends it to a round.
            return new Ending($"findings — round {rounds}", "Findings");
        }

        var now = await Repo.Pr(prNumber, ct);
        await board.RemoveLabel(story, Labels.Review);
        if (now.HeadSha != sha) return "clean, but the head moved during the read";
        if (!Step.Worker.Merge)
        {
            await Repo.SetStatus(sha, Markers.ReviewContext, "success", HarnessTexts.Fill(ctx.Texts.Approved, ("pr", prNumber)), ct);
            return await Approve("clean — approved, a hand merges");
        }
        if (selecting is { } wait)
        {
            await Repo.SetStatus(sha, Markers.ReviewContext, "success", HarnessTexts.Fill(wait.Status, ("pr", prNumber)), ct);
            if (wait.Story is { } said) await board.Comment(story, JobContext.Signed(HarnessTexts.Fill(said, ("pr", prNumber)), Seat));
            return await Approve($"clean — approved, {wait.Why}");
        }
        if (behind is { } queuedAhead)
        {
            await Repo.SetStatus(sha, Markers.ReviewContext, "success", HarnessTexts.Fill(ctx.Texts.Approved, ("pr", prNumber)), ct);
            return await Approve($"clean — approved, waits for #{queuedAhead}, ahead in the merge queue");
        }
        if (moved is not null)
        {
            await Repo.SetStatus(sha, Markers.ReviewContext, "success", HarnessTexts.Fill(ctx.Texts.ApprovedLapsed, ("pr", prNumber)), ct);
            await board.Comment(story, JobContext.Signed(HarnessTexts.Fill(ctx.Texts.MergeLapsed, ("pr", prNumber)), Seat));
            return await Approve("clean — approved, main moved under its gate: gated again");
        }
        return await Land(prNumber, sha, story, HarnessTexts.Fill(ctx.Texts.Merged, ("pr", prNumber), ("title", now.Title)), log, ct, now);

        // The gate's red, or its second run out of time in a row, may have stalled the story while it was read: the
        // Approved event would lift that stall.
        async Task<Ending> Approve(string said)
        {
            if (Gated && (await board.Labels(story, ct)).Contains(Labels.Stalled)
                && Markers.GateAt(ctx.Markers.Bodies(await Repo.Thread(prNumber, ct), await Repo.Login(ct)), sha) == CiState.Red)
            {
                return $"{said} — its gate's red stalled the story";
            }
            if (Gated && (await board.Labels(story, ct)).Contains(Labels.Stalled) && await board.HeldForHand(story, ctx.Markers, await ctx.Repo.Login(ct), ct))
            {
                return $"{said} — its story is held for a hand";
            }
            return new Ending(said, "Approved");
        }
    }

    // What a PR that lands with no read says on its merge, and whether it is an obvious fix; null for any
    // other PR, and for one whose gate found a test the red names gone by its name (Markers.NamedGone). A PR
    // onto the default branch of a suite's red story is one when its triage (RedTriage) is
    // obvious and its diff touches only test projects — its merge quotes each sentence the fix rests on —
    // or when its triage is complex and its head is the revert the harness pushed (CulpritRevert). An
    // obvious triage on a diff that touches anything else is refused, said on the story, and the PR is
    // read as any other. So is the carry of a fix from its line's branch while its head is the one the harness
    // picked (DevJob): no hand wrote it, and its gate is its proof.
    async Task<(string Merged, bool Obvious)?> Unread(int story, PullRequest pr, ILogger log, CancellationToken ct)
    {
        if (pr.Base.Length > 0 && pr.Base != Repo.DefaultBranch || !ctx.Repos.IsDefault(Repo.Name)) return null;
        if (ctx.Names.IsCarry(pr.HeadRef))
        {
            var harness = await Repo.Login(ct);
            var picked = (await ctx.Board.Comments(story, ct)).Any(c => ctx.Markers.Says(c, Markers.Carry(pr.HeadSha), harness));
            return picked ? (HarnessTexts.Fill(ctx.Texts.CarryMerged, ("pr", pr.Number), ("title", pr.Title)), false) : null;
        }
        var (title, body, _) = await ctx.Board.Story(story, ct);
        if (!ctx.Texts.IsRed(title) || title.StartsWith(ctx.Texts.MainRedTitle, StringComparison.Ordinal)) return null;
        var login = await Repo.Login(ct);
        var comments = await ctx.Board.Comments(story, ct);
        if (RedTriage.Of(comments, c => ctx.Markers.Wrote(c, login)) is not { } triage) return null;
        if (ctx.Markers.Bodies(await Repo.Thread(pr.Number, ct), login).Any(b => b.Contains(Markers.NamedGone(pr.HeadSha), StringComparison.Ordinal))) return null;
        if (triage.Kind == RedTriage.Complex)
        {
            return comments.Any(c => ctx.Markers.Says(c, Markers.Revert(pr.HeadSha), login))
                ? (HarnessTexts.Fill(ctx.Texts.RevertMerged, ("pr", pr.Number), ("title", pr.Title)), false) : null;
        }
        if (triage.Kind != RedTriage.Obvious) return null;
        // A red that came after the sort is not sorted: its tests must each be the triage's.
        if (ReleaseJob.FailedOf(comments, body) is not { } failed || failed.Any(f => triage.Tests.All(t => t.Test != f))) return null;
        var files = await Repo.Files(pr.Number, ct);
        if (!RedTriage.TestOnly(files))
        {
            var outside = files.Where(f => !RedTriage.TestOnly([f])).Take(10).Select(f => $"`{f}`");
            log.LogInformation("PR #{Pr}: obvious refused, its diff touches more than test projects", pr.Number);
            // Said once per PR: every round of its read asks again.
            if (!comments.Any(c => ctx.Markers.Says(c, Markers.ObviousRefused(pr.Number), login)))
            {
                await ctx.Board.Comment(story, $"{JobContext.Signed(HarnessTexts.Fill(ctx.Texts.ObviousRefused, ("pr", pr.Number), ("files", string.Join(", ", outside))), Seat)}\n{Markers.ObviousRefused(pr.Number)}");
            }
            return null;
        }
        var said = string.Join("\n", triage.Tests.Select(t => $"- `{t.Test}`: {t.Said}"));
        return (HarnessTexts.Fill(ctx.Texts.ObviousMerged, ("pr", pr.Number), ("title", pr.Title), ("said", said)), true);
    }

    // The cold read an obvious fix landed without: a story of its own in Ready, whose finding reopens the red.
    async Task FileReview(int red, int pr, string title, ILogger log, CancellationToken ct)
    {
        try
        {
            var labels = (await ctx.Board.Labels(red, ct)).Where(l => l == Labels.P1 || l.StartsWith(Labels.AreaPrefix, StringComparison.Ordinal)).ToList();
            var review = await ctx.Board.CreateStory(HarnessTexts.Fill(ctx.Texts.ObviousReviewTitle, ("pr", pr)),
                $"{HarnessTexts.Fill(ctx.Texts.ObviousReviewBody, ("pr", pr), ("title", title), ("story", ctx.Names.Ref(red)))}\n\n{ctx.Texts.Signature}", [.. labels], ct);
            await ctx.Board.SetStage(review, Stages.Ready, ct);
            await ctx.Board.Comment(red, JobContext.Signed(HarnessTexts.Fill(ctx.Texts.ObviousReviewFiled, ("pr", pr), ("story", ctx.Names.Ref(review))), Seat));
        }
        catch (ProviderException e)
        {
            log.LogError("PR #{Pr}: landed obvious, and its review story was not filed: {Error}", pr, e.Message);
            await ctx.Board.Comment(red, JobContext.Signed(HarnessTexts.Fill(ctx.Texts.ObviousReviewNotFiled, ("pr", pr), ("error", e.Message)), Seat));
        }
    }

    // The whole green ending: merge, then say what landed; the move to Merged and the claim's release
    // are the Clean event's (WorkerTypes). A story with a half still open is StillOpen instead — back
    // to Ready: it rides main only when nothing of it is left open. A merge into a line's branch is Carry: the
    // fix is owed to the default branch by a PR of its own, unless the story wears `no-carry`.
    async Task<Ending> Land(int pr, string sha, int story, string what, ILogger log, CancellationToken ct, PullRequest read)
    {
        var board = ctx.Board;
        try
        {
            await Repo.Merge(pr, sha, ct);
        }
        catch (ProviderException e)
        {
            log.LogWarning("PR #{Pr} did not merge: {Error}", pr, e.Message);
            await board.Comment(story, JobContext.Signed(HarnessTexts.Fill(ctx.Texts.MergeRefused, ("pr", pr)), Seat));
            await ctx.Fire(Item, "MergeRefused", story, log, ct);
            return new Ending("clean, merge refused — back to Ready", Failed: true);
        }

        var rest = (await ctx.Repos.PrsOf(story, "open", ct)).Where(p => !(p.Number == pr && p.Repo == Repo.Name)).ToList();
        if (rest.Count > 0)
        {
            var list = string.Join(", ", rest.Select(p => $"#{p.Number}"));
            await board.Comment(story, JobContext.Signed($"{what}\n\n{HarnessTexts.Fill(ctx.Texts.StillOpen, ("prs", list))}", Seat));
            return new Ending($"merged, {list} still open — Ready", "StillOpen");
        }

        if (ctx.Repos.IsDefault(Repo.Name) && ReleaseJob.IsLineBranch(read.Base) && !(await board.Labels(story, ct)).Contains(Labels.NoCarry))
        {
            await board.Comment(story, $"{JobContext.Signed(HarnessTexts.Fill(ctx.Texts.LineLanded, ("branch", read.Base), ("pr", pr), ("title", read.Title), ("default", Repo.DefaultBranch)), Seat)}\n{Markers.LineMerged(pr)}");
            return new Ending($"merged into {read.Base} — Ready, for its carry to {Repo.DefaultBranch}", "Carry");
        }

        // A merge into a line that `no-carry` makes the story's landing is settled as it is said.
        var settles = ctx.Repos.IsDefault(Repo.Name) && ReleaseJob.IsLineBranch(read.Base) ? $"\n{Markers.Carried([pr])}" : "";
        await board.Comment(story, $"{JobContext.Signed(what, Seat)}{settles}");
        return new Ending("landed", "Clean");
    }

    // Why a clean read cannot land on its head's gate as the thread holds it after the read: the read ran
    // beside the selected run its green owes (GateJob), which may have taken that green back meanwhile —
    // a red, a wait on main's own red, or a lapse — or goes on still. Null when the green stands and no
    // selected run is owed or it said green. One owed past its clock with nothing said lost its job: the
    // green is taken back, so the head is gated again, and it lands after with no second read. Status is
    // the review status's words; Story, what the story is told, if anything.
    async Task<(string Why, string Status, string? Story)?> Selecting(int pr, string sha, CancellationToken ct)
    {
        if (!Gated) return null;
        var bodies = ctx.Markers.Bodies(await Repo.Thread(pr, ct), await Repo.Login(ct));
        switch (Markers.GateAt(bodies, sha))
        {
            case CiState.Green:
                break;
            case CiState.Red:
                return ("its gate went red during the read", ctx.Texts.ApprovedRed, null);
            case CiState.Pending:
                return ("its gate waits for main's own red to move", ctx.Texts.ApprovedRed, null);
            default:
                return ("its green was taken back during the read: gated again", ctx.Texts.ApprovedRed, null);
        }
        if (Markers.SelectedAt(bodies, sha) is not { State: CiState.Pending } owed) return null;
        if (owed.Until > DateTimeOffset.UtcNow) return ("waits for its selected run", ctx.Texts.Approved, null);
        await Repo.Comment(pr, $"{HarnessTexts.Fill(ctx.Texts.GateSelectedLost, ("sha", sha[..8]))}\n\n{ctx.Texts.Signature}\n{Markers.GateLapsed(sha, Markers.GatedOn(bodies, sha))}");
        return ("its selected run said nothing by its clock: gated again", ctx.Texts.ApprovedLapsed, ctx.Texts.MergeSelectedLost);
    }

    // The oldest head before this one that holds a place in the merge queue (MergeQueue): this one lands
    // after it. Read off the repository as it stands, not off the stack the green recorded: a head read
    // clean since that gate is a wait too, and one the gate stacked that is gone, moved on or sent back is
    // none — the tree tells. A red's fix waits for nothing: the planner's queue puts it
    // behind nothing (MergeQueue).
    async Task<int?> Behind(int pr, int story, CancellationToken ct)
    {
        var title = (await ctx.Board.Story(story, ct)).Title;
        if (!Gated || ctx.Texts.IsRed(title)) return null;
        var onto = (await Repo.Pr(pr, ct)).Base;
        if (onto.Length > 0 && onto != Repo.DefaultBranch) return null;
        var login = await Repo.Login(ct);
        foreach (var ahead in (await Repo.OpenPrs(ct)).Where(o => o.Number < pr && (o.Base.Length == 0 || o.Base == Repo.DefaultBranch) && o.Ci != CiState.Conflict).OrderBy(o => o.Number))
        {
            // Only one that can land as it stands is a wait, as the planner's queue reckons it: read clean,
            // gated green or not judged yet, and its story one a gate takes (a PR naming none, or one in a
            // stage no gate judges, is never judged) held by no hand or job.
            var thread = ctx.Markers.Bodies(await Repo.Thread(ahead.Number, ct), login);
            if (ctx.Markers.ReviewAt(thread, ahead.Sha) != "approved") continue;
            if (Markers.GateAt(thread, ahead.Sha) is not (null or CiState.Green)) continue;
            if (ctx.Names.StoryOf(ahead.Title, ahead.Head) is not { } its) continue;
            if (!Stages.Judged(await ctx.Board.StageOf(its, ct))) continue;
            if ((await ctx.Board.Labels(its, ct)).Overlaps(Planner.Holds)) continue;
            return ahead.Number;
        }
        return null;
    }

    // A green is of the base its gate merged: the default branch, or the pin's branch a red
    // its tests left is fixed on. Before a merge, when that branch has since changed a project the head
    // changes or builds on (or the head one that change builds on), the green has lapsed: said on the
    // PR, and the head is gated again. What moved elsewhere leaves it standing, since nothing the gate
    // judged reads it. The base head it lapsed at, or null.
    async Task<string?> Lapsed(int pr, string sha, Func<Task<string>> checkout, ILogger log, CancellationToken ct)
    {
        if (!Gated || ctx.BuilderOf(Repo) is not { } builder) return null;
        var bodies = ctx.Markers.Bodies(await Repo.Thread(pr, ct), await Repo.Login(ct));
        if (Markers.GatedOn(bodies, sha) is not { } gated) return null;
        var stack = Markers.StackOf(bodies, sha);
        var onto = (await Repo.Pr(pr, ct)).Base;
        var dir = await checkout();
        var main = await Workspace.RemoteTip(dir, onto.Length == 0 ? null : onto);
        // A stacked green is of more than main: its heads must land first, or it is gated again.
        if (main == gated && stack is not { Ahead.Count: > 0 }) return null;

        await Shell.Git(ct, dir, "checkout", "-q", "--detach", "-f", sha);
        bool? meets = null;
        if ((await Shell.Run("git", ["merge", "--no-edit", "-q", main], dir, ct: ct)).ExitCode == 0)
        {
            // The tree it would land is the tree its gate tested: the green stands, whatever moved. A
            // stack that tested other heads beside it lapses unless it is that tree.
            var tree = await Shell.Git(ct, dir, "rev-parse", "HEAD^{tree}");
            meets = stack switch
            {
                { Tree: var tested } when tested == tree => false,
                { Ahead.Count: > 0 } => true,
                _ => await builder.Meets(dir, gated, main, ct),
            };
        }
        else
        {
            await Shell.Run("git", ["merge", "--abort"], dir);
        }
        await Shell.Git(ct, dir, "checkout", "-q", "--detach", "-f", sha);
        if (meets == false) return null;

        log.LogInformation("PR #{Pr}: green on {Gated} lapsed at {Sha} — main is {Main}", pr, gated[..Math.Min(8, gated.Length)], sha[..Math.Min(8, sha.Length)], main[..8]);
        var text = HarnessTexts.Fill(ctx.Texts.GateLapsed, ("gated", gated[..Math.Min(8, gated.Length)]), ("main", main[..8]));
        await Repo.Comment(pr, HarnessTexts.Fill(ctx.Texts.GateVerdict, ("word", "lapsed"), ("sha", sha[..Math.Min(8, sha.Length)]), ("text", text))
            + $"\n\n{ctx.Texts.Signature}\n{Markers.GateLapsed(sha, main)}");
        try
        {
            await Repo.SetStatus(sha, Markers.GateContext, "pending", $"main moved under its gate at {main[..8]}: gated again", ct);
        }
        catch (ProviderException e)
        {
            log.LogDebug("no gate status on {Sha}: {Error}", sha[..Math.Min(8, sha.Length)], e.Message);
        }
        return main;
    }

    async Task Stall(int story, string why, ILogger log, CancellationToken ct)
    {
        await ctx.Board.AddLabels(story, Labels.Stalled);
        await ctx.Board.RemoveLabel(story, Labels.Review);
        await ctx.Fire(Item, "Stalled", story, log, ct);
        await ctx.Board.Comment(story, JobContext.Signed(why, Seat));
    }

    // Earlier reads with findings, oldest first; the last one's sha is where a narrow read starts.
    async Task<(int Reads, string? Last)> PriorReads(int pr, string dir, CancellationToken ct)
    {
        var shas = ctx.Markers.Findings(ctx.Markers.Bodies(await Repo.Thread(pr, ct), await Repo.Login(ct)));
        var last = shas.LastOrDefault();
        if (last is not null && (await Shell.Run("git", ["cat-file", "-e", $"{last}^{{commit}}"], dir)).ExitCode != 0) last = null;
        return (shas.Count, last);
    }

    async Task<CiState> CiAt(string branch, string sha, PullRequest pr, CancellationToken ct)
    {
        if (pr.Conflicting) return CiState.Conflict;
        if (Gated)
        {
            var bodies = ctx.Markers.Bodies(await Repo.Thread(Item.Pr!.Value, ct), await Repo.Login(ct));
            return Markers.GateAt(bodies, sha) ?? CiState.Pending;
        }
        return await Repo.Ci(branch, sha, ct);
    }
}
