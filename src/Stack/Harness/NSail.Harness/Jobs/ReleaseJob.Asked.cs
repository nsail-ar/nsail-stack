// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Lanes;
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

    // The product's newest published release when the issue was read: what this one carries is what follows it.
    string? _before;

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
            await Settle(Markers.ReleaseCutOf(word.Body), dir, answered is { Said: true }, false, ct);
            return new JobOutcome($"release #{n} published already: what follows its word is done");
        }
        if (!ReleaseIssues.Armed(brief.Issue)) return new JobOutcome($"release #{n} is no longer armed", Idle: true);
        if (word is not null) return await Refused(brief, "it published already, and a release is cut once: what follows it is a new issue's", comments, login);
        if (await Unsaid(brief, comments, login, dir, ct) is { } finished) return finished;
        if (await Changed(brief, comments, login, ct) is { } changed) return changed;
        if (await Unfit(brief, dir, ct) is { } why) return await Refused(brief, why, comments, login);
        if (brief.Tree.Waits(brief.Issue) is { Count: > 0 } waits)
        {
            return new JobOutcome($"release #{n} waits for {string.Join(", ", waits)}", Idle: true);
        }
        _asked = brief;
        _before = (await Repo.LatestRelease($"{brief.Prefix}v", ct))?.Tag;
        return null;
    }

    // The release issue a red hangs from, for the job that takes the red on: the one of the product that
    // names the red and has not published. One whose version cannot be cut is held, and the red goes on
    // as any other. One that wears `hand` or `ruling` — a person's, or the `hand` it took from that red —
    // is not published: the red is mended to the default branch's green and nothing is cut (Waiting). An
    // outcome: the issue is another job's, and so is its red — or it pressed its workflow and waits for the
    // version, and nothing is pressed beside that.
    async Task<JobOutcome?> Rejoin(string p, int red, string dir, CancellationToken ct)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 } label) return null;
        var login = await Repo.Login(ct);
        foreach (var issue in (await ctx.Board.Stories(ct)).Where(i => i.Has(label) && i.Stage is Stages.Ready or Stages.InProgress).OrderBy(i => i.Number))
        {
            var comments = await ctx.Board.Comments(issue.Number, ct);
            if (!comments.Any(c => ctx.Markers.Says(c, Markers.ReleaseRed(red), login)) || comments.Any(c => ctx.Markers.Says(c, Markers.ReleasePublished, login))) continue;
            if (await ReleaseBrief.Read(ctx, issue.Number, ct) is not { } brief || brief.Product.ToLowerInvariant() != p) continue;
            if (ReleaseDispatch.Last(comments, ctx.Markers, login) is { Said: false } pressed)
            {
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
            if (await Changed(brief, comments, login, ct) is not null) return null;
            if (await Unfit(brief, dir, ct) is { } why)
            {
                await Refused(brief, why, comments, login);
                return null;
            }
            _asked = brief;
            _before = (await Repo.LatestRelease($"{brief.Prefix}v", ct))?.Tag;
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

    string AsksFor(string asks, string prefix)
    {
        return asks switch { "preview" => ctx.Texts.ReleasePreview, "none" => "no version", _ => $"`{ReleaseVersion.TagOf(prefix, asks)}`" };
    }

    // A cut this machine made for the issue and stopped before saying: its tag stands where the issue said
    // the cut started (Markers.ReleaseStarted, since it last closed with nothing published) — the tag of
    // its version, on that commit or on one grown from it, as a branch that carried a fix is; a preview's,
    // the product's newest on that very commit. What is missing is done — the release's page, the word,
    // the issue's move — and nothing is cut or numbered again. Null with no such tag, and where a workflow
    // publishes.
    async Task<JobOutcome?> Unsaid(ReleaseBrief brief, IReadOnlyList<StoryComment> comments, string login, string dir, CancellationToken ct)
    {
        if (ReleaseImages.Unpublished(ctx.StepOf(Item).Worker, ctx.Options.Registry) is not null) return null;
        var started = new List<string>();
        foreach (var c in comments.Where(c => ctx.Markers.Wrote(c, login)))
        {
            if (ctx.Markers.Says(c, Markers.ReleaseNothingNew, login)) started.Clear();
            else if (Markers.ReleaseStartedOf(c.Body) is { } at) started.Add(at);
        }
        started.Reverse();
        foreach (var sha in started)
        {
            if (await Standing(brief.Prefix, brief.Tag, sha, dir, ct) is { } tag) return await Finish(brief, tag, sha, dir, ct);
        }
        if (brief.Tag is not { } named) return null;
        var tip = await Shell.Run("git", ["rev-parse", "--verify", "-q", $"{named}^{{commit}}"], dir, ct: ct, stdoutOnly: true);
        if (tip.ExitCode != 0 || tip.Output.Trim() is not { Length: > 0 } stood) return null;
        foreach (var sha in started)
        {
            if (await Holds(dir, stood, sha)) return await Finish(brief, named, stood, dir, ct);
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
        _before = (await Repo.Releases(ct)).FirstOrDefault(r => r.Tag != tag && r.Tag.StartsWith($"{brief.Prefix}v", StringComparison.Ordinal))?.Tag;
        await Repo.CreateRelease(tag, ct);
        await Published(tag, sha, dir, ct);
        return new JobOutcome($"release #{brief.Issue.Number} published: {tag} stood at {sha[..Math.Min(8, sha.Length)]} with nothing said — its page, its word and its move are done");
    }

    // The release the press came out as, once the code host shows it (ReleaseDispatch.Candidates).
    async Task<string?> Out(ReleaseBrief brief, ReleaseDispatch pressed, string dir, CancellationToken ct)
    {
        foreach (var tag in pressed.Candidates(brief.Prefix, await Repo.Releases(ct)))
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
        await ctx.Board.Comment(n, $"{said} {ctx.Texts.Signature}\n{Markers.ReleaseDispatched(sha, release.Version ?? _under, _before)}{(Worn is { } worn ? $"\n{Markers.ReleaseMilestone(worn)}" : "")}");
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
        // The product was cut: the day's cut of this round finds its mark.
        _cut = true;
    }

    // The release this red is of and the hold a person keeps on it: its red is mended, and nothing is cut.
    (int Issue, string Hold)? _waiting;

    string Waiting => _waiting is { } held ? $"release #{held.Issue} waits under `{held.Hold}`: nothing is cut" : "";

    // Why the release cannot be cut as the issue asks for it; null for one that can.
    async Task<string?> Unfit(ReleaseBrief brief, string dir, CancellationToken ct)
    {
        if (brief.Issue.Milestone is not { } worn) return null;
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
        if (ReleaseVersion.Last(brief.Prefix, tags) is { } newest && ReleaseVersion.Read(newest[start.Length..]) is { } last && ReleaseVersion.Compare(last, version) > 0)
        {
            return $"`{brief.Tag}` is under {brief.Product}'s newest version, `{newest}`";
        }
        if (brief.Members.Count == 0 && brief.Blockers.Count == 0)
        {
            return $"it names a version ({version}) and no issue wears its milestone nor blocks it: a release of whatever the default branch holds is a preview, an issue with no milestone";
        }
        if (!ReleaseVersion.OpensLine(version) && await Ahead(brief, version, dir, ct) is { Count: > 0 } ahead)
        {
            return $"this fix must be cut from {version[..version.LastIndexOf('.')]}'s branch, which the Harness does not do yet: the default branch already carries {ReleaseBrief.Refs(ahead)}, of a later version of {brief.Product}";
        }
        return null;
    }

    // The stories the default branch carries since the product's last release that are of a release of
    // a later version of the same product: a fix cut from the default branch would ship them.
    async Task<IReadOnlyList<int>> Ahead(ReleaseBrief brief, string version, string dir, CancellationToken ct)
    {
        if ((await Repo.LatestRelease($"{brief.Prefix}v", ct))?.Tag is not { } last) return [];
        var products = ReleaseIssues.Products(ctx.Options);
        var tree = brief.Tree;
        var ahead = new List<int>();
        foreach (var story in (await ReleaseBrief.Named(dir, last, "HEAD", ctx.Names.Key, [], ct)).Where(s => s != brief.Issue.Number).Take(ReleaseBrief.Most * 4))
        {
            // A story closed since it merged is out of the read: the board says what it hangs from.
            var at = brief.Stories.FirstOrDefault(s => s.Number == story) ?? (await Above(story, ct) is { } above ? brief.Stories.FirstOrDefault(s => s.Number == above) : null);
            var release = at is null ? null : at.Has(brief.Label) ? at : tree.ReleaseOf(at);
            if (release is not null && release.Number != brief.Issue.Number && ReleaseIssues.ProductOf(release.Labels, products) == brief.Product
                && tree.VersionOf(release) is { } later && ReleaseVersion.Compare(later, version) > 0)
            {
                ahead.Add(story);
            }
        }
        return ahead;
    }

    async Task<int?> Above(int story, CancellationToken ct)
    {
        try
        {
            return (await ctx.Board.Parent(story, ct))?.Number;
        }
        catch (ProviderException)
        {
            return null;
        }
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
        if (said is not null && (said.Sha == head || said.Ok && (scoped ? await HoldsScope(release, dir, said.Sha, ct) : from is not null && await Holds(dir, said.Sha, from)))) return null;
        if (!ReleaseIssues.Asked(statuses, check)) await Repo.SetStatus(head, Markers.AskedContext(check), "success", $"release #{n} asks for {needs}'s suite", ct);
        if (scoped) return new JobOutcome($"{needs}'s suite has no verdict on a commit that holds release #{n}'s scope: asked for at {head[..8]} — {p}'s cut waits for its green", Idle: true);
        if (from is null)
        {
            from = head;
            await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseAsked, ("check", needs), ("sha", head[..Math.Min(8, head.Length)]))} {ctx.Texts.Signature}\n{Markers.ReleaseAsked(head)}");
        }
        return new JobOutcome($"{needs}'s suite has no green from {from[..Math.Min(8, from.Length)]} on, where release #{n} asked for it — {p}'s cut waits for it", Idle: true);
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

    // Whether the commit holds what each story of the release's scope landed on the default branch.
    async Task<bool> HoldsScope(ReleaseBrief release, string dir, string sha, CancellationToken ct)
    {
        foreach (var story in release.Scope())
        {
            if (await ctx.LandingOf(story, ct) is { } landing && !await Holds(dir, sha, landing.Sha)) return false;
        }
        return true;
    }

    // What a cut's workflow is pressed with: the sha its suite passed and, for a release issue that names
    // one or an automatic cut kept under one, the version to publish it as.
    object Inputs(string sha)
    {
        return (_asked?.Version ?? _under) is { } version ? new { tested_sha = sha, version } : new { tested_sha = sha };
    }

    string VersionSaid(ReleaseBrief release)
    {
        return release.Tag is { } tag ? $"`{tag}`" : ctx.Texts.ReleasePreview;
    }

    async Task<bool> SaidOnIssue(int n, string marker, CancellationToken ct)
    {
        var login = await Repo.Login(ct);
        return (await ctx.Board.Comments(n, ct)).Any(c => ctx.Markers.Says(c, marker, login));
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
            ("beyond", titled.Count == 0 ? "" : HarnessTexts.Fill(ctx.Texts.ReleaseBeyond, ("last", $"`{_before}`"), ("stories", ReleaseBrief.Refs(titled.Select(t => t.Number))),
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
        try
        {
            await ctx.Board.AddChild(n, red, ct);
        }
        catch (ProviderException)
        {
            // The comment names it.
        }
        var marker = Markers.ReleaseRed(red);
        if (await SaidOnIssue(n, marker, ct)) return;
        await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ReleaseRed, ("sha", sha[..Math.Min(8, sha.Length)]), ("red", red))} {ctx.Texts.Signature}\n{marker}");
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
        // The product was cut: the day's cut of this round finds its mark.
        _cut = true;
        var n = release.Issue.Number;
        IReadOnlyList<int> carried = _before is { } last ? [.. (await ReleaseBrief.Named(dir, last, sha, ctx.Names.Key, [], ct)).Where(s => s != n)] : [];
        var short8 = sha[..Math.Min(8, sha.Length)];
        var block = ("carried", (object?)(carried.Count == 0 ? "" : HarnessTexts.Fill(ctx.Texts.ReleaseCarried, ("stories", ReleaseBrief.Refs(carried.Take(ReleaseBrief.Most))), ("more", More(carried.Count)))));
        var said = HarnessTexts.Fill(ctx.Texts.ReleasePublished, ("tag", tag), ("sha", short8), block);
        await ctx.Board.Comment(n, $"{said} {ctx.Texts.Signature}\n{Markers.ReleasePublished}\n{Markers.ReleaseCut(sha)}\n{Markers.ReleaseTag(tag)}{(Worn is { } worn ? $"\n{Markers.ReleaseMilestone(worn)}" : "")}");
        // A preview's stories are the ones its cut carries: with none, and nothing hung from it, nothing is walked.
        await Settle(sha, dir, lift, _before is not null && carried.Count == 0, ct);
    }

    // What follows the word that a release published, each step safe to do again: what took its milestone
    // since and is not in the cut leaves it, the `hand` it took for its press goes, and last the issue
    // moves where its stories are walked — a published issue still In-Progress has steps to do (ReadAsked).
    // A published version stands said on its issue whatever the board refuses here. `empty`: a cut known
    // to carry no story, which closes a preview nothing hangs from. `sha`: the cut's commit, where the
    // word names it.
    async Task Settle(string? sha, string dir, bool lift, bool empty, CancellationToken ct)
    {
        var release = _asked!;
        var n = release.Issue.Number;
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

    async Task CloseAsked(int n, CancellationToken ct)
    {
        if (await ctx.Board.StageOf(n, ct) != Stages.Closed) await ctx.Board.SetStage(n, Stages.Closed, ct);
        await ctx.Board.Close(n, ct);
    }

    // The open stories that wear the release's milestone — the one its cut recorded — and whose work the
    // cut does not hold (one that took it after the cut began): each loses the milestone, so a version
    // keeps no open story it did not ship. One with stories of its own, open or closed, leaves when any
    // open one under it is not in the cut — but those placed in another open version's milestone, which
    // are that version's and neither keep it nor take it off. `left` takes each as it leaves. Whether the
    // release waits to be walked: one with a milestone always does, a preview while anything hangs from it.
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
                shipped &= await ctx.LandingOf(leaf, ct) is { } landing && await Holds(dir, sha, landing.Sha);
            }
            if (shipped) continue;
            await ctx.Board.SetMilestone(child.Number, null, ct);
            left.Add(child.Number);
        }
        return now.Worn is not null || now.Issue.SubIssues > 0;
    }
}
