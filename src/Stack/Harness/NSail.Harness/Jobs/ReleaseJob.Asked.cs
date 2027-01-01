// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// The cut a release issue asks for (ReleaseIssues), which is the product's cut but for what the issue
// decides: its version is the one its milestone names (a preview's, the next one), it is cut with nothing
// new under the product's paths when it names a version, and a red sends no last green. The issue
// stands In-Progress from the cut's start and is its log: what is cut and where, the red it found, the
// hold that red waits under, the tag and what it carries — and it closes on publishing, never to be cut
// again. The red hangs from it, and the job that takes that red on from another's finds the issue by
// what was said there.
// A cut that needs a check (WorkerOptions.Needs) is cut where the check's newest verdict stands, when
// that commit holds what every story of the issue's scope landed — with no scope, when it is no older
// than the commit the issue asked at; when it does not, or the verdict is a red behind main's head, the
// job asks for the check on main's head (Markers.AskedContext) and waits for its green.
public sealed partial class ReleaseJob
{
    // What the cut a release issue asks for says of itself (its Why): the issue is its story.
    public static string AskedBy(int issue)
    {
        return $"asked by #{issue}";
    }

    bool ByIssue => Item.Story is { } n && Item.Why == AskedBy(n);

    // The release issue this job cuts for, once read under its lock.
    ReleaseBrief? _asked;

    // The release this one follows (LastRelease), read with the issue: what this one carries is what came since.
    string? _before;

    // Whether the release this job cuts is a fix of a line (`X.Y.Z`, Z above 0): cut from the line's branch
    // (LineBranch), never from the default one.
    bool Fix => _asked?.Version is { } version && !ReleaseVersion.OpensLine(version);

    // Whether it is cut from its line's branch: a fix always, and any release past its first build.
    bool OnLine => Fix || Rebuilt;

    bool Rebuilt => _asked is { Run.Last: not null };

    // The line's branch it is cut from, once its cut began, and whether the remote has it: one that is
    // missing is made at the line's newest tag once nothing refuses the fix.
    string? _line;
    bool _lineThere;

    // The newest tag of the version's line under it, of the ones this git holds; null with none.
    internal static async Task<string?> LastOfLine(string prefix, string version, string dir, CancellationToken ct)
    {
        var start = $"{prefix}v";
        var tags = (await Shell.GitOut(ct, dir, "tag", "--list", $"{start}{ReleaseVersion.LineOf(version)}.*")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return ReleaseVersion.Last(prefix, tags.Where(t => ReleaseVersion.Read(t[start.Length..]) is { } under && ReleaseVersion.Compare(under, version) < 0));
    }

    // The release a cut follows. A fix follows its line's newest tag under it. Any other cut follows the
    // product's newest published release that is no fix on a line's branch the cut's head does not hold: such a
    // fix says nothing of what the default branch carries.
    async Task<string?> LastRelease(string p, string prefix, string dir, string head, CancellationToken ct)
    {
        var start = $"{prefix}v";
        if (Fix)
        {
            return await LastOfLine(prefix, _asked!.Version!, dir, ct);
        }
        var newest = (await Repo.LatestRelease(start, ct))?.Tag;
        if (newest is null || !await OnALine(newest)) return newest;
        foreach (var release in (await Repo.Releases(ct)).Where(r => r.Tag.StartsWith(start, StringComparison.Ordinal)))
        {
            if (!await OnALine(release.Tag)) return release.Tag;
        }
        return newest;

        async Task<bool> OnALine(string tag)
        {
            if (ReleaseVersion.Read(tag[start.Length..]) is not { } version || ReleaseVersion.OpensLine(version)) return false;
            var line = await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/remotes/origin/{LineBranch(p, version)}"], dir);
            return line.ExitCode == 0 && !await Holds(dir, head, $"{tag}^{{commit}}");
        }
    }
    // The milestone the issue's press or its published word recorded (Markers.ReleaseMilestone), once one
    // did: from its cut on the release goes by it, whatever the issue wears since.
    int? _recorded;

    int? Worn => _recorded ?? _asked?.Issue.Milestone?.Number;

    // The issue, read again under its lock before anything is claimed. Null: its cut goes on.
    async Task<JobOutcome?> ReadAsked(string p, string dir, int n, CancellationToken ct)
    {
        if (await ReleaseBrief.Read(ctx, n, ct) is not { } brief || brief.Product.ToLowerInvariant() != p) return new JobOutcome($"#{n} is no open release of {p}", Idle: true);
        var login = await Repo.Login(ct);
        var comments = await ctx.Board.Comments(n, ct);
        if (Unread(brief, comments, login)) return new JobOutcome($"release #{n} has a build published for its walk, and no Ring of {brief.Product} is configured here: left to a harness that has one", Idle: true);
        if (ReleaseDispatch.Last(comments, ctx.Markers, login) is { } pressed && await Awaited(brief, pressed, dir, ct) is { } awaited) return awaited;
        var word = comments.LastOrDefault(c => ctx.Markers.Says(c, Markers.ReleasePublished, login));
        // Its cut said it published and what follows the word did not all land: each step is done again,
        // whatever holds the issue.
        if (word is not null && brief.Issue.Stage == Stages.InProgress)
        {
            var answered = ReleaseDispatch.Last([.. comments.TakeWhile(c => c != word)], ctx.Markers, login);
            _asked = brief;
            _before = answered?.Before;
            _recorded = Markers.ReleaseMilestoneOf(word.Body);
            await Settle(Markers.ReleaseCutOf(word.Body), Markers.ReleaseTagOf(word.Body), dir, answered is { Said: true }, false, ct);
            return new JobOutcome($"release #{n} published already: what follows its word is done");
        }
        if (!ReleaseIssues.Armed(brief.Issue)) return new JobOutcome($"release #{n} is no longer armed", Idle: true);
        if (word is not null) return await Refused(brief, "it published already, and a release is cut once: what follows it is a new issue's", comments, login);
        if (await Unsaid(brief, comments, login, dir, ct) is { } finished) return finished;
        if (brief.Run.Last is not null && brief.Tree.Walks(brief.Issue) is { } walks) return new JobOutcome($"release #{n}: {walks}", Idle: true);
        _walked = brief.Tree.AllWalked(brief.Issue) && !await Grown(brief, dir, ct);
        if (await Changed(brief, comments, login, ct) is { } changed) return changed;
        if (Joined(brief, comments, login) is { } joined) return new JobOutcome(joined, Idle: true);
        if (await Unfit(brief, dir, ct) is { } why) return await Refused(brief, why, comments, login);
        if (brief.Tree.Waits(brief.Issue) is { Count: > 0 } waits)
        {
            return new JobOutcome($"release #{n} waits for {string.Join(", ", waits)}", Idle: true);
        }
        if (!_walked && await Unpinned(brief, ct) is { } unpinned)
        {
            return new JobOutcome($"release #{n} waits for #{unpinned}: {Repo.DefaultBranch} does not hold yet the pin that carries its merge", Idle: true);
        }
        if (brief.Run.Last is null && await Lacks(brief, null, dir, ct) is { } lacks) return new JobOutcome($"release #{n} waits for #{lacks.Story}: main lacks the fix of {lacks.Line}", Idle: true);
        _asked = brief;
        _before = await LastRelease(p, brief.Prefix, dir, "HEAD", ct);
        return null;
    }

    // Whether the release is walked build by build and this harness, with no Ring configured for its product, reads
    // nothing of that walk: it would publish the version at a commit nobody walked.
    bool Unread(ReleaseBrief brief, IReadOnlyList<StoryComment> comments, string login)
    {
        return brief.Ring is null && ReleaseRun.Walked(comments, ctx.Markers, login);
    }

    // The story that owes the default branch a fix merged into an earlier line of the product, and that line, asked
    // of the code host now, whatever line's work this process has seen (Carries.Debts): a release that opens a line
    // is cut from the default branch, and would publish without that fix. One that wears `no-carry` owes nothing.
    // `sha`: the commit the release is cut at, which must hold the carry of every such fix a carry settled — the
    // first it does not hold is answered with that carry's commit. `Merge`: the commit the answer is about — the
    // story's newest merge into the line still owed, or that carry's.
    // `but`: the stories passed over.
    async Task<(int Story, string Line, string? Carry, string Merge)?> Lacks(ReleaseBrief release, string? sha, string dir, CancellationToken ct, Func<int, bool>? but = null)
    {
        if (release.Version is not { } version || !ReleaseVersion.OpensLine(version)) return null;
        var prefix = BranchPrefix(release.Product.ToLowerInvariant());
        string? Earlier(string branch)
        {
            return branch.StartsWith(prefix, StringComparison.Ordinal) && ReleaseVersion.Read(branch[prefix.Length..]) is { } line && ReleaseVersion.LineBefore(line, version) ? ReleaseVersion.LineOf(line) : null;
        }
        foreach (var (story, branch, owed) in await Carries.Debts(ctx.Repos, ctx.Board, ctx.Markers, ctx.Names, ct))
        {
            if (Earlier(branch) is not { } line || but?.Invoke(story) == true || (await ctx.Board.Labels(story, ct)).Contains(Labels.NoCarry)) continue;
            return (story, line, null, owed[^1].MergeSha!);
        }
        if (sha is null) return null;
        foreach (var (story, branch, carry) in ctx.Repos.Settled.Values.OrderBy(s => s.Story))
        {
            if (carry is null || Earlier(branch) is not { } line || but?.Invoke(story) == true || await Holds(dir, sha, carry)) continue;
            return (story, line, carry, carry);
        }
        return null;
    }

    // The commit chosen for the cut does not hold the carry of a fix of an earlier line: where it is an older green
    // of the check the cut needs, the check is asked for on the default branch's head; else the next job cuts at a
    // head that holds it. Null where it holds every carry.
    async Task<JobOutcome?> Behind(ReleaseBrief release, string p, string? needs, string cut, string head, string dir, CancellationToken ct)
    {
        if (await Lacks(release, cut, dir, ct) is not { Carry: not null } behind) return null;
        var n = release.Issue.Number;
        if (needs is null || cut == head) return new JobOutcome($"release #{n} is not cut at {cut[..8]}, which does not hold the carry of #{behind.Story}, a fix of {behind.Line}: cut at the next head that does", Idle: true);
        var check = needs.ToLowerInvariant();
        if (!ReleaseIssues.Asked(await Repo.Statuses(ct: ct), check)) await Repo.SetStatus(head, Markers.AskedContext(check), "success", $"release #{n} asks for {needs}'s suite", ct);
        return new JobOutcome($"{needs}'s suite stands green at {cut[..8]}, which does not hold the carry of #{behind.Story}, a fix of {behind.Line}: asked for at {head[..8]} — {p}'s cut waits for its green", Idle: true);
    }

    // Asked again right before the release leaves this machine, of the commit it is cut at: a fix that entered an
    // earlier line since the cut began is not in what was cut, and neither is one whose carry landed after that
    // commit. Nothing is published from it, said once on the issue, which stays armed: the plan holds it until the
    // carry lands, and it is cut again from the default branch, its suite run there.
    async Task<JobOutcome?> Overtaken(string sha, string dir, CancellationToken ct)
    {
        if (_asked is not { } release || Rebuilt || await Lacks(release, sha, dir, ct) is not { } lacks) return null;
        var n = release.Issue.Number;
        var marker = Markers.ReleaseOvertaken(lacks.Merge);
        if (!await SaidOnIssue(n, marker, ct))
        {
            await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseOvertaken, ("story", lacks.Story), ("line", lacks.Line), ("default", Repo.DefaultBranch))} {ctx.Texts.Signature}\n{marker}");
        }
        return new JobOutcome($"release #{n} is not published from this cut: it does not hold the fix #{lacks.Story} merged into {lacks.Line} — cut again from {Repo.DefaultBranch} once that holds its carry");
    }

    // The release issue a red hangs from, for the job that takes the red on: the one of the product that
    // names the red and has not published. One whose version cannot be cut is held, and so is one that asks
    // for something else than its analysis read: the red is mended to the default branch's green and nothing is
    // cut — its release is the issue's, never an automatic number's (Uncut). One that wears `hand` or `ruling` — a person's, or the `hand` it took from that red —
    // is not published: the red is mended to the default branch's green and nothing is cut (Waiting). An
    // outcome: the issue is another job's, and so is its red — or it pressed its workflow and waits for the
    // version, and nothing is pressed beside that: the version out publishes the issue, and none in the
    // worker's PublishMinutes is said on it, which takes `hand` (Awaited).
    async Task<JobOutcome?> Rejoin(string p, int red, string dir, CancellationToken ct)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 } label) return null;
        var login = await Repo.Login(ct);
        foreach (var issue in (await ctx.Board.Stories(ct)).Where(i => i.Has(label) && i.Stage is Stages.Ready or Stages.InProgress).OrderBy(i => i.Number))
        {
            var comments = await ctx.Board.Comments(issue.Number, ct);
            if (!comments.Any(c => ctx.Markers.Says(c, Markers.ReleaseRed(red), login)) || comments.Any(c => ctx.Markers.Says(c, Markers.ReleasePublished, login))) continue;
            if (await ReleaseBrief.Read(ctx, issue.Number, ct) is not { } brief || brief.Product.ToLowerInvariant() != p) continue;
            // Its build is out: what is red on the default branch since is no red of it.
            if (brief.Run.Last is not null || Unread(brief, comments, login)) continue;
            if (ReleaseDispatch.Last(comments, ctx.Markers, login) is { Said: false } pressed)
            {
                // The issue's own job is not planned while its red is open: its press is watched here as that job watches it.
                if (await ctx.Take(Item, issue.Number) && await Awaited(brief, pressed, dir, ct) is { Idle: false } ended) return ended;
                return new JobOutcome($"release #{issue.Number}, whose red #{red} is, pressed {Item.Workflow} at {pressed.Sha[..Math.Min(8, pressed.Sha.Length)]} and waits for its version: #{red} waits for it", Idle: true);
            }
            if (!await ctx.Take(Item, issue.Number))
            {
                return new JobOutcome($"release #{issue.Number}, whose red #{red} is, is another job's: #{red} waits for it", Idle: true);
            }
            if (new[] { Labels.Hand, Labels.Ruling }.FirstOrDefault(issue.Has) is { } hold)
            {
                _waiting = (issue.Number, hold);
                var marker = Markers.ReleaseHeld(red, hold);
                if (!comments.Any(c => ctx.Markers.Says(c, marker, login)))
                {
                    await ctx.Board.Comment(issue.Number, $"{HarnessTexts.Fill(ctx.Texts.ReleaseWaiting, ("red", red), ("hold", hold))} {ctx.Texts.Signature}\n{marker}");
                }
                return null;
            }
            if (await Unsaid(brief, comments, login, dir, ct) is { } finished) return finished;
            if (await Changed(brief, comments, login, ct) is not null)
            {
                _uncut = $"release #{issue.Number} asks for something else than its analysis read, and went back to {Stages.Analyze}: nothing is cut";
                return null;
            }
            if (Joined(brief, comments, login) is { } joined)
            {
                _uncut = joined;
                return null;
            }
            if (await Unfit(brief, dir, ct) is { } why)
            {
                await Refused(brief, why, comments, login);
                _uncut = $"release #{issue.Number} cannot be cut as it asks, and waits for a hand: nothing is cut";
                return null;
            }
            if (await OutOfTurn(brief, ct) is { } behind)
            {
                _uncut = $"{behind}: nothing is cut";
                return null;
            }
            _asked = brief;
            _before = await LastRelease(p, brief.Prefix, dir, "HEAD", ct);
            return null;
        }
        return null;
    }

    // The workflow this issue pressed and has not published from. Once the code host shows the version,
    // the issue publishes, whatever holds it since, and the `hand` it took for that press goes. Until then
    // it waits; past the worker's PublishMinutes it says once that nothing came out and takes `hand`.
    // Null: that was said and a person took `hand` off — it is cut again; but where the product's tag
    // stands on the commit pressed at with no release, that run stopped halfway, and the workflow is
    // pressed again at that commit to finish it.
    async Task<JobOutcome?> Awaited(ReleaseBrief brief, ReleaseDispatch pressed, string dir, CancellationToken ct)
    {
        var n = brief.Issue.Number;
        var short8 = pressed.Sha[..Math.Min(8, pressed.Sha.Length)];
        if (brief.Ring is not null) _as = pressed.Version;
        if (await Out(brief, pressed, dir, ct) is { } tag)
        {
            _asked = brief;
            _before = pressed.Before;
            _recorded = pressed.Milestone;
            await Published(tag, pressed.Sha, dir, ct, pressed.Said);
            return new JobOutcome($"release #{n} published: {Item.Workflow}, pressed at {short8}, brought {tag} out");
        }
        if (!ReleaseIssues.Armed(brief.Issue)) return new JobOutcome($"release #{n} is no longer armed", Idle: true);
        if (pressed.Said)
        {
            if (await Standing(brief.Prefix, pressed.Version is null ? null : ReleaseVersion.TagOf(brief.Prefix, pressed.Version), pressed.Sha, dir, ct) is not { } halfway) return null;
            _asked = brief;
            _before = pressed.Before;
            _recorded = pressed.Milestone;
            if (brief.Version is null) _under = pressed.Version;
            await Press(pressed.Sha, ct);
            return new JobOutcome($"release #{n}: {halfway} stands at {short8} with no release — {Item.Workflow} pressed again there");
        }
        var wait = ctx.StepOf(Item).Worker.PublishWait;
        var age = DateTimeOffset.UtcNow - pressed.At;
        if (age < wait)
        {
            return new JobOutcome($"release #{n} waits for {Item.Workflow}, pressed at {short8} {age.TotalMinutes:0} min ago, to bring its version out", Idle: true);
        }
        // The label first: the word with no `hand` beside it would read as lifted.
        await ctx.Board.AddLabels(n, Labels.Hand);
        var said = HarnessTexts.Fill(ctx.Texts.ReleaseOverdue, ("workflow", Item.Workflow), ("sha", short8), ("version", VersionSaid(brief)), ("minutes", $"{wait.TotalMinutes:0}"));
        await ctx.Board.Comment(n, $"{said} {ctx.Texts.Signature}\n{Markers.ReleaseOverdue(pressed.Sha)}");
        return new JobOutcome($"release #{n}: {Item.Workflow}, pressed at {short8}, brought no version out in {wait.TotalMinutes:0} min — a hand's", Failed: true);
    }

    // The issue asks for something else than its analysis read (Markers.ReleaseAnalyzed) — its milestone
    // was changed or taken off since: nothing is cut, and it goes back to Analyze, said once. Null where
    // it asks for the same, and for an issue no analysis armed.
    async Task<JobOutcome?> Changed(ReleaseBrief brief, IReadOnlyList<StoryComment> comments, string login, CancellationToken ct)
    {
        var n = brief.Issue.Number;
        if (comments.Where(c => ctx.Markers.Wrote(c, login)).Select(c => Markers.ReleaseAnalyzedOf(c.Body)).LastOrDefault(a => a is not null) is not { } read || read == brief.Asks) return null;
        var marker = Markers.ReleaseChanged(read, brief.Asks);
        if (!comments.Any(c => ctx.Markers.Says(c, marker, login)))
        {
            await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseChanged, ("read", AsksFor(read, brief.Prefix)), ("asks", AsksFor(brief.Asks, brief.Prefix)))} {ctx.Texts.Signature}\n{marker}");
        }
        await ctx.Board.SetStage(n, Stages.Analyze, ct);
        return new JobOutcome($"release #{n} was analyzed as {read} and asks for {brief.Asks} now: not cut — back to {Stages.Analyze}");
    }

    // Stories joined the scope of an issue in Ready after its analysis read it (Markers.ReleaseScope):
    // nothing is cut, and the pass sends it back to Analyze once its scope stands still
    // (ReleasePairs.Return). Null with none, for an issue whose analysis recorded no scope, and for one
    // whose cut began: what joins then is not read again.
    string? Joined(ReleaseBrief brief, IReadOnlyList<StoryComment> comments, string login)
    {
        if (brief.Issue.Stage != Stages.Ready) return null;
        if (brief.Tree.Joined(brief.Issue, ReleaseIssues.Counted(comments, ctx.Markers, login)) is not { Count: > 0 } joined) return null;
        return $"release #{brief.Issue.Number} is not cut: {string.Join(", ", joined.Select(j => $"#{j}"))} joined its scope after its analysis — back to {Stages.Analyze} once its scope stands still";
    }

    string AsksFor(string asks, string prefix)
    {
        return asks switch { "preview" => ctx.Texts.ReleasePreview, "none" => "no version", _ => $"`{ReleaseVersion.TagOf(prefix, asks)}`" };
    }

    // A cut this machine made for the issue and stopped before saying: its tag stands where the issue said
    // the cut started (Markers.ReleaseStarted, since it last closed with nothing published) — the tag of
    // its version, on that commit or on one grown from it, as a branch that carried a fix is; a preview's,
    // the product's newest on that very commit. What is missing is done — the release's page, the word,
    // the issue's move — and nothing is cut or numbered again. Null with no such tag, and where a workflow
    // publishes. A machine of a worker that ships and that cannot publish here leaves it to one that can: it
    // refuses nothing, and its outcome says what this machine lacks — and so does the issue, once, where none
    // that can took it in the worker's PublishMinutes.
    async Task<JobOutcome?> Unsaid(ReleaseBrief brief, IReadOnlyList<StoryComment> comments, string login, string dir, CancellationToken ct)
    {
        var worker = ctx.StepOf(Item).Worker;
        var cannot = ReleaseImages.Unpublished(worker, ctx.Options.Registry);
        if (cannot is not null && !worker.Ships) return null;
        if (await Stopped(brief, comments, login, dir, ct) is not { } stopped) return null;
        if (cannot is null) return await Finish(brief, stopped.Tag, stopped.Sha, dir, ct);
        // Past the worker's PublishMinutes since the cut said it started, no machine that can took it: said once on the issue.
        var marker = Markers.ReleaseStands(stopped.Tag);
        if (comments.LastOrDefault(c => ctx.Markers.Wrote(c, login) && Markers.ReleaseStartedOf(c.Body) is not null) is { } began
            && DateTimeOffset.UtcNow - began.At >= worker.PublishWait && !comments.Any(c => ctx.Markers.Says(c, marker, login)))
        {
            var said = HarnessTexts.Fill(ctx.Texts.ReleaseStands, ("tag", stopped.Tag), ("sha", stopped.Sha[..Math.Min(8, stopped.Sha.Length)]), ("product", brief.Product),
                ("minutes", $"{worker.PublishWait.TotalMinutes:0}"), ("cannot", cannot));
            await ctx.Board.Comment(brief.Issue.Number, $"{said} {ctx.Texts.Signature}\n{marker}");
        }
        return new JobOutcome($"release #{brief.Issue.Number}: {stopped.Tag} stands at {stopped.Sha[..Math.Min(8, stopped.Sha.Length)]} with nothing said — its page and its word are left to a machine that publishes {brief.Product}'s cut, which this one does not: {cannot}", Idle: true);
    }

    // The tag such a cut left, and the commit it stands on.
    async Task<(string Tag, string Sha)?> Stopped(ReleaseBrief brief, IReadOnlyList<StoryComment> comments, string login, string dir, CancellationToken ct)
    {
        var started = new List<string>();
        foreach (var c in comments.Where(c => ctx.Markers.Wrote(c, login)))
        {
            if (ctx.Markers.Says(c, Markers.ReleaseNothingNew, login)) started.Clear();
            else if (Markers.ReleaseStartedOf(c.Body) is { } at) started.Add(at);
        }
        started.Reverse();
        if (brief.Ring is not null) return await StoppedBuild(brief, started, dir, ct);
        foreach (var sha in started)
        {
            if (await Standing(brief.Prefix, brief.Tag, sha, dir, ct) is { } tag) return (tag, sha);
        }
        if (brief.Tag is not { } named) return null;
        var tip = await Shell.Run("git", ["rev-parse", "--verify", "-q", $"{named}^{{commit}}"], dir, ct: ct, stdoutOnly: true);
        if (tip.ExitCode != 0 || tip.Output.Trim() is not { Length: > 0 } stood) return null;
        foreach (var sha in started)
        {
            if (await Holds(dir, stood, sha)) return (named, stood);
        }
        return null;
    }

    // The product's tag that stands on the commit: the one named or, with none named, its newest there.
    static async Task<string?> Standing(string prefix, string? named, string sha, string dir, CancellationToken ct)
    {
        var listed = await Shell.Run("git", ["tag", "--points-at", sha, "--list", $"{prefix}v*"], dir, ct: ct, stdoutOnly: true);
        if (listed.ExitCode != 0) return null;
        var tags = listed.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return named is null ? ReleaseVersion.Last(prefix, tags) : tags.FirstOrDefault(t => t == named);
    }

    async Task<JobOutcome> Finish(ReleaseBrief brief, string tag, string sha, string dir, CancellationToken ct)
    {
        _asked = brief;
        _before = Fix ? await LastRelease(brief.Product.ToLowerInvariant(), brief.Prefix, dir, sha, ct)
            : (await Repo.Releases(ct)).FirstOrDefault(r => r.Tag != tag && r.Tag.StartsWith($"{brief.Prefix}v", StringComparison.Ordinal))?.Tag;
        await Repo.CreateRelease(tag, ct, Follows, await Highest(tag, tag[(brief.Prefix.Length + 1)..], dir, ct));
        await Published(tag, sha, dir, ct);
        return new JobOutcome($"release #{brief.Issue.Number} published: {tag} stood at {sha[..Math.Min(8, sha.Length)]} with nothing said — its page, its word and its move are done");
    }

    // The release the press came out as, once the code host shows it (ReleaseDispatch.Candidates).
    async Task<string?> Out(ReleaseBrief brief, ReleaseDispatch pressed, string dir, CancellationToken ct)
    {
        // A build is a pre-release, in no list of the releases.
        IReadOnlyList<Release> among = brief.Ring is not null && pressed.Version is { } version
            ? await Repo.ReleaseAt(ReleaseVersion.TagOf(brief.Prefix, version), ct) is { } build ? [build] : []
            : await Repo.Releases(ct);
        foreach (var tag in pressed.Candidates(brief.Prefix, among))
        {
            if (pressed.Version is not null || await Holds(dir, tag, pressed.Sha)) return tag;
        }
        return null;
    }

    // The workflow is pressed for the cut. A release issue says so first — the press is its own, at this
    // commit — and stays In-Progress until the code host shows the version (Awaited): the word before the
    // press, so a job that dies between them never presses twice. A press the code host refuses is said at
    // once, as one that brought nothing out.
    async Task Press(string sha, CancellationToken ct)
    {
        if (_asked is not { } release)
        {
            await Repo.Dispatch(Item.Workflow!, Inputs(sha), ct);
            return;
        }
        var n = release.Issue.Number;
        var short8 = sha[..Math.Min(8, sha.Length)];
        var said = HarnessTexts.Fill(ctx.Texts.ReleaseDispatched, ("workflow", Item.Workflow), ("sha", short8), ("version", VersionSaid(release)));
        await ctx.Board.Comment(n, $"{said} {ctx.Texts.Signature}\n{Markers.ReleaseDispatched(sha, _as ?? release.Version ?? _under, _before)}{(Worn is { } worn ? $"\n{Markers.ReleaseMilestone(worn)}" : "")}");
        try
        {
            await Repo.Dispatch(Item.Workflow!, Inputs(sha), ct);
        }
        catch (ProviderException e)
        {
            await ctx.Board.AddLabels(n, Labels.Hand);
            var refused = HarnessTexts.Fill(ctx.Texts.ReleaseNotPressed, ("workflow", Item.Workflow), ("sha", short8), ("error", e.Message));
            await ctx.Board.Comment(n, $"{refused} {ctx.Texts.Signature}\n{Markers.ReleaseOverdue(sha)}");
            throw;
        }
        // The product was cut: the day's cut of this round finds its mark. What is of a line cuts nothing of main.
        _cut = !OnLine;
    }

    // The release this red is of and the hold a person keeps on it: its red is mended, and nothing is cut.
    (int Issue, string Hold)? _waiting;

    string Waiting => _waiting is { } held ? $"release #{held.Issue} waits under `{held.Hold}`: nothing is cut" : "";

    // Why the release this red is of is not cut by the red's job, where no hold says it.
    string? _uncut;

    // Why a red's mend ends at the default branch's green with nothing cut; null where its release is cut.
    string? Withheld => _waiting is not null ? Waiting : _uncut ?? _unasked;

    // Why the release cannot be cut as the issue asks for it; null for one that can.
    async Task<string?> Unfit(ReleaseBrief brief, string dir, CancellationToken ct)
    {
        if (brief.Issue.Milestone is not { } worn)
        {
            if (brief.Ring is { } ring)
            {
                return ring.Mode == RingMode.Own ? null : $"it names no version: a preview is walked on a ring of its own, and {brief.Product}'s releases have none — they are walked on its test environment, which takes no preview";
            }
            return await Unasked(brief.Product.ToLowerInvariant(), brief.Product, dir) is null ? null
                : $"it names no version, and {brief.Product} has a line's branch: what the default branch holds is published by the version a release issue's milestone names (`{brief.Prefix}v1.4`), a fix of a line by its own (`{brief.Prefix}v1.3.1`)";
        }
        var pairs = brief.Tree;
        if (pairs.Mispaired(brief.Issue) is { } mispaired) return mispaired;
        if (brief.Version is not { } version) return $"its milestone {Quoted(worn.Title)} reads as no version of {brief.Product} ({ReleaseIssues.Grammar(brief.Prefix)})";
        var products = ReleaseIssues.Products(ctx.Options);
        if (brief.Stories.FirstOrDefault(i => i.Number < brief.Issue.Number && i.Has(brief.Label) && pairs.VersionOf(i) == version
            && ReleaseIssues.ProductOf(i.Labels, products) == brief.Product) is { } older)
        {
            return $"#{older.Number} asks for {brief.Product} {version} too, and is the older";
        }
        var tags = (await Shell.GitOut(ct, dir, "tag", "--list", $"{brief.Prefix}v*")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tags.Contains(brief.Tag)) return $"`{brief.Tag}` is tagged already";
        var start = $"{brief.Prefix}v";
        // A fix is of its line alone: a later line's versions say nothing of it.
        var fix = !ReleaseVersion.OpensLine(version);
        var line = ReleaseVersion.LineOf(version);
        string[] within = fix ? [.. tags.Where(t => t.StartsWith($"{start}{line}.", StringComparison.Ordinal))] : tags;
        if (ReleaseVersion.Last(brief.Prefix, within) is { } newest && ReleaseVersion.Read(newest[start.Length..]) is { } last && ReleaseVersion.Compare(last, version) > 0)
        {
            return fix ? $"`{brief.Tag}` is under the newest version of its line, `{newest}`" : $"`{brief.Tag}` is under {brief.Product}'s newest version, `{newest}`";
        }
        if (brief.Scope().Count == 0)
        {
            return $"it names a version ({version}) and no issue wears its milestone nor blocks it: a release of whatever the default branch holds is a preview, an issue with no milestone";
        }
        // A fix's cut asks the same of its line's tip (Astray).
        if (!fix && brief.Run.Last is null && await Unlinked(brief, ct) is { } unlinked)
        {
            return $"#{unlinked} is in its scope and stands merged with no merged PR and no commit named for it: no cut can be read as holding it — link its PR, have its analysis name its commit, or take it out of the release";
        }
        var branch = LineBranch(brief.Product.ToLowerInvariant(), version);
        var cutFrom = fix && (await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/remotes/origin/{branch}"], dir)).ExitCode == 0;
        if (fix && within.Length == 0 && !cutFrom)
        {
            return $"it is a fix of {line}, cut from `{branch}`, and {brief.Product} has neither that branch nor a version of that line to make it at";
        }
        // A version of the line published from elsewhere is not in the branch: a fix cut there would lack it.
        if (cutFrom && ReleaseVersion.Last(brief.Prefix, within) is { } held && !await Holds(dir, $"refs/remotes/origin/{branch}", $"{held}^{{commit}}"))
        {
            return $"`{branch}` does not hold `{held}`, the newest version of its line: a fix is cut from the branch that holds every version of the line before it";
        }
        return null;
    }

    // A version's name as a comment quotes it: one line, with no backtick to close the quote.
    static string Quoted(string name)
    {
        var line = name.ReplaceLineEndings(" ").Replace("`", "", StringComparison.Ordinal).Trim();
        return $"`{(line.Length > 80 ? line[..80] : line)}`";
    }

    // A release that cannot be cut waits for a hand, and says why once.
    async Task<JobOutcome> Refused(ReleaseBrief brief, string why, IReadOnlyList<StoryComment> comments, string login)
    {
        var n = brief.Issue.Number;
        var marker = Markers.ReleaseRefused(why);
        // The label first: the word with no `hand` beside it would read as lifted.
        await ctx.Board.AddLabels(n, Labels.Hand);
        if (!comments.Any(c => ctx.Markers.Says(c, marker, login)))
        {
            await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseRefused, ("why", why))} {ctx.Texts.Signature}\n{marker}");
        }
        return new JobOutcome($"release #{n} is not cut: {why} — a hand's", Failed: true);
    }

    // The verdict of the check a release issue's cut needs counts on main's head, or green on a commit that
    // holds what every story of the scope landed; a release with no scope takes the first green from the
    // commit it asked at on, which it says once on the issue. Any other verdict — an older green, a red
    // behind the head — says nothing of what is cut: the check is asked for on main's head (one ask at a
    // time) and the cut waits. Null: the verdict stands.
    async Task<JobOutcome?> AskCheck(ReleaseBrief release, string needs, StatusMark? said, IReadOnlyList<StatusMark> statuses, string head, string dir, string p, CancellationToken ct)
    {
        var n = release.Issue.Number;
        var check = needs.ToLowerInvariant();
        var scoped = release.Scope().Count > 0;
        var from = scoped ? null : await AskedFrom(n, ct);
        if (said is not null && (said.Sha == head || said.Ok && (scoped ? await HoldsScope(release, dir, said.Sha, ct) : from is not null && await Holds(dir, said.Sha, from))))
        {
            if (said.Sha == head || !statuses.Any(m => m.Sha == said.Sha && !m.Pending && m.Context == Markers.SuiteContext(p))
                || statuses.First(m => m.Sha == said.Sha && !m.Pending && m.Context == Markers.SuiteContext(p)).Ok) return null;
            // The verdict stands on a commit where this product's own suite went red: cut there again, the release
            // would wait for a head that commit never becomes. The check is asked for on main's head once that
            // head holds the red's fix, whatever its schedule.
            var at = said.Sha[..Math.Min(8, said.Sha.Length)];
            if (await Unmended(release.Product, said.Sha, head, dir, ct) is { } red)
            {
                return new JobOutcome($"{release.Product}'s suite went red at {at}, where {needs}'s suite stands green: release #{n} waits for the fix of #{red} on {Repo.DefaultBranch}", Idle: true);
            }
            if (!ReleaseIssues.Asked(statuses, check)) await Repo.SetStatus(head, Markers.AskedContext(check), "success", $"release #{n} asks for {needs}'s suite", ct);
            return new JobOutcome($"{release.Product}'s suite went red at {at}, where {needs}'s suite stands green: {needs} asked for at {head[..8]}, which holds the red's fix — {p}'s cut waits for its green", Idle: true);
        }
        if (!ReleaseIssues.Asked(statuses, check)) await Repo.SetStatus(head, Markers.AskedContext(check), "success", $"release #{n} asks for {needs}'s suite", ct);
        if (scoped) return new JobOutcome($"{needs}'s suite has no verdict on a commit that holds release #{n}'s scope: asked for at {head[..8]} — {p}'s cut waits for its green", Idle: true);
        if (from is null)
        {
            from = head;
            await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseAsked, ("check", needs), ("sha", head[..Math.Min(8, head.Length)]))} {ctx.Texts.Signature}\n{Markers.ReleaseAsked(head)}");
        }
        return new JobOutcome($"{needs}'s suite has no green from {from[..Math.Min(8, from.Length)]} on, where release #{n} asked for it — {p}'s cut waits for it", Idle: true);
    }

    // A version is never published on a commit that carries another tag of the product, or is behind the product's
    // newest: the workflow it presses publishes nothing there. Where main's head holds something new for the product
    // since that tag, the check the cut needs is asked for on that head; where it holds nothing new, what the
    // release would publish is out already, said once on the issue, which waits for a hand. Null: the commit is free.
    async Task<JobOutcome?> AlreadyOut(ReleaseBrief release, string p, JobStep step, string cut, string head, string dir, CancellationToken ct)
    {
        var n = release.Issue.Number;
        var listed = await Shell.Run("git", ["tag", "--points-at", cut, "--list", $"{release.Prefix}v*"], dir, ct: ct, stdoutOnly: true);
        // A pre-release holds no commit against a version: the same build may publish as one.
        string[] on = listed.ExitCode == 0 ? [.. listed.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(t => !ReleaseVersion.PreRelease(t))] : [];
        if (on.Contains(release.Tag)) return null;
        var tag = on.FirstOrDefault();
        if (tag is null)
        {
            var newest = await Shell.Run("git", ["tag", "--list", $"{release.Prefix}v*", "--sort=-v:refname"], dir, ct: ct, stdoutOnly: true);
            var last = newest.ExitCode == 0 ? ReleaseVersion.Last(release.Prefix, newest.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) : null;
            if (last is null || (await Shell.Run("git", ["merge-base", "--is-ancestor", cut, $"{last}^{{commit}}"], dir, ct: ct)).ExitCode != 0) return null;
            tag = last;
        }
        var at = cut[..Math.Min(8, cut.Length)];
        var news = await Shell.Run("git", ["log", "-1", "--format=%h", $"{tag}..{head}", "--", .. await Paths(dir, step, ct)], dir, ct: ct, stdoutOnly: true);
        if (cut == head || step.Worker.Needs is not { } needs || news.ExitCode != 0 || news.Output.Trim().Length == 0)
        {
            var why = $"`{at}` was already published as `{tag}`, and `{(OnLine ? _line : Repo.DefaultBranch)}` holds nothing new for {p} since: this release would publish that same build under another number";
            return await Refused(release, why, await ctx.Board.Comments(n, ct), await Repo.Login(ct));
        }
        var check = needs.ToLowerInvariant();
        if (!ReleaseIssues.Asked(await Repo.Statuses(ct: ct), check)) await Repo.SetStatus(head, Markers.AskedContext(check), "success", $"release #{n} asks for {needs}'s suite", ct);
        return new JobOutcome($"{needs}'s suite stands green at {at}, already published as {tag}: asked for at {head[..8]} — {p}'s cut waits for its green", Idle: true);
    }

    // The product's open red story whose fix main's head does not hold yet, for a red found at `sha`: one with no
    // landing, one whose landing the head lacks, or one that landed before the red was found. Null with no open
    // red, or once the head holds a fix that commit lacked.
    async Task<int?> Unmended(string product, string sha, string head, string dir, CancellationToken ct)
    {
        if (await ctx.Board.FindOpen(HarnessTexts.Fill(ctx.Texts.SuiteRedTitle, ("product", product)), [], ct: ct) is not { } red) return null;
        return await ctx.LandingOf(red, ct) is { } fix && await Holds(dir, head, fix.Sha) && !await Holds(dir, sha, fix.Sha) ? null : red;
    }

    // The commit a release with no scope asked its check at, as it said on the issue since it was last
    // closed with nothing published; null before it asked.
    async Task<string?> AskedFrom(int n, CancellationToken ct)
    {
        var login = await Repo.Login(ct);
        string? from = null;
        foreach (var c in (await ctx.Board.Comments(n, ct)).Where(c => ctx.Markers.Wrote(c, login)).OrderBy(c => c.At))
        {
            if (ctx.Markers.Says(c, Markers.ReleaseNothingNew, login)) from = null;
            else if (Markers.ReleaseAskedOf(c.Body) is { } sha) from = sha;
        }
        return from;
    }

    // Whether the commit holds what each story of the release's scope landed on the default branch. A merge in a
    // pinned repository that the default branch's pin does not carry yet has no landing, and no commit holds it.
    async Task<bool> HoldsScope(ReleaseBrief release, string dir, string sha, CancellationToken ct)
    {
        foreach (var story in release.Scope())
        {
            if (await ctx.LandingOf(story, ct) is not { } landing)
            {
                if (await ctx.Repos.AwaitsPin(story, ct)) return false;
                continue;
            }
            if (!await Holds(dir, sha, landing.Sha)) return false;
        }
        return true;
    }

    // The open story of the release's scope, or its blocker, that stands landed with no merge of its own and no
    // commit its analysis named: nothing ties it to a commit, and published so it would be taken off the version as
    // one the cut does not hold.
    async Task<int?> Unlinked(ReleaseBrief release, CancellationToken ct)
    {
        foreach (var story in release.Scope().Order())
        {
            if (release.Stories.FirstOrDefault(s => s.Number == story) is not { SubIssues: 0 } open || !Stages.Landed.Contains(open.Stage) || open.Has(release.Label)) continue;
            if (await ctx.LandingOf(story, ct) is not null || (await ctx.Repos.OnLines(story, ctx.Names, ct)).Count > 0 || await ctx.Repos.AwaitsPin(story, ct)) continue;
            return story;
        }
        return null;
    }

    // The story of the release's scope, or its blocker, merged in a pinned repository whose merge the default
    // branch's pin does not carry yet: the release is cut from that branch, and would publish without it.
    async Task<int?> Unpinned(ReleaseBrief release, CancellationToken ct)
    {
        foreach (var story in release.Scope().Order())
        {
            if (await ctx.Repos.AwaitsPin(story, ct)) return story;
        }
        return null;
    }

    // What a cut's workflow is pressed with: the sha its suite passed and, for a release issue that names
    // one or an automatic cut kept under one, the version to publish it as.
    object Inputs(string sha)
    {
        return (_as ?? _asked?.Version ?? _under) is { } version ? new { tested_sha = sha, version } : new { tested_sha = sha };
    }

    string VersionSaid(ReleaseBrief release)
    {
        return (_as is null ? release.Tag : ReleaseVersion.TagOf(release.Prefix, _as)) is { } tag ? $"`{tag}`" : ctx.Texts.ReleasePreview;
    }

    async Task<bool> SaidOnIssue(int n, string marker, CancellationToken ct)
    {
        var login = await Repo.Login(ct);
        return (await ctx.Board.Comments(n, ct)).Any(c => ctx.Markers.Says(c, marker, login));
    }

    // The lock the fleet's turn is taken under (OutOfTurn): held for that step alone, by no job's beat.
    // No cut's lock is named so, whatever a product is called (HarnessLoop.CutOf).
    public const string TurnLock = "releases-turn";

    // One release cuts at a time, across products (ReleaseIssues.Turn): before its cut starts the issue
    // takes the fleet's turn — under the turn's lock, the board and the locks read again, it moves to
    // In-Progress unless another release holds the turn, and then says which: nothing is cut. Two
    // machines may choose two releases, each among those it could start: the first under the lock stands
    // In-Progress with its job's lock on it, and the second sees it. This job's own lock on the issue
    // holds the turn for its release as any job's does: of two that hold it the first in line cuts. The
    // lock a job died holding is let go by its machine's sweep, or by
    // anyone's once it lapsed (HarnessLoop.SweepCutLocks).
    async Task<string?> OutOfTurn(ReleaseBrief release, CancellationToken ct)
    {
        var n = release.Issue.Number;
        var holder = new LockHolder(ctx.Options.Machine, $"turn-{n}", "Release", DateTimeOffset.UtcNow);
        if (ctx.Locks is { } locks && !await locks.TryAcquire(TurnLock, holder, ct)) return $"release #{n} waits its turn: another release takes it now";
        try
        {
            var stories = await ctx.Board.Stories(ct);
            if (stories.FirstOrDefault(i => i.Number == n) is not { } mine) return $"release #{n} is no open issue";
            var login = await Repo.Login(ct);
            var products = ReleaseIssues.Products(ctx.Options);
            var (unsettled, elsewhere, runs) = (new HashSet<int>(), new HashSet<int>(), new Dictionary<int, ReleaseRun>());
            foreach (var other in stories.Where(i => i.Number != n && i.Has(release.Label) && i.Stage == Stages.InProgress))
            {
                var said = await ctx.Board.Comments(other.Number, ct);
                if (said.Any(c => ctx.Markers.Says(c, Markers.ReleasePublished, login))) unsettled.Add(other.Number);
                else if (ReleaseIssues.ProductOf(other.Labels, products) is not { } product) continue;
                else if (ctx.Options.RingOf(product) is not null) runs[other.Number] = ReleaseRun.Read(said, ctx.Markers, login).For(other.Number, other.Milestone, product, ctx.Options);
                else if (ReleaseRun.Walked(said, ctx.Markers, login)) elsewhere.Add(other.Number);
            }
            var now = DateTimeOffset.UtcNow;
            var held = ctx.Locks is { } fleet ? await fleet.Holders(ct) : new Dictionary<int, LockHolder>();
            var turn = new ReleaseIssues(stories, release.Label, products, new HashSet<int>(), i => IsSuiteRed(ctx.Options, i.Title))
            {
                Unsettled = unsettled,
                Runs = runs,
                WalkedElsewhere = elsewhere,
                Live = held.Where(h => now - h.Value.At < Markers.ClaimLapse).Select(h => h.Key).ToHashSet(),
                Now = now,
                Prefixes = ReleaseIssues.PrefixesOf(ctx.Options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase))),
            }.Turn([mine]);
            if (turn is not null && turn.Number != n) return $"release #{n} {ReleaseIssues.AwaitsTurn(turn)}";
            if (mine.Stage != Stages.InProgress) await ctx.Board.SetStage(n, Stages.InProgress, ct);
            return null;
        }
        finally
        {
            if (ctx.Locks is { } taken) await taken.Release(TurnLock, holder, CancellationToken.None);
        }
    }

    // The cut starts: the issue stands In-Progress while its release runs, and says once per commit what
    // is cut and where, what the default branch carries beyond the release's scope since the product's last
    // release, and the epics half done. It informs; it holds nothing.
    async Task Started(string sha, string dir, CancellationToken ct)
    {
        if (_asked is not { } release) return;
        var n = release.Issue.Number;
        if (await ctx.Board.StageOf(n, ct) != Stages.InProgress) await ctx.Board.SetStage(n, Stages.InProgress, ct);
        var marker = Markers.ReleaseStarted(sha);
        if (await SaidOnIssue(n, marker, ct)) return;
        var beyond = await release.Beyond(dir, _before, sha, ctx.Names.Key, ct);
        var titled = await release.Titled(ctx.Board, beyond.Take(ReleaseBrief.Most), ct);
        var half = release.HalfEpics();
        var said = HarnessTexts.Fill(ctx.Texts.ReleaseStarted, ("version", VersionSaid(release)), ("sha", sha[..Math.Min(8, sha.Length)]),
            ("beyond", titled.Count == 0 ? "" : HarnessTexts.Fill(OnLine ? ctx.Texts.LineBeyond : ctx.Texts.ReleaseBeyond, ("last", $"`{_before}`"), ("stories", ReleaseBrief.Refs(titled.Select(t => t.Number))),
                ("more", More(beyond.Count)), ("titles", ReleaseBrief.Titles(ctx.Names, titled)))),
            ("epics", half.Count == 0 ? "" : HarnessTexts.Fill(ctx.Texts.ReleaseHalfEpics, ("epics", ReleaseBrief.Refs(half.Select(e => e.Epic.Number))))));
        await ctx.Board.Comment(n, $"{said}\n\n{ctx.Texts.Signature}\n{marker}");
    }

    string More(int count)
    {
        return count > ReleaseBrief.Most ? HarnessTexts.Fill(ctx.Texts.ReleaseMore, ("count", count - ReleaseBrief.Most)) : "";
    }

    // The red a release's cut found hangs from its issue where the board keeps such a tree, and is named
    // on it once either way.
    async Task Hang(int red, string sha, CancellationToken ct)
    {
        if (_asked is not { } release) return;
        var n = release.Issue.Number;
        var marker = Markers.ReleaseRed(red);
        if (!await SaidOnIssue(n, marker, ct))
        {
            await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseRed, ("sha", sha[..Math.Min(8, sha.Length)]), ("red", red))} {ctx.Texts.Signature}\n{marker}");
        }
        try
        {
            await ctx.Board.AddChild(n, red, ct);
        }
        catch (ProviderException)
        {
            // The comment names it.
        }
    }

    // The red a fix's own cut found on its line's branch: a `bug` story of the release, built on that branch as
    // any story of it and carried to the default one. It is no red of main's — the release job mends nothing —
    // and the release waits for it as for any of its stories: its landing arms the cut again. One story per
    // commit the suite went red at. It wears the release's milestone, which is what places it in the release, and
    // hangs from the issue as its reds do. Stands: that commit's red wears the milestone already, open or closed,
    // and the cut came back to the same commit, so the story resolved — or a hand closed it — and nothing moved
    // the branch: no second story is filed for it.
    async Task<(int Red, bool Stands)> LineRed(ReleaseBrief release, string product, string suite, string sha, string branch, string why, ShellResult result, string logPath, string dir, CancellationToken ct)
    {
        var n = release.Issue.Number;
        var at = sha[..Math.Min(8, sha.Length)];
        var title = HarnessTexts.Fill(ctx.Texts.LineRedTitle, ("product", product), ("version", release.Version), ("sha", at), ("branch", branch));
        if (release.Below.Select(b => b.Story).FirstOrDefault(s => s.Title == title) is { } filed) return (filed.Number, true);
        // One open under that title that wears another milestone, or none: it takes this release's.
        var open = await ctx.Board.FindOpen(title, []);
        var failed = GateJob.Failures(result.Output);
        var said = HarnessTexts.Fill(ctx.Texts.SuiteRed, ("product", suite), ("why", why), ("sha", sha), ("where", $"`{branch}`'s tip, cut for {VersionSaid(release)}"), ("failed", failed), ("log", logPath),
            ("machine", ctx.Options.Machine), ("detail", GateJob.DetailOf(ctx.Texts, result.Output, dir)));
        var area = Labels.AreaOf(ctx.Options.Products.Values, product);
        var body = $"{said}\n\n{HarnessTexts.Fill(ctx.Texts.LineRedBody, ("release", n), ("branch", branch), ("default", Repo.DefaultBranch))}\n\n{ctx.Texts.Signature}";
        string[] labels = [Labels.Bug, .. area is null ? [] : new[] { area }];
        int red;
        if (open is { } found)
        {
            red = found;
            await ctx.Board.SetMilestone(red, release.Worn, ct);
        }
        else
        {
            // Born wearing the milestone: no pass reads it as a story of no release, which is built on the default branch.
            red = release.Worn is { } milestone ? await ctx.Board.CreateStory(title, body, labels, milestone, ct) : await ctx.Board.CreateStory(title, body, labels, ct);
        }
        // Staged before it is hung: with no stage it would wait for no worker, and the release for it.
        if (release.Stories.FirstOrDefault(s => s.Number == red) is not { } staged || Stages.None(staged.Stage)) await ctx.Board.SetStage(red, Stages.Analyze);
        try
        {
            await ctx.Board.AddChild(n, red, ct);
        }
        catch (ProviderException)
        {
            // The milestone places it and the comment names it.
        }
        var marker = Markers.ReleaseRed(red);
        if (!await SaidOnIssue(n, marker, ct))
        {
            await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.LineRed, ("sha", at), ("branch", branch), ("red", red), ("default", Repo.DefaultBranch))} {ctx.Texts.Signature}\n{marker}");
        }
        return (red, false);
    }

    // A red left waiting under `hand` or `stalled` holds its release the same way, said once per hold.
    async Task Mirror(int red, CancellationToken ct)
    {
        if (_asked is not { } release || ctx.Lost(Item)) return;
        if (!(await ctx.Board.Story(red, ct)).Open) return;
        var worn = await ctx.Board.Labels(red, ct);
        if (new[] { Labels.Hand, Labels.Stalled }.FirstOrDefault(worn.Contains) is not { } hold) return;
        var n = release.Issue.Number;
        var marker = Markers.ReleaseHeld(red, hold);
        await ctx.Board.AddLabels(n, hold);
        if (await SaidOnIssue(n, marker, ct)) return;
        await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseHeld, ("red", red), ("hold", hold))} {ctx.Texts.Signature}\n{marker}");
    }

    // A preview with nothing new under the product's paths has nothing to cut: said, and closed unpublished,
    // so the issue can be armed again.
    async Task<JobOutcome> NothingNew(ReleaseBrief release, string p, string product, string last, CancellationToken ct)
    {
        var n = release.Issue.Number;
        await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseNothingNew, ("product", product), ("last", last))} {ctx.Texts.Signature}\n{Markers.ReleaseNothingNew}");
        await CloseAsked(n, ct);
        return new JobOutcome($"nothing new for {p} since {last} — release #{n} closed with nothing published");
    }

    // The release's cut published (`tag`), from this machine or by the workflow it pressed: the issue says
    // what was cut and what it carries, and waits open where stories are walked — the keeper that closes an epic
    // closes it once its version is walked. `lift`: the issue took `hand` for the press this answers.
    async Task Published(string tag, string sha, string dir, CancellationToken ct, bool lift = false)
    {
        if (_asked is not { } release) return;
        if (ReleaseVersion.PreRelease(tag))
        {
            await Built(release, tag, sha, dir, lift, ct);
            return;
        }
        // The product was cut: the day's cut of this round finds its mark. What is of a line cuts nothing of main.
        _cut = !OnLine;
        var n = release.Issue.Number;
        IReadOnlyList<int> carried = _before is { } last ? [.. (await ReleaseBrief.Named(dir, last, sha, ctx.Names.Key, [], ct)).Where(s => s != n)] : [];
        var short8 = sha[..Math.Min(8, sha.Length)];
        var said = HarnessTexts.Fill(ctx.Texts.ReleasePublished, ("tag", tag), ("sha", short8), ("carried", Carried(carried)));
        await ctx.Board.Comment(n, $"{said} {ctx.Texts.Signature}\n{Markers.ReleasePublished}\n{Markers.ReleaseCut(sha)}\n{Markers.ReleaseTag(tag)}{(Worn is { } worn ? $"\n{Markers.ReleaseMilestone(worn)}" : "")}");
        // A preview's stories are the ones its cut carries: with none, and nothing hung from it, nothing is walked.
        await Settle(sha, tag, dir, lift, _before is not null && carried.Count == 0, ct);
    }

    string Carried(IReadOnlyList<int> stories)
    {
        return stories.Count == 0 ? "" : HarnessTexts.Fill(ctx.Texts.ReleaseCarried, ("stories", ReleaseBrief.Refs(stories.Take(ReleaseBrief.Most))), ("more", More(stories.Count)));
    }

    // What follows the word that a release published, each step safe to do again: the line its version opens
    // gets its branch (OpenLine), what took its milestone
    // since and is not in the cut leaves it, the `hand` it took for its press goes, and last the issue
    // moves where its stories are walked — a published issue still In-Progress has steps to do (ReadAsked).
    // A published version stands said on its issue whatever the board refuses here. `empty`: a cut known
    // to carry no story, which closes a preview nothing hangs from. `sha` and `tag`: the cut's commit and
    // its tag, where the word names them.
    async Task Settle(string? sha, string? tag, string dir, bool lift, bool empty, CancellationToken ct)
    {
        var release = _asked!;
        var n = release.Issue.Number;
        if (tag is not null && ReleaseVersion.Titled(release.Prefix, tag) is { } version) await OpenLine(release, version, tag, dir, ct);
        var hangs = !empty || Worn is not null || release.Issue.SubIssues > 0;
        var left = new List<int>();
        try
        {
            if (sha is not null) hangs = await Unshipped(n, sha, dir, left, ct) || !empty;
            if (left.Count > 0) await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseLeft, ("stories", ReleaseBrief.Refs(left)))} {ctx.Texts.Signature}");
        }
        catch (ProviderException e)
        {
            ctx.Logs.CreateLogger("release").LogError("release #{Story}: published, and the stories its cut does not hold were not all taken off it and named ({Left} were): {Error}", n, ReleaseBrief.Refs(left), e.Message);
        }
        if (lift) await ctx.Board.RemoveLabel(n, Labels.Hand);
        if (!hangs) await CloseAsked(n, ct);
        else if (await ctx.Board.StageOf(n, ct) != Stages.Qa) await ctx.Board.SetStage(n, Stages.Qa, ct);
    }

    // Closed before it is moved: a closed issue left in its column is moved by the sweep of the closed
    // (HarnessLoop.SweepClosed), and an open one in Closed is nobody's.
    async Task CloseAsked(int n, CancellationToken ct)
    {
        await ctx.Board.Close(n, ct);
        if (await ctx.Board.StageOf(n, ct) != Stages.Closed) await ctx.Board.SetStage(n, Stages.Closed, ct);
    }

    // Why a fix cannot be cut at its line's tip: a story of the release's scope has its work merged, and none
    // of it is a merge into a line's branch the tip holds — it was built on the default branch, or in another
    // repository — or it ended with no PR, and the tip lacks the commit its analysis named, or it named none. Cut
    // so, the version would publish without it. Null where the tip holds every story's work.
    async Task<string?> Astray(ReleaseBrief release, string tip, string dir, CancellationToken ct)
    {
        var astray = new List<string>();
        foreach (var story in release.Below.Where(b => b.Story.SubIssues == 0).Select(b => b.Story.Number).Distinct().Order())
        {
            var merged = await ctx.Repos.PrsOf(story, "merged", ct);
            if (merged.Count == 0)
            {
                // A story ended with no PR: its work is the commits its analysis named, which the tip must hold.
                var named = ctx.Markers.FixOf(await ctx.Board.Comments(story, ct), await Repo.Login(ct));
                // This release's own red, resolved by a hand, names nothing: the suite, run again at the tip, judges it (LineRed).
                if (named is null && await SaidOnIssue(release.Issue.Number, Markers.ReleaseRed(story), ct)) continue;
                var there = named is not null;
                foreach (var sha in named?.Shas ?? []) there &= await BuildCarries.HoldsNamed(dir, tip, sha, ct);
                if (!there) astray.Add($"#{story} ({(named is null ? "no PR of it merged, and its analysis named no commit" : "no PR of it merged, and the branch lacks the commit its analysis named")})");
                continue;
            }
            var held = false;
            // The newest merge into a line is the story's work there: a story worked again is not held by its earlier
            // one, nor by any where it was worked again on the default branch since.
            foreach (var merge in await ctx.Repos.OnLines(story, ctx.Names, ct))
            {
                held |= await Holds(dir, tip, merge);
            }
            if (held) continue;
            var where = merged.Select(pr => pr.Repo != Repo.Name ? pr.Repo : $"`{(pr.OntoDefault(Repo.DefaultBranch) ? Repo.DefaultBranch : pr.Base)}`").Distinct();
            astray.Add($"#{story} (merged: {string.Join(", ", where)})");
        }
        if (astray.Count == 0) return null;
        return $"`{_line}` does not hold the work of {string.Join(", ", astray)}, which {(astray.Count == 1 ? "is" : "are")} in this release's scope: a fix publishes what merged into its line's branch. A story that is not of this version leaves its milestone; one that is gets its change merged into `{_line}`";
    }

    // Whether the cut holds the story's work: its merge into a line's branch, for a fix built there, or its
    // landing on the default branch.
    async Task<bool> ShipsIn(int story, string sha, string dir, CancellationToken ct)
    {
        foreach (var merge in await ctx.Repos.OnLines(story, ctx.Names, ct))
        {
            if (await Holds(dir, sha, merge)) return true;
        }
        return await ctx.LandingOf(story, ct) is { } landing && await Holds(dir, sha, landing.Sha);
    }

    // A version that opens its line (`X.Y.0`) leaves the line's branch at its tag's commit, whoever made the
    // tag — this machine, or the workflow the issue pressed: the line's fixes are built there and its patches cut
    // from it. A branch already there stands where it is, so the step is done again with nothing moved — but for a
    // build's (`forward`), which goes to the build where that loses nothing. One that cannot be pushed is said on
    // the issue, once: the release stands published.
    async Task OpenLine(ReleaseBrief release, string version, string tag, string dir, CancellationToken ct, bool forward = false)
    {
        if (!ReleaseVersion.OpensLine(version)) return;
        var branch = LineBranch(release.Product.ToLowerInvariant(), version);
        try
        {
            await Workspace.Fetch(dir, prune: false, $"+refs/tags/{tag}:refs/tags/{tag}");
            var at = (await Shell.GitOut(ct, dir, "rev-parse", $"refs/tags/{tag}^{{commit}}")).Trim();
            await OpenLine(Workspace, branch, at, dir, ct);
            if (forward) await Forward(branch, at, dir, ct);
            ctx.Repos.Lines();
        }
        catch (InvalidOperationException e)
        {
            var n = release.Issue.Number;
            if (await SaidOnIssue(n, Markers.LineNotOpened, ct)) return;
            await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.LineNotOpened, ("branch", branch), ("tag", tag), ("why", e.Message))} {ctx.Texts.Signature}\n{Markers.LineNotOpened}");
        }
    }

    // The open stories that wear the release's milestone — the one its cut recorded — and whose work the
    // cut does not hold (one that took it after the cut began; for a story fixed on a line, its merge into
    // that line's branch): each loses the milestone, so a version keeps no open story it did not ship. One
    // with stories of its own, open or closed, leaves when any open one under it is not in the cut — but
    // those placed in another open version's milestone, which are that version's and neither keep it nor
    // take it off. `left` takes each as it leaves. Whether the release waits to be walked: one with a
    // milestone always does, a preview while anything hangs from it.
    async Task<bool> Unshipped(int n, string sha, string dir, List<int> left, CancellationToken ct)
    {
        if (await ReleaseBrief.Read(ctx, n, ct, Worn) is not { } now) return false;
        foreach (var child in now.Members)
        {
            var under = now.Under(child.Number);
            if (!child.Open && under.Count == 0) continue;
            var leaves = under.Count == 0 ? [child.Number] : under.Where(s => s.SubIssues == 0 && !now.Tree.Elsewhere(s, now.Worn!.Value)).Select(s => s.Number).ToList();
            var shipped = true;
            foreach (var leaf in leaves)
            {
                shipped &= await ShipsIn(leaf, sha, dir, ct);
            }
            if (shipped) continue;
            await ctx.Board.SetMilestone(child.Number, null, ct);
            left.Add(child.Number);
        }
        return now.Worn is not null || now.Issue.SubIssues > 0;
    }
}
