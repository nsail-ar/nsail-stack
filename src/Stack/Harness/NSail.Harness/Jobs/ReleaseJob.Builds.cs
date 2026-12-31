// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Jobs;

// The cut of a release whose product's releases are walked before their version (ProductOptions.Ring). It publishes a
// build, `X.Y.Z-rc.N` — a preview's, the next number with `-preview.{issue}` —, a pre-release no reader takes for a
// version. The line's branch is born at the build of the version that opens it, and the issue, In-Progress still, says
// the build with its commit (Markers.ReleaseBuilt): from there on the pass puts it where it is walked.
public sealed partial class ReleaseJob
{
    // What this cut is published as, where that is not what the issue's milestone names.
    string? _as;

    // The release the code host writes this one's notes since, where it would pick another by its date: a fix's line's
    // last version, and the version before a build.
    string? Follows => Fix || _asked?.Ring is not null ? _before : null;

    async Task<string> BuildVersion(ReleaseBrief release, string p, string dir, JobStep step, TextWriter w, CancellationToken ct)
    {
        if (release.Version is not { } version) return $"{await NextVersion(p, dir, step, w, ct)}{ReleaseVersion.Preview(release.Issue.Number)}";
        var tags = (await Shell.GitOut(ct, dir, "tag", "--list", $"{release.Tag}-*")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return ReleaseVersion.NextBuild(release.Prefix, version, tags);
    }

    // Why the next build of a release is not cut at its line's tip; null where it is. The tip holds the build before
    // it, and what landed since: a story whose work is not there was merged elsewhere, and cut so the version would
    // publish without it. A commit of the branch past that build is brought whatever became of its story.
    async Task<JobOutcome?> Unready(ReleaseBrief release, string tip, string dir, CancellationToken ct)
    {
        var n = release.Issue.Number;
        var last = release.Run.Last!;
        var brings = new List<int>();
        foreach (var story in release.Tree.Reworked(release.Issue))
        {
            if (await ctx.Board.StageOf(story, ct) == Stages.Merged) brings.Add(story);
        }
        if (brings.Count == 0 && await Holds(dir, last.Sha, tip)) return new JobOutcome($"release #{n}: {last.Tag} brought what landed", Idle: true);
        var astray = new List<int>();
        foreach (var story in brings)
        {
            if (!await ShipsIn(story, tip, dir, ct)) astray.Add(story);
        }
        // One a build carries is this release's whatever milestone it wears: leaving it is no way out.
        var free = astray.Where(s => !release.Run.Shipped.Contains(s)).ToList();
        var ways = string.Join("", [
            free.Count > 0 ? $", or, for {ReleaseBrief.Refs(free)}, leaves its milestone" : "",
            free.Count < astray.Count ? $", or, for {ReleaseBrief.Refs(astray.Except(free))}, a person closes it, where what `{last.Tag}` carries of it may be published as it is" : ""]);
        var why = !await Holds(dir, tip, last.Sha) ? $"`{_line}`, at `{tip[..Math.Min(8, tip.Length)]}`, does not hold `{last.Tag}`, the build before this one, at `{last.Sha[..Math.Min(8, last.Sha.Length)]}`: the next one is cut from the branch once it holds both"
            : astray.Count > 0 ? $"`{_line}` does not hold the work of {ReleaseBrief.Refs(astray)}, which landed after `{last.Tag}`: what is added to a release that has a build is merged into its line's branch, by a PR into `{_line}` titled `{ctx.Names.Ref(astray[0])}: …`{ways}"
            : tip == last.Sha ? $"`{_line}` holds nothing after `{last.Tag}`, and {ReleaseBrief.Refs(brings)} stands Merged: that build holds it, and its walk over the board did not move it"
            : null;
        return why is null ? null : await Refused(release, why, await ctx.Board.Comments(n, ct), await Repo.Login(ct));
    }

    // Whether all the release's last build holds is walked, and that build is all its line holds: this cut is its version.
    bool _walked;

    // Whether the line's branch holds a commit the release's last build does not: the next build brings it, whoever
    // closed the story it is of, and the version is never published without it.
    async Task<bool> Grown(ReleaseBrief release, string dir, CancellationToken ct)
    {
        return await LineAt(ctx.Options, release.Product, release.Version!, dir, ct) is (_, var tip, true) && !await Holds(dir, release.Run.Last!.Sha, tip);
    }

    // The version is what was walked: the last build's commit, published again under the version's number with no suite
    // run, on its workflow or its machine as the build was.
    async Task<JobOutcome> Version(ReleaseBrief release, string p, string product, JobStep step, string dir, TextWriter w, CancellationToken ct)
    {
        var build = release.Run.Last!;
        if (await Without(release, build, dir, ct) is { } without) return without;
        _as = null;
        var at = build.Sha[..Math.Min(8, build.Sha.Length)];
        await w.WriteLineAsync($"== release {p}: {build.Tag} is walked, and {release.Tag} is published at its commit, {at}, on {ctx.Options.Machine}");
        await Shell.Git(ct, dir, "checkout", "-q", "--detach", build.Sha);
        if (await Unproved(release, build, p, dir, ct) is { } unproved) return unproved;
        if (await OutOfTurn(release, ct) is { } behind) return new JobOutcome(behind, Idle: true);
        if (ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry) is not { } cannot) return await Publish(p, product, release.Version!, build.Sha, dir, step, w, $"{build.Tag} walked", ct);
        if (step.Worker.Workflow is null) return new JobOutcome($"{build.Tag} is walked — this machine cannot ship {release.Tag} and no workflow does: {cannot}", Failed: true);
        await Press(build.Sha, ct);
        return new JobOutcome($"{build.Tag} is walked — {Item.Workflow} dispatched for {release.Tag} at {at}");
    }

    // The one rule of the walk, asked of the commit about to be published as the version and right before it is: every
    // open story of the product it carries is walked first, whatever milestone it wears and whoever moved what. What
    // only the test tenant proves is walked there after the version. One no build's ship named is this release's from here on.
    // One it cannot be told of holds the version as one it carries does, and is asked again.
    async Task<JobOutcome?> Unproved(ReleaseBrief release, ReleaseBuild build, string p, string dir, CancellationToken ct)
    {
        var stories = await ctx.Board.Stories(ct);
        var test = release.Ring is { Mode: RingMode.Own } ? stories.Where(s => s.Has(Labels.WalkOnTest)).Select(s => s.Number).ToHashSet() : [];
        var read = await BuildCarries.Open(ctx, release.Prefix, p, release.Version!, build.Sha, dir, stories, ct);
        await BuildCarries.SayStrays(ctx, release.Issue.Number, build.Tag, read.Strays, ct);
        var carried = read.Stories.Where(c => !test.Contains(c.Story.Number)).ToList();
        var unsure = read.Unsure.Where(u => !test.Contains(u.Story)).ToList();
        if (carried.Count == 0 && unsure.Count == 0) return null;
        var said = unsure.Count > 0 && await BuildCarries.Say(ctx, release.Issue.Number, build.Tag, unsure, ct);
        if (carried.Count == 0)
        {
            var doubt = unsure.Any(u => u.Story == 0) ? "what it carries could not be read" : $"it cannot be told whether it carries {ReleaseBrief.Refs(unsure.Select(u => u.Story))}";
            return new JobOutcome($"release #{release.Issue.Number}: {release.Tag} is not published from {build.Tag}: {doubt}", Idle: !said);
        }
        var refs = ReleaseBrief.Refs(carried.Select(c => c.Story.Number));
        var unsaid = carried.Where(c => !release.Run.Shipped.Contains(c.Story.Number)).ToList();
        if (unsaid.Count > 0)
        {
            foreach (var c in unsaid.Where(c => c.Whole && c.Story.Stage == Stages.Merged)) await ctx.Board.SetStage(c.Story.Number, Stages.Released, ct);
            var numbers = unsaid.Select(c => c.Story.Number).ToList();
            var word = HarnessTexts.Fill(ctx.Texts.BuildHolds, ("tag", release.Tag), ("build", build.Tag), ("stories", ReleaseBrief.Refs(numbers)));
            await ctx.Board.Comment(release.Issue.Number, $"{word} {ctx.Texts.Signature}\n{Markers.BuildShipped(build.Tag, numbers)}");
        }
        return new JobOutcome($"release #{release.Issue.Number}: {release.Tag} is not published, {build.Tag} carries {refs}, open and not walked", Idle: unsaid.Count == 0 && !said);
    }

    // A fix that entered an earlier line after the release's first build is in none of its builds, and the default
    // branch's carry of it does not reach them. A person's call: said once with `hand`, and published without it once
    // that is lifted.
    async Task<JobOutcome?> Without(ReleaseBrief release, ReleaseBuild build, string dir, CancellationToken ct)
    {
        var n = release.Issue.Number;
        var login = await Repo.Login(ct);
        var comments = await ctx.Board.Comments(n, ct);
        if (await Lacks(release, build.Sha, dir, ct, story => comments.Any(c => ctx.Markers.Says(c, Markers.ReleaseWithout(story), login))) is not { } lacks) return null;
        // The label first: the word with no `hand` beside it would read as lifted.
        await ctx.Board.AddLabels(n, Labels.Hand);
        var said = HarnessTexts.Fill(ctx.Texts.ReleaseWithout, ("tag", release.Tag), ("build", build.Tag), ("story", lacks.Story), ("line", lacks.Line), ("branch", LineBranch(release.Product.ToLowerInvariant(), release.Version!)));
        await ctx.Board.Comment(n, $"{said} {ctx.Texts.Signature}\n{Markers.ReleaseWithout(lacks.Story)}");
        return new JobOutcome($"release #{n} is not published yet: {build.Tag} does not hold the fix #{lacks.Story} merged into {lacks.Line} — a hand's", Failed: true);
    }

    // Why the commit's build cannot be put on a ring (RingOptions.Needs); null for one that can, and for a release with no ring.
    async Task<string?> Unringable(string sha, CancellationToken ct)
    {
        if (_asked is not { Ring: { Needs: { } needs } } || ctx.Options.Repositories.First(r => r.Name == needs.Repository).Pin is not { } pin) return null;
        var at = await Repo.FileAt(pin.File, sha, ct) is { } file && Regex.Match(file, pin.Pattern) is { Success: true } m ? ReleaseVersion.Read(m.Groups[1].Value) : null;
        if (at is not null && ReleaseVersion.Compare(at, needs.Version) >= 0) return null;
        return $"`{sha[..Math.Min(8, sha.Length)]}` carries {needs.Repository} {at ?? "at no version that reads"}, and a ring takes a build with {needs.Version} or later";
    }

    // The build a cut of this machine tagged and stopped before saying: its tag stands on a commit the issue said a cut
    // started at, or on one grown from it. The version's stands on its last build's.
    async Task<(string Tag, string Sha)?> StoppedBuild(ReleaseBrief brief, IReadOnlyList<string> started, string dir, CancellationToken ct)
    {
        if (brief is { Tag: { } named, Run.Last: { } last } && await Standing(brief.Prefix, named, last.Sha, dir, ct) is { } version) return (version, last.Sha);
        if (await StoppedPast(brief, dir, ct) is { } past) return past;
        var mine = brief.Tag is { } tag ? $"{tag}-rc.*" : $"{brief.Prefix}v*{ReleaseVersion.Preview(brief.Issue.Number)}";
        var tags = (await Shell.GitOut(ct, dir, "tag", "--list", mine, "--sort=-v:refname")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var unsaid in tags.Where(t => brief.Run.Builds.All(b => b.Tag != t)))
        {
            var at = (await Shell.GitOut(ct, dir, "rev-parse", $"refs/tags/{unsaid}^{{commit}}")).Trim();
            foreach (var sha in started)
            {
                if (await Holds(dir, at, sha)) return (unsaid, at);
            }
        }
        return null;
    }

    // The same of the version the issue asked for before its milestone was changed: tagged on that version's last build, it
    // is out, and what stamps it is the milestone that build was cut under. One another release issue built is that one's.
    async Task<(string Tag, string Sha)?> StoppedPast(ReleaseBrief brief, string dir, CancellationToken ct)
    {
        var login = await Repo.Login(ct);
        foreach (var build in brief.Run.Past.Where(b => b.Tag.Contains("-rc.", StringComparison.Ordinal)).Reverse())
        {
            if (ReleaseVersion.BuildOf(brief.Prefix, build.Tag) is not { } version || await Standing(brief.Prefix, ReleaseVersion.TagOf(brief.Prefix, version), build.Sha, dir, ct) is not { } tag) continue;
            var worn = (await ctx.Board.Comments(brief.Issue.Number, ct)).Where(c => ctx.Markers.Wrote(c, login) && Markers.ReleaseBuiltOf(c.Body)?.Tag == build.Tag).Select(c => Markers.ReleaseMilestoneOf(c.Body)).LastOrDefault(m => m is not null);
            if (worn is { } milestone && await BuiltByAnother(brief, milestone, version, login, ct)) continue;
            _recorded = worn;
            return (tag, build.Sha);
        }
        return null;
    }

    async Task<bool> BuiltByAnother(ReleaseBrief brief, int milestone, string version, string login, CancellationToken ct)
    {
        foreach (var other in (await ctx.Board.Wearing(milestone, brief.Label, ct)).Where(o => o.Number != brief.Issue.Number))
        {
            if ((await ctx.Board.Comments(other.Number, ct)).Any(c => ctx.Markers.Wrote(c, login) && Markers.ReleaseBuiltOf(c.Body) is { } built && ReleaseVersion.BuildOf(brief.Prefix, built.Tag) == version)) return true;
        }
        return false;
    }

    // The line's branch another issue's builds of the version left behind this one's goes to it, with a push that is
    // never forced: the remote refuses it where the branch holds a commit the build does not.
    async Task Forward(string branch, string sha, string dir, CancellationToken ct)
    {
        var tip = await Workspace.RemoteTip(dir, branch);
        if (tip == sha || !await Holds(dir, sha, tip)) return;
        var pushed = await Shell.Run("git", [.. Workspace.Guard, "push", "-q", Workspace.Url, $"{sha}:refs/heads/{branch}"], dir,
            new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(10), ct: ct);
        var at = pushed.ExitCode == 0 ? sha : await Workspace.RemoteTip(dir, branch);
        if (at == tip) throw new InvalidOperationException(pushed.Output.Trim());
        await Shell.Git(ct, dir, "update-ref", $"refs/remotes/origin/{branch}", at);
    }

    // The build is out: the line it opens gets its branch, and then the issue says it. In that order, so a job that
    // stops between the two does both again; the word is what the walk of the build starts from.
    async Task Built(ReleaseBrief release, string tag, string sha, string dir, bool lift, CancellationToken ct)
    {
        _cut = !OnLine;
        var n = release.Issue.Number;
        // By the tag's own version: the milestone may have been changed since the press.
        if (!tag.EndsWith(ReleaseVersion.Preview(n), StringComparison.Ordinal) && ReleaseVersion.BuildOf(release.Prefix, tag) is { } version) await OpenLine(release, version, tag, dir, ct, forward: true);
        IReadOnlyList<int> carried = _before is { } last ? [.. (await ReleaseBrief.Named(dir, last, sha, ctx.Names.Key, [], ct)).Where(s => s != n)] : [];
        var said = HarnessTexts.Fill(ctx.Texts.ReleaseBuilt, ("tag", tag), ("sha", sha[..Math.Min(8, sha.Length)]), ("carried", Carried(carried)), ("walked", release.Version is null ? ctx.Texts.PreviewWalked : ""));
        await ctx.Board.Comment(n, $"{said} {ctx.Texts.Signature}\n{Markers.ReleaseBuilt(tag, sha)}{(Worn is { } worn ? $"\n{Markers.ReleaseMilestone(worn)}" : "")}");
        if (lift) await ctx.Board.RemoveLabel(n, Labels.Hand);
    }
}
